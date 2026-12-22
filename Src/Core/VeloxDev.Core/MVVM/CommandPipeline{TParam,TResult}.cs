namespace VeloxDev.MVVM;

using System.Diagnostics;
using System.Runtime.ExceptionServices;

/// <summary>
/// An <see cref="System.Windows.Input.ICommand"/> whose executions are bounded, queued, cancellable and
/// observable.
/// </summary>
/// <remarks>
/// <para>
/// Beyond what <see cref="System.Windows.Input.ICommand"/> asks for, an execution here is subject to a
/// concurrency cap, can be parked in a queue rather than dropped, can be cancelled by
/// <see cref="Interrupt"/> or <see cref="Clear"/>, and reports the eight
/// <see cref="CommandEventType"/> stages.
/// </para>
/// <para>
/// <see cref="Execute(object?)"/> and <see cref="ExecuteAsync(object?)"/> return once the execution has been
/// accepted — queued or started — not once the body has finished. To act on the result, subscribe to
/// <see cref="Completed"/>, <see cref="Failed"/> or <see cref="Exited"/>, or use
/// <see cref="IVeloxCommandResult.ExecuteAsync(object?, System.Threading.CancellationToken)"/> when the body
/// returns a value.
/// </para>
/// <para>
/// Event subscribers run on whatever thread the pipeline happens to be on, so a handler that touches UI must
/// dispatch back itself — unless <see cref="EventContext"/> is set, which makes the command post them there
/// for you. A subscriber that throws does not disturb the command; subscribe to <see cref="HandlerException"/>
/// to observe such failures.
/// </para>
/// <para>
/// An execution reports at most one terminal stage among <see cref="Completed"/>,
/// <see cref="Failed"/> and <see cref="Canceled"/>. When an interruption wins that race, the execution
/// reports <see cref="Canceled"/> and then <see cref="Exited"/> once the body has actually ended, even if
/// the body could not observe the cancellation.
/// </para>
/// </remarks>
public abstract class CommandPipeline<TParam, TResult> :
    IVeloxCommand, IVeloxCommandCompletion, IVeloxCommandStatus, IVeloxCommandResult,
    IVeloxCommandEvents<TParam, TResult>, IDisposable
{
    /// <summary>
    /// Creates the pipeline every command shape shares.
    /// </summary>
    /// <param name="command">The body, with its value discarded. Used when <paramref name="resultCommand"/> is null.</param>
    /// <param name="resultCommand">The body with its value preserved, or <see langword="null"/> for a shape that has no result channel.</param>
    /// <param name="canExecute">The predicate behind <c>CanExecute</c>, or <see langword="null"/> to always allow.</param>
    /// <param name="semaphore">How many executions may run at once; further calls queue rather than drop.</param>
    /// <param name="isCtsNeeded">
    /// Whether each execution gets a <see cref="CancellationTokenSource"/>. Pass <see langword="false"/> when the
    /// body takes no token — it cannot observe cancellation anyway, and the source would be pure allocation.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="command"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="semaphore"/> is less than 1.</exception>
    protected CommandPipeline(
        Func<TParam, CancellationToken, Task> command,
        Func<TParam, CancellationToken, Task<TResult>>? resultCommand,
        Predicate<TParam>? canExecute,
        int semaphore,
        bool isCtsNeeded)
    {
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _resultCommand = resultCommand;
        _canExecute = canExecute;
        _isCtsNeeded = isCtsNeeded;
        _maxConcurrency = semaphore >= 1
            ? semaphore
            : throw new ArgumentOutOfRangeException(nameof(semaphore), semaphore, "Semaphore must be >= 1.");
    }

    // 命令体返回值的通道。为 null 时命令体的值不做保留。
    private readonly Func<TParam, CancellationToken, Task<TResult>>? _resultCommand;

    // 命令体，值被丢弃的那条。没有结果通道的形状走它 —— 把无返回值的体统一成 Task<TResult>
    // 会给每次执行加一层 async 包装分配，比省下的那点开销更贵。
    private readonly Func<TParam, CancellationToken, Task> _command;
    private readonly Predicate<TParam>? _canExecute;

    // _stateLock 只保护下面四组状态，且是 SemaphoreSlim(1,1) —— 不可重入。
    // 因此绝不能在持锁期间调用任何用户代码（事件处理器、命令体），否则同线程再取锁即自锁。
    // 所有 RaiseCommandEvent 都在 Release() 之后；RaiseCanExecuteChanged 同理。
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    // SemaphoreSlim 的 Dispose 不会唤醒已经挂起的 WaitAsync；Dispose 要拒绝等待者，就得有自己的取消源。
    private readonly CancellationTokenSource _disposeCts = new();
    private int _disposed;
    private readonly Queue<CommandEventArgs<TParam, TResult>> _pendingQueue = new();
    // HashSet 而非 List：OnExecutionCompleted 按项摘除，是热路径；顺序无关紧要。
    private readonly HashSet<CommandEventArgs<TParam, TResult>> _active = [];

    private int _maxConcurrency;
    // 已接受但未结束的执行数（含排队与在跑）。IsBusy 只读它，避免两个 Count 之间出现「都不忙」的假窗口。
    private int _busyCount;
    // 测试用：在「出队 → 进 active」之间停顿，锁定交接窗口。仅 Debug 构建调用（见 OnPendingActivation）。
    internal Action? PendingActivationBarrier;
    // CanExecuteCore 在锁外读它，LockCoreAsync/UnlockAsync 在锁内写：volatile 是这两条路径的配对。
    private volatile bool _isForceLocked = false;
    // 串行化队列排空的所有权：持锁读写；排空期间同步完成会重入，外层循环负责继续推进。
    private bool _drainingPending;
    // 已出队但尚未进入 Started 的保留项；为 1 时新调用只能入队，避免越过正在启动的项。
    private int _startingInProgress;
    // 强制锁由两部分组成：用户显式 Lock 与 Interrupt/Clear 临时借用的次数。分开计数，
    // 取消回调里用户的 Lock 才不会被借锁方在收尾时替他解开；并发的 Interrupt 也不会把锁泄漏成永久锁定。
    private bool _userLocked;
    private int _borrowCount;

    private bool _isCtsNeeded;
    private static readonly CancellationToken _defct = new();

    /// <summary>
    /// Reports that a subscriber of one of the command's events, or of
    /// <see cref="System.Windows.Input.ICommand.CanExecuteChanged"/>, threw.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A throwing subscriber never disturbs the command: the lifecycle carries on either way and the exception
    /// is not rethrown. That is deliberate — a broken <c>Exited</c> handler must not strand the queue — but it
    /// also means the failure would otherwise be invisible. Subscribe here to observe it.
    /// </para>
    /// <para>
    /// With nothing subscribed the command behaves exactly as if this event did not exist. A handler that
    /// itself throws is ignored, so subscribing can never break the command that reported to you.
    /// </para>
    /// </remarks>
    // 转发到非泛型持有者。它绝不能搬进泛型基类 —— 那会让每个闭合类型各持有一个静态事件，
    // 而这个钩子是给全进程订阅的，「订阅了却没收到」是最难查的一种失效。
    public static event Action<Exception>? HandlerException
    {
        add => CommandDiagnostics.HandlerException += value;
        remove => CommandDiagnostics.HandlerException -= value;
    }

    /// <inheritdoc />
    public event EventHandler? CanExecuteChanged;

    /// <inheritdoc />
    public event CommandEventHandler? Created;
    /// <inheritdoc />
    public event CommandEventHandler? Enqueued;
    /// <inheritdoc />
    public event CommandEventHandler? Dequeued;
    /// <inheritdoc />
    public event CommandEventHandler? Started;
    /// <inheritdoc />
    public event CommandEventHandler? Completed;
    /// <inheritdoc />
    public event CommandEventHandler? Failed;
    /// <inheritdoc />
    public event CommandEventHandler? Canceled;
    /// <inheritdoc />
    public event CommandEventHandler? Exited;

    // 强类型那一面。显式实现是必需的：一个类不能有两个同名公开事件，而类上的名字已经被
    // object? 形状占用 —— 那是 IVeloxCommand 与绑定要的。槽是**每个命令实例**一个，不是每次执行。
    private CommandEventHandler<TParam, TResult>? _createdTyped;
    private CommandEventHandler<TParam, TResult>? _enqueuedTyped;
    private CommandEventHandler<TParam, TResult>? _dequeuedTyped;
    private CommandEventHandler<TParam, TResult>? _startedTyped;
    private CommandEventHandler<TParam, TResult>? _completedTyped;
    private CommandEventHandler<TParam, TResult>? _failedTyped;
    private CommandEventHandler<TParam, TResult>? _canceledTyped;
    private CommandEventHandler<TParam, TResult>? _exitedTyped;

    // 显式事件访问器里的 += 不是编译器的 CAS 版本：两个线程同时订阅会丢一个。与字段式事件对齐。
    private static void AddTypedHandler(
        ref CommandEventHandler<TParam, TResult>? slot,
        CommandEventHandler<TParam, TResult>? value)
    {
        CommandEventHandler<TParam, TResult>? current, updated;
        do
        {
            current = slot;
            updated = (CommandEventHandler<TParam, TResult>?)Delegate.Combine(current, value);
        }
        while (!ReferenceEquals(Interlocked.CompareExchange(ref slot, updated, current), current));
    }

    private static void RemoveTypedHandler(
        ref CommandEventHandler<TParam, TResult>? slot,
        CommandEventHandler<TParam, TResult>? value)
    {
        CommandEventHandler<TParam, TResult>? current, updated;
        do
        {
            current = slot;
            updated = (CommandEventHandler<TParam, TResult>?)Delegate.Remove(current, value);
        }
        while (!ReferenceEquals(Interlocked.CompareExchange(ref slot, updated, current), current));
    }

    event CommandEventHandler<TParam, TResult>? IVeloxCommandEvents<TParam, TResult>.Created
    { add => AddTypedHandler(ref _createdTyped, value); remove => RemoveTypedHandler(ref _createdTyped, value); }

    event CommandEventHandler<TParam, TResult>? IVeloxCommandEvents<TParam, TResult>.Enqueued
    { add => AddTypedHandler(ref _enqueuedTyped, value); remove => RemoveTypedHandler(ref _enqueuedTyped, value); }

    event CommandEventHandler<TParam, TResult>? IVeloxCommandEvents<TParam, TResult>.Dequeued
    { add => AddTypedHandler(ref _dequeuedTyped, value); remove => RemoveTypedHandler(ref _dequeuedTyped, value); }

    event CommandEventHandler<TParam, TResult>? IVeloxCommandEvents<TParam, TResult>.Started
    { add => AddTypedHandler(ref _startedTyped, value); remove => RemoveTypedHandler(ref _startedTyped, value); }

    event CommandEventHandler<TParam, TResult>? IVeloxCommandEvents<TParam, TResult>.Completed
    { add => AddTypedHandler(ref _completedTyped, value); remove => RemoveTypedHandler(ref _completedTyped, value); }

    event CommandEventHandler<TParam, TResult>? IVeloxCommandEvents<TParam, TResult>.Failed
    { add => AddTypedHandler(ref _failedTyped, value); remove => RemoveTypedHandler(ref _failedTyped, value); }

    event CommandEventHandler<TParam, TResult>? IVeloxCommandEvents<TParam, TResult>.Canceled
    { add => AddTypedHandler(ref _canceledTyped, value); remove => RemoveTypedHandler(ref _canceledTyped, value); }

    event CommandEventHandler<TParam, TResult>? IVeloxCommandEvents<TParam, TResult>.Exited
    { add => AddTypedHandler(ref _exitedTyped, value); remove => RemoveTypedHandler(ref _exitedTyped, value); }

    private CommandEventHandler<TParam, TResult>? TypedHandlerFor(CommandEventType type) => type switch
    {
        CommandEventType.Created => _createdTyped,
        CommandEventType.Enqueued => _enqueuedTyped,
        CommandEventType.Dequeued => _dequeuedTyped,
        CommandEventType.Started => _startedTyped,
        CommandEventType.Completed => _completedTyped,
        CommandEventType.Failed => _failedTyped,
        CommandEventType.Canceled => _canceledTyped,
        _ => _exitedTyped,
    };

    private void InvokeTyped(CommandEventHandler<TParam, TResult> handler, CommandEventArgs<TParam, TResult> args)
    {
        try
        {
            handler(args);
        }
        catch (Exception ex)
        {
            ReportHandlerException(ex);
        }
    }

    private static void PostEventTyped(
        SynchronizationContext context,
        CommandPipeline<TParam, TResult> command,
        CommandEventHandler<TParam, TResult> handler,
        CommandEventArgs<TParam, TResult> args)
    {
        // Post 自己也会抛（调度器已关闭、自定义上下文）：它与处理器异常同一种后果，
        // 不能让它从状态机中间穿出去 —— Started 的投递在 try 之前，抛出去会永久占住一个槽。
        try
        {
            context.Post(
                static state =>
                {
                    var (target, h, a) = ((CommandPipeline<TParam, TResult>, CommandEventHandler<TParam, TResult>, CommandEventArgs<TParam, TResult>))state!;
                    target.InvokeTyped(h, a);
                },
                (command, handler, args));
        }
        catch (Exception ex)
        {
            ReportHandlerException(ex);
        }
    }

    /// <summary>
    /// The context lifecycle events are raised on, or <see langword="null"/> (the default) to raise them on
    /// whatever thread the pipeline happens to be on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set this to the UI framework's context so subscribers stop marshalling by hand. It is off by default
    /// because raising on the pipeline's thread is what the command has always done, and because a subscriber
    /// that already marshals would otherwise pay for it twice.
    /// </para>
    /// <para>
    /// Raising through a context is asynchronous: events are posted in order, but one can reach its handler
    /// after the call that raised it has already returned. Leave this <see langword="null"/> where a handler
    /// must observe the command at the exact moment the event is raised.
    /// </para>
    /// </remarks>
    public SynchronizationContext? EventContext
    {
        get => _eventContext;
        set => _eventContext = value;
    }

    private volatile SynchronizationContext? _eventContext;

    /// <summary>
    /// Whether an execution has been accepted and has not finished yet.
    /// </summary>
    /// <remarks>
    /// Backed by a single atomic count, so the queued-to-active handoff cannot make it read false while an
    /// accepted call is in flight. It is still a lock-free read and may be one step stale.
    /// </remarks>
    public bool IsBusy => Volatile.Read(ref _busyCount) > 0;

    /// <summary>How many executions are running right now.</summary>
    /// <remarks>
    /// Read without taking the command's own lock, so a concurrent update can leave this one step stale — that
    /// is deliberate, since a property getter must not block.
    /// </remarks>
    public int ActiveCount => _active.Count;

    /// <summary>How many calls are waiting for a free slot.</summary>
    /// <remarks>
    /// Read without taking the command's own lock, so a concurrent update can leave this one step stale — that
    /// is deliberate, since a property getter must not block.
    /// </remarks>
    public int PendingCount => _pendingQueue.Count;

    // 只用来把当前线程让回线程池，避免异步任务已完成时 await 在当前线程同步续跑。
    private readonly struct ThreadPoolHop
    {
        public Awaiter GetAwaiter() => default;

        public struct Awaiter : System.Runtime.CompilerServices.ICriticalNotifyCompletion
        {
            public bool IsCompleted => false;

            public void OnCompleted(Action continuation)
                => ThreadPool.UnsafeQueueUserWorkItem(static state => ((Action)state!)(), continuation);

            public void UnsafeOnCompleted(Action continuation)
                => ThreadPool.UnsafeQueueUserWorkItem(static state => ((Action)state!)(), continuation);

            public void GetResult()
            {
            }
        }
    }

    private static void ReportHandlerException(Exception exception) => CommandDiagnostics.Report(exception);

    // 事件默认在管线所在线程上直接发（零额外分配）；只有显式设了 EventContext
    // 且当前不在该上下文上时才 Post 过去。Post 是异步的，所以编组路径只该用在真正的 UI 场景。
    private bool RaisesInline(SynchronizationContext? context)
        => context is null || ReferenceEquals(context, SynchronizationContext.Current);

    private static void PostEvent(
        SynchronizationContext context,
        CommandPipeline<TParam, TResult> command,
        CommandEventHandler handler,
        CommandEventArgs args)
    {
        try
        {
            context.Post(
                static state =>
                {
                    // 元组里装的是**基类** args —— 兜底处理器收的就是它，强类型投递走另一条路（见 RaiseCommandEventAs）。
                    var (target, h, a) = ((CommandPipeline<TParam, TResult>, CommandEventHandler, CommandEventArgs))state!;
                    target.Invoke(h, a);
                },
                (command, handler, args));
        }
        catch (Exception ex)
        {
            ReportHandlerException(ex);
        }
    }

    private void Invoke(CommandEventHandler handler, CommandEventArgs args)
    {
        try
        {
            handler(args);
        }
        catch (Exception ex)
        {
            ReportHandlerException(ex);
        }
    }

    private void RaiseCanExecuteChanged()
    {
        var context = EventContext;
        if (RaisesInline(context))
        {
            InvokeCanExecuteChanged();
        }
        else
        {
            try
            {
                context!.Post(static state => ((CommandPipeline<TParam, TResult>)state!).InvokeCanExecuteChanged(), this);
            }
            catch (Exception ex)
            {
                ReportHandlerException(ex);
            }
        }
    }

    private void InvokeCanExecuteChanged()
    {
        try
        {
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            ReportHandlerException(ex);
        }
    }

    private void RaiseCommandEvent(
        CommandEventHandler? handler,
        CommandEventHandler<TParam, TResult>? typedHandler,
        CommandEventArgs<TParam, TResult> args)
    {
        // 一边都没订阅就什么都不做 —— 连上下文都不必读。
        if (handler is null && typedHandler is null)
        {
            return;
        }

        var context = EventContext;
        if (RaisesInline(context))
        {
            if (typedHandler is not null)
            {
                InvokeTyped(typedHandler, args);
            }

            if (handler is not null)
            {
                Invoke(handler, args);
            }
        }
        else
        {
            if (typedHandler is not null)
            {
                PostEventTyped(context!, this, typedHandler, args);
            }

            if (handler is not null)
            {
                PostEvent(context!, this, handler, args);
            }
        }
    }

    // 除 Created 外的每个 stage 都要一份换过 EventType 的副本，而副本是纯开销：
    // 没人订阅就不构造。（订阅全部 8 个与一个都不订，改动前的每执行分配完全相同 —— 副本是无条件的。）
    private void RaiseCommandEventAs(
        CommandEventHandler? handler,
        CommandEventArgs<TParam, TResult> item,
        CommandEventType type,
        Exception? ex = null)
    {
        var typedHandler = TypedHandlerFor(type);

        // 一边都没订阅就一个副本都不建。
        if (handler is null && typedHandler is null)
        {
            return;
        }

        // 一份副本，两副面孔共用：强类型处理器读强类型字段，object? 处理器读继承来的那个（读时才装箱）。
        var copy = item.With(type, ex);
        var context = EventContext;
        if (RaisesInline(context))
        {
            if (typedHandler is not null)
            {
                InvokeTyped(typedHandler, copy);
            }

            if (handler is not null)
            {
                Invoke(handler, copy);
            }
        }
        else
        {
            if (typedHandler is not null)
            {
                PostEventTyped(context!, this, typedHandler, copy);
            }

            if (handler is not null)
            {
                PostEvent(context!, this, handler, copy);
            }
        }
    }

    // 终态事件（Completed/Failed/Canceled）唯一：谁先经 TryClaimTerminal 抢到谁投递，
    // 后到的静默放弃。Interrupt/Clear 先在锁内抢终态再在锁外走 EmitCanceled。
    private void RaiseCanceled(CommandEventArgs<TParam, TResult> item)
    {
        if (item.TryClaimTerminal(CommandEventType.Canceled))
        {
            EmitCanceled(item);
        }
    }

    private void EmitCanceled(CommandEventArgs<TParam, TResult> item)
    {
        // 先置已投递标记再调用 handler：Canceled 处理器阻塞时，Exited 仍能从另一线程继续。
        item.MarkCancelEmitted();
        RaiseCommandEventAs(Canceled, item, CommandEventType.Canceled);
    }

    /// <summary>Whether an execution with <paramref name="parameter"/> would be accepted right now.</summary>
    /// <param name="parameter">The argument a caller would pass. Boxed if it is a value type.</param>
    /// <returns><see langword="true"/> when an execution would not be refused.</returns>
    /// <remarks>
    /// The <c>object?</c>-shaped face of <see cref="CanExecuteCore"/>, reached through
    /// <see cref="System.Windows.Input.ICommand"/> and by binding. Neither a <see langword="null"/> argument for a
    /// value-typed parameter nor an argument of the wrong type is executable, and neither throws — the frameworks
    /// ask this during layout, where an exception would take the window down.
    /// </remarks>
    /// <inheritdoc />
    public bool CanExecute(object? parameter)
        => parameter is TParam typed
            ? CanExecuteCore(typed)
            : parameter is null && default(TParam) is null && CanExecuteCore(default!);

    /// <summary>Whether an execution with <paramref name="parameter"/> would be accepted right now.</summary>
    /// <param name="parameter">The argument a caller would pass, in its own type.</param>
    /// <returns><see langword="true"/> when an execution would not be refused.</returns>
    /// <remarks>
    /// Reflects the predicate and the lock only — never the queue. At the concurrency cap this still answers
    /// <see langword="true"/>, because the call would be parked rather than dropped.
    /// </remarks>
    protected bool CanExecuteCore(TParam parameter)
        => (_canExecute?.Invoke(parameter) ?? true) && !_isForceLocked;

    /// <inheritdoc />
    public void Execute(object? parameter)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        var item = CommandEventArgs<TParam, TResult>.FromBoxed(parameter, CommandEventType.Created);
        _ = ExecuteCore(item, throwOnDisposed: false);
    }

    /// <inheritdoc />
    public void Notify() => RaiseCanExecuteChanged();

    /// <inheritdoc />
    public void Lock() => ObserveFault(LockAsync());
    /// <inheritdoc />
    public void Unlock() => ObserveFault(UnlockAsync());
    /// <inheritdoc />
    public void Interrupt() => ObserveFault(InterruptAsync());
    /// <inheritdoc />
    public void Clear() => ObserveFault(ClearAsync());
    /// <inheritdoc />
    public void Continue() => ObserveFault(ContinueAsync());

    /// <inheritdoc />
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="s"/> is less than 1.</exception>
    public void ChangeSemaphore(int s)
    {
        // 同步版是 `_ = ChangeSemaphoreAsync(...)`，异常若只在 async 方法里抛就没人接得住，
        // 于是变成未观察异常、静默丢失。所以这里必须先自己校验一次。
        if (s < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(s), s, "Semaphore must be >= 1.");
        }

        ObserveFault(ChangeSemaphoreAsync(s));
    }

    // 同步门面丢弃任务时不能让故障变成未观察异常；同步完成的路径零分配。
    private static void ObserveFault(Task task)
    {
        if (task.IsCompleted)
        {
            if (task.IsFaulted) _ = task.Exception;
            return;
        }

        _ = task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <inheritdoc />
    public Task ExecuteAsync(object? parameter)
        => ExecuteCore(CommandEventArgs<TParam, TResult>.FromBoxed(parameter, CommandEventType.Created), throwOnDisposed: true);

    /// <summary>Starts an execution and returns once the call has been accepted.</summary>
    /// <param name="parameter">The argument for the body, in its own type.</param>
    /// <returns>A task that completes when the call has been queued or started.</returns>
    protected Task ExecuteAsyncCore(TParam parameter)
        => ExecuteCore(new CommandEventArgs<TParam, TResult>(parameter, CommandEventType.Created), throwOnDisposed: true);

    /// <inheritdoc cref="IVeloxCommandResult.ExecuteAsync(object?, CancellationToken)"/>
    public async Task<object?> ExecuteAsync(object? parameter, CancellationToken cancellationToken)
        => (await ExecuteAndWaitAsync(parameter, cancellationToken).ConfigureAwait(false)).GetResultOrThrow();

    /// <inheritdoc cref="IVeloxCommandResult.Execute(object?, out object?)"/>
    public void Execute(object? parameter, out object? result)
        => result = ExecuteAsync(parameter, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>
    /// Runs the body and completes when <em>this</em> execution has ended, with the value it returned.
    /// </summary>
    /// <param name="parameter">The argument for the body, in its own type.</param>
    /// <param name="cancellationToken">
    /// Abandons the wait only — it does not cancel the execution. Use <see cref="Interrupt"/> or
    /// <see cref="Clear"/> to stop work already under way.
    /// </param>
    /// <returns>The body's value.</returns>
    /// <exception cref="Exception">
    /// The body threw; the original instance is rethrown. A cancelled execution throws
    /// <see cref="OperationCanceledException"/>, and a call refused by <see cref="Lock"/> throws
    /// <see cref="InvalidOperationException"/>.
    /// </exception>
    /// <remarks>
    /// The strongly typed counterpart of <see cref="ExecuteAndWaitAsync(object?, CancellationToken)"/>: the
    /// argument and the value both stay in their own types, and neither is boxed on the way through.
    /// </remarks>
    protected Task<TResult> ExecuteAndWaitTypedAsync(TParam parameter, CancellationToken cancellationToken)
    {
        if (!cancellationToken.CanBeCanceled)
            return ExecuteAndWaitTypedWithoutTokenAsync(parameter);

        return ExecuteAndWaitTypedWithTokenAsync(parameter, cancellationToken);
    }

    private Task<TResult> ExecuteAndWaitTypedWithoutTokenAsync(TParam parameter)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return Task.FromException<TResult>(new ObjectDisposedException(GetType().FullName));

        var item = new CommandEventArgs<TParam, TResult>(parameter, CommandEventType.Created);
        item.MarkCompletionWaiting();
        var accepted = ExecuteCore(item);

        if (accepted.IsFaulted)
            return Task.FromException<TResult>(accepted.Exception!.InnerException ?? accepted.Exception);

        if (accepted.Status != TaskStatus.RanToCompletion)
            return AwaitAcceptanceThenTypedWaitAsync(accepted, item);

        return FinishTypedWait(item);
    }

    private static Task<TResult> FinishTypedWait(CommandEventArgs<TParam, TResult> item)
    {
        while (true)
        {
            var slot = item.ReadCompletionSlot();

            if (ReferenceEquals(slot, CommandEventArgs.CompletionWaiting))
            {
                var sink = new TypedCompletionSource<TResult>();
                if (item.TryReplaceCompletionSlot(CommandEventArgs.CompletionWaiting, sink))
                    return sink.Task;
                continue;
            }

            if (ReferenceEquals(slot, CommandEventArgs.CompletionCompleted))
                return Task.FromResult(item.TypedResult);

            if (slot is Exception failure)
                return Task.FromException<TResult>(failure);

            if (ReferenceEquals(slot, CommandEventArgs.CompletionCanceled))
                return Task.FromException<TResult>(
                    new OperationCanceledException("The execution was cancelled before it produced a value."));

            return Task.FromException<TResult>(new InvalidOperationException("The command was locked, so the call never ran."));
        }
    }

    private static async Task<TResult> AwaitAcceptanceThenTypedWaitAsync(
        Task accepted, CommandEventArgs<TParam, TResult> item)
    {
        await accepted.ConfigureAwait(false);
        return await FinishTypedWait(item).ConfigureAwait(false);
    }

    private async Task<TResult> ExecuteAndWaitTypedWithTokenAsync(TParam parameter, CancellationToken cancellationToken)
    {
        var sink = new TypedCompletionSource<TResult>();

        // 这个 token 只放弃等待，不取消执行 —— 与装箱那条同一条规矩。
        using var registration = cancellationToken.Register(
            static state =>
            {
                var (source, token) = ((TypedCompletionSource<TResult>, CancellationToken))state!;
                source.TrySetCanceled(token);
            },
            (sink, cancellationToken));

        var item = new CommandEventArgs<TParam, TResult>(parameter, CommandEventType.Created) { TypedCompletion = sink };
        await ExecuteCore(item).ConfigureAwait(false);

        return await sink.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the body and blocks the calling thread until this execution has ended, then returns the value.
    /// </summary>
    /// <param name="parameter">The argument for the body, in its own type.</param>
    /// <returns>The body's value.</returns>
    /// <exception cref="Exception">
    /// Same outcomes as <see cref="ExecuteAndWaitTypedAsync(TParam, CancellationToken)"/>.
    /// </exception>
    /// <remarks>
    /// Blocks on the queue as well as on the body, and deadlocks if called from inside the body of the same
    /// command. Prefer the awaitable twin unless the caller is genuinely synchronous.
    /// </remarks>
    protected TResult ExecuteAndWaitTyped(TParam parameter)
        => ExecuteAndWaitTypedAsync(parameter, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc />
    /// <remarks>
    /// Completes when <em>this</em> execution has ended, including the calls that never run: one refused by a
    /// lock reports <see cref="CommandOutcome.Refused"/>, and one dropped from the queue by
    /// <see cref="ClearAsync"/> reports <see cref="CommandOutcome.Canceled"/>. Neither raises
    /// <see cref="Exited"/>, so neither is observable through the events at all.
    /// </remarks>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> fired first.</exception>
    public Task<CommandCompletion> ExecuteAndWaitAsync(
        object? parameter, CancellationToken cancellationToken = default)
    {
        // 默认无 token 的调用不需要注册表，也不需要 async 状态机：直接返回 sink 的任务。
        if (!cancellationToken.CanBeCanceled)
            return ExecuteAndWaitWithoutTokenAsync(parameter);

        return ExecuteAndWaitWithTokenAsync(parameter, cancellationToken);
    }

    private Task<CommandCompletion> ExecuteAndWaitWithoutTokenAsync(object? parameter)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return Task.FromException<CommandCompletion>(new ObjectDisposedException(GetType().FullName));

        var item = CommandEventArgs<TParam, TResult>.FromBoxed(parameter, CommandEventType.Created);
        item.MarkCompletionWaiting();
        var accepted = ExecuteCore(item);

        if (accepted.IsFaulted)
            return Task.FromException<CommandCompletion>(accepted.Exception!.InnerException ?? accepted.Exception);

        if (accepted.Status != TaskStatus.RanToCompletion)
            return AwaitAcceptanceThenBoxedWaitAsync(accepted, item);

        return FinishBoxedWait(item);
    }

    private static Task<CommandCompletion> FinishBoxedWait(CommandEventArgs<TParam, TResult> item)
    {
        while (true)
        {
            var slot = item.ReadCompletionSlot();

            if (ReferenceEquals(slot, CommandEventArgs.CompletionWaiting))
            {
                var sink = new TaskCompletionSource<CommandCompletion>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (item.TryReplaceCompletionSlot(CommandEventArgs.CompletionWaiting, sink))
                    return sink.Task;
                continue;
            }

            if (ReferenceEquals(slot, CommandEventArgs.CompletionCompleted))
                return Task.FromResult(new CommandCompletion(CommandOutcome.Completed, null, (object?)item.TypedResult));

            if (slot is Exception failure)
                return Task.FromResult(new CommandCompletion(CommandOutcome.Failed, failure, (object?)item.TypedResult));

            if (ReferenceEquals(slot, CommandEventArgs.CompletionCanceled))
                return Task.FromResult(new CommandCompletion(CommandOutcome.Canceled, null));

            return Task.FromResult(new CommandCompletion(CommandOutcome.Refused, null));
        }
    }

    private static async Task<CommandCompletion> AwaitAcceptanceThenBoxedWaitAsync(
        Task accepted, CommandEventArgs<TParam, TResult> item)
    {
        await accepted.ConfigureAwait(false);
        return await FinishBoxedWait(item).ConfigureAwait(false);
    }

    private async Task<CommandCompletion> ExecuteAndWaitWithTokenAsync(
        object? parameter, CancellationToken cancellationToken)
    {
        var sink = new TaskCompletionSource<CommandCompletion>(TaskCreationOptions.RunContinuationsAsynchronously);

        // 这个 token 只放弃等待，不取消执行 —— 取消执行是 Interrupt / Clear 的职责，
        // 它们会连带清空整个命令，不该由一次调用的 token 触发。
        using var registration = cancellationToken.Register(
            static state =>
            {
                var (source, token) = ((TaskCompletionSource<CommandCompletion>, CancellationToken))state!;
                source.TrySetCanceled(token);
            },
            (sink, cancellationToken));

        var item = CommandEventArgs<TParam, TResult>.FromBoxed(parameter, CommandEventType.Created);
        item.Completion = sink;
        await ExecuteCore(item).ConfigureAwait(false);

        return await sink.Task.ConfigureAwait(false);
    }

    // 短临界区先自旋尝试，避免竞争时落入 async 状态机分配。
    private bool TryWaitStateLock()
    {
        if (_stateLock.Wait(0)) return true;
        for (var i = 0; i < 96; i++)
        {
            Thread.SpinWait(4 + ((i & 7) << 2));
            if (_stateLock.Wait(0)) return true;
        }

        Thread.Yield();
        return _stateLock.Wait(0);
    }

    // 状态门的唯一入口：Dispose 之后拒绝新的获取，并唤醒已经挂起的等待者（SemaphoreSlim 自身不做这件事）。
    private async Task WaitStateLockAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(GetType().FullName);

        try
        {
            await _stateLock.WaitAsync(_disposeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(GetType().FullName);
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            _stateLock.Release();
            throw new ObjectDisposedException(GetType().FullName);
        }
    }

    // ExecuteAsync 与 ExecuteAndWaitAsync 的唯一差别，就是有没有一个在等结果的 sink.
    private Task ExecuteCore(CommandEventArgs<TParam, TResult> item)
        => ExecuteCore(item, throwOnDisposed: true);

    private Task ExecuteCore(CommandEventArgs<TParam, TResult> item, bool throwOnDisposed)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return throwOnDisposed
                ? Task.FromException(new ObjectDisposedException(GetType().FullName))
                : Task.CompletedTask;
        }

        if (_isCtsNeeded)
        {
            item.Cts = new();
        }

        RaiseCommandEvent(Created, _createdTyped, item);

        // 无竞争路径同步拿锁：避免 async 状态机（Debug 构建下是堆分配）并缩短热路径。
        if (Volatile.Read(ref _disposed) == 0 && TryWaitStateLock())
        {
            AcceptDecision decision;
            try
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    _stateLock.Release();
                    item.TakeCts()?.Dispose();
                    return throwOnDisposed
                        ? Task.FromException(new ObjectDisposedException(GetType().FullName))
                        : Task.CompletedTask;
                }

                decision = AcceptUnderLock(item);
            }
            catch
            {
                _stateLock.Release();
                item.TakeCts()?.Dispose();
                throw;
            }

            _stateLock.Release();
            CompleteAccept(item, decision);
            return Task.CompletedTask;
        }

        return ExecuteCoreSlow(item, throwOnDisposed);
    }

    private async Task ExecuteCoreSlow(CommandEventArgs<TParam, TResult> item, bool throwOnDisposed)
    {
        AcceptDecision decision;
        try
        {
            await WaitStateLockAsync().ConfigureAwait(false);
            try
            {
                decision = AcceptUnderLock(item);
            }
            finally
            {
                _stateLock.Release();
            }
        }
        catch when (!throwOnDisposed)
        {
            item.TakeCts()?.Dispose();
            return;
        }
        catch
        {
            item.TakeCts()?.Dispose();
            throw;
        }

        CompleteAccept(item, decision);
    }

    private enum AcceptDecision
    {
        Refused,
        Enqueued,
        StartNow,
    }

    private AcceptDecision AcceptUnderLock(CommandEventArgs<TParam, TResult> item)
    {
        if (_isForceLocked)
            return AcceptDecision.Refused;

        // 队列非空或有已出队待启动项时新调用只能排到队尾，不能越过尚未进入 Started 的项。
        if (_pendingQueue.Count == 0 && Volatile.Read(ref _startingInProgress) == 0 && _active.Count < _maxConcurrency)
        {
            _active.Add(item);
            Interlocked.Increment(ref _busyCount);
            return AcceptDecision.StartNow;
        }

        _pendingQueue.Enqueue(item);
        Interlocked.Increment(ref _busyCount);
        return AcceptDecision.Enqueued;
    }

    private void CompleteAccept(CommandEventArgs<TParam, TResult> item, AcceptDecision decision)
    {
        if (decision == AcceptDecision.Refused)
        {
            item.Cts?.Cancel();
            RaiseCanceled(item);
            item.TakeCts()?.Dispose();
            item.CompleteTyped(CommandOutcome.Refused, null, default!);
        }
        else if (decision == AcceptDecision.Enqueued)
        {
            RaiseCommandEventAs(Enqueued, item, CommandEventType.Enqueued);
        }
        else
        {
            _ = ExecuteCoreAsync(item);
        }

        Notify();
    }

    private Task ExecuteCoreAsync(CommandEventArgs<TParam, TResult> item)
    {
        Volatile.Write(ref _startingInProgress, 0);
        RaiseCommandEventAs(Started, item, CommandEventType.Started);

        // 命令体同步完成是最常见路径：非 async 调用、非 async 收尾，热路径零状态机分配。
        if (_resultCommand is not null)
        {
            Task<TResult> task;
            try
            {
                task = _resultCommand(item.ResolveParameter(), TokenFor(item));
            }
            catch (OperationCanceledException)
            {
                return AfterBody(item, CommandOutcome.Canceled, null, default!);
            }
            catch (Exception ex)
            {
                return AfterBody(item, CommandOutcome.Failed, ex, default!);
            }

            if (task.IsCompleted)
            {
                TResult result;
                try
                {
                    result = task.GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    return AfterBody(item, CommandOutcome.Canceled, null, default!);
                }
                catch (Exception ex)
                {
                    return AfterBody(item, CommandOutcome.Failed, ex, default!);
                }

                return AfterBody(item, CommandOutcome.Completed, null, result);
            }

            return AwaitResultBodyAsync(item, task);
        }
        else
        {
            Task task;
            try
            {
                task = _command(item.ResolveParameter(), TokenFor(item));
            }
            catch (OperationCanceledException)
            {
                return AfterBody(item, CommandOutcome.Canceled, null, default!);
            }
            catch (Exception ex)
            {
                return AfterBody(item, CommandOutcome.Failed, ex, default!);
            }

            if (task.IsCompleted)
            {
                try
                {
                    task.GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    return AfterBody(item, CommandOutcome.Canceled, null, default!);
                }
                catch (Exception ex)
                {
                    return AfterBody(item, CommandOutcome.Failed, ex, default!);
                }

                return AfterBody(item, CommandOutcome.Completed, null, default!);
            }

            return AwaitVoidBodyAsync(item, task);
        }
    }

    private static CancellationToken TokenFor(CommandEventArgs<TParam, TResult> item)
        => item.Cts?.Token ?? _defct;

    private async Task AwaitResultBodyAsync(CommandEventArgs<TParam, TResult> item, Task<TResult> task)
    {
        // 慢路径先让回线程池，避免任务在检查后已完成而在调用线程同步重入事件。
        await default(ThreadPoolHop);

        var outcome = CommandOutcome.Completed;
        Exception? failure = null;
        TResult result = default!;

        try
        {
            result = await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            outcome = CommandOutcome.Canceled;
        }
        catch (Exception ex)
        {
            outcome = CommandOutcome.Failed;
            failure = ex;
        }

        await AfterBody(item, outcome, failure, result).ConfigureAwait(false);
    }

    private async Task AwaitVoidBodyAsync(CommandEventArgs<TParam, TResult> item, Task task)
    {
        await default(ThreadPoolHop);

        var outcome = CommandOutcome.Completed;
        Exception? failure = null;

        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            outcome = CommandOutcome.Canceled;
        }
        catch (Exception ex)
        {
            outcome = CommandOutcome.Failed;
            failure = ex;
        }

        await AfterBody(item, outcome, failure, default!).ConfigureAwait(false);
    }

    private Task AfterBody(
        CommandEventArgs<TParam, TResult> item,
        CommandOutcome outcome,
        Exception? failure,
        TResult result)
    {
        if (outcome == CommandOutcome.Completed)
        {
            item.SetTypedResult(result);
            if (item.TryClaimTerminal(CommandEventType.Completed))
            {
                RaiseCommandEventAs(Completed, item, CommandEventType.Completed);
            }
        }
        else if (outcome == CommandOutcome.Canceled)
        {
            RaiseCanceled(item);
        }
        else
        {
            if (item.TryClaimTerminal(CommandEventType.Failed))
            {
                RaiseCommandEventAs(Failed, item, CommandEventType.Failed, failure);
            }
        }

        return FinishExecution(item, outcome, failure, result);
    }

    private Task FinishExecution(
        CommandEventArgs<TParam, TResult> item,
        CommandOutcome outcome,
        Exception? failure,
        TResult result)
    {
        Task completedTask;
        try
        {
            completedTask = OnExecutionCompleted(item);
        }
        catch (Exception ex)
        {
            CompleteSinks(item, outcome, failure, result);
            return Task.FromException(ex);
        }

        if (completedTask.IsCompleted)
        {
            CompleteSinks(item, outcome, failure, result);
            return completedTask.IsFaulted
                ? Task.FromException(completedTask.Exception!.InnerException ?? completedTask.Exception)
                : Task.CompletedTask;
        }

        return FinishExecutionSlow(completedTask, item, outcome, failure, result);
    }

    private static async Task FinishExecutionSlow(
        Task completedTask,
        CommandEventArgs<TParam, TResult> item,
        CommandOutcome outcome,
        Exception? failure,
        TResult result)
    {
        try
        {
            await completedTask.ConfigureAwait(false);
        }
        finally
        {
            CompleteSinks(item, outcome, failure, result);
        }
    }

    private static void CompleteSinks(
        CommandEventArgs<TParam, TResult> item,
        CommandOutcome outcome,
        Exception? failure,
        TResult result)
    {
        item.CompleteTyped(outcome, failure, result);
        item.TakeCts()?.Dispose();
    }

    private Task OnExecutionCompleted(CommandEventArgs<TParam, TResult> item)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            CompleteDisposed(item);
            return Task.CompletedTask;
        }

        if (TryWaitStateLock())
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                _stateLock.Release();
                CompleteDisposed(item);
                return Task.CompletedTask;
            }

            bool hasPending;
            bool locked;
            try
            {
                _active.Remove(item);
                Interlocked.Decrement(ref _busyCount);
                hasPending = _pendingQueue.Count > 0;
                locked = _isForceLocked;
            }
            finally
            {
                _stateLock.Release();
            }

            WaitCancelEmitted(item);
            RaiseCommandEventAs(Exited, item, CommandEventType.Exited);

            if (hasPending && !locked)
            {
                return TryStartPendingAsync();
            }

            RaiseCanExecuteChanged();
            return Task.CompletedTask;
        }

        return OnExecutionCompletedSlow(item);
    }

    private async Task OnExecutionCompletedSlow(CommandEventArgs<TParam, TResult> item)
    {
        try
        {
            await WaitStateLockAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            CompleteDisposed(item);
            return;
        }

        bool hasPending;
        bool locked;
        try
        {
            _active.Remove(item);
            Interlocked.Decrement(ref _busyCount);
            hasPending = _pendingQueue.Count > 0;
            locked = _isForceLocked;
        }
        finally
        {
            _stateLock.Release();
        }

        WaitCancelEmitted(item);
        RaiseCommandEventAs(Exited, item, CommandEventType.Exited);

        if (hasPending && !locked)
        {
            await TryStartPendingAsync().ConfigureAwait(false);
        }
        else
        {
            RaiseCanExecuteChanged();
        }
    }

    // Interrupt/Clear 已经拿走 Canceled 的投递权但还没投出去时，Exited 必须排在它之后。
    private static void WaitCancelEmitted(CommandEventArgs<TParam, TResult> item)
    {
        if (!item.IsCancelClaimed || item.IsCancelEmitted)
            return;

        var spin = new SpinWait();
        while (!item.IsCancelEmitted)
        {
            spin.SpinOnce();
        }
    }

    // Dispose 与收尾竞争时仍要摘掉活跃项并给忙碌计数收尾，否则 IsBusy 永久为真。
    private void CompleteDisposed(CommandEventArgs<TParam, TResult> item)
    {
        if (_stateLock.Wait(TimeSpan.FromMilliseconds(100)))
        {
            try
            {
                _active.Remove(item);
            }
            finally
            {
                _stateLock.Release();
            }

            Interlocked.Decrement(ref _busyCount);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _stateLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    _active.Remove(item);
                }
                finally
                {
                    _stateLock.Release();
                }

                Interlocked.Decrement(ref _busyCount);
            }
            catch (Exception)
            {
                Interlocked.Decrement(ref _busyCount);
            }
        });
    }

    private Task FaultedDisposed()
        => Task.FromException(new ObjectDisposedException(GetType().FullName));

    /// <inheritdoc />
    public Task LockAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return FaultedDisposed();

        if (TryWaitStateLock())
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                _stateLock.Release();
                return FaultedDisposed();
            }

            try
            {
                _userLocked = true;
                RecomputeForceLocked();
            }
            finally
            {
                _stateLock.Release();
            }

            Notify();
            return Task.CompletedTask;
        }

        return LockAsyncSlow();
    }

    private async Task LockAsyncSlow()
    {
        await LockCoreAsync(user: true).ConfigureAwait(false);
        Notify();
    }

    // user: true = 宿主显式 Lock；false = Interrupt/Clear 的临时借用。两者分开计数。
    private async Task LockCoreAsync(bool user)
    {
        await WaitStateLockAsync().ConfigureAwait(false);
        try
        {
            if (user) _userLocked = true;
            else _borrowCount++;
            RecomputeForceLocked();
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private void RecomputeForceLocked()
        => _isForceLocked = _userLocked || _borrowCount > 0;

    /// <inheritdoc />
    public Task UnlockAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return FaultedDisposed();

        if (TryWaitStateLock())
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                _stateLock.Release();
                return FaultedDisposed();
            }

            try
            {
                _userLocked = false;
                RecomputeForceLocked();
            }
            finally
            {
                _stateLock.Release();
            }

            Notify();
            return TryStartPendingAsync();
        }

        return UnlockAsyncSlow();
    }

    private async Task UnlockAsyncSlow()
    {
        await WaitStateLockAsync().ConfigureAwait(false);
        try
        {
            _userLocked = false;
            RecomputeForceLocked();
        }
        finally
        {
            _stateLock.Release();
        }

        Notify();
        await TryStartPendingAsync().ConfigureAwait(false);
    }

    // 只归还 Interrupt/Clear 自己借的那一份；用户的锁与其它借锁方不受影响。
    private async Task RestoreBorrowedLockAsync()
    {
        await WaitStateLockAsync().ConfigureAwait(false);
        try
        {
            if (_borrowCount > 0) _borrowCount--;
            RecomputeForceLocked();
        }
        finally
        {
            _stateLock.Release();
        }

        Notify();
        await TryStartPendingAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task InterruptAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return FaultedDisposed();

        if (TryWaitStateLock())
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                _stateLock.Release();
                return FaultedDisposed();
            }

            bool idle;
            try
            {
                idle = _active.Count == 0 && _pendingQueue.Count == 0;
            }
            finally
            {
                _stateLock.Release();
            }

            if (idle)
            {
                Notify();
                RaiseCanExecuteChanged();
                return Task.CompletedTask;
            }
        }

        return InterruptAsyncSlow();
    }

    private async Task InterruptAsyncSlow()
    {
        List<CommandEventArgs<TParam, TResult>>? activeToCancel = null;

        await LockCoreAsync(user: false).ConfigureAwait(false);

        await WaitStateLockAsync().ConfigureAwait(false);
        try
        {
            foreach (var it in _active)
            {
                if (it.TryClaimTerminal(CommandEventType.Canceled))
                    (activeToCancel ??= []).Add(it);
            }
            _active.Clear();
        }
        finally
        {
            _stateLock.Release();
        }

        if (activeToCancel is not null)
        {
            foreach (var it in activeToCancel)
            {
                // 先报 Canceled 再取消：取消回调可能同步续跑命令体，先报才能保证 Canceled 一定早于 Exited。
                EmitCanceled(it);
                try
                {
                    it.Cts?.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // 命令体可能已经自行跑完并释放了源 —— 那就不用取消了。
                }
                catch (AggregateException)
                {
                    // 命令体在 token 上注册的取消回调抛了异常；不能让它跳过还锁。
                }
            }
        }

        await RestoreBorrowedLockAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task ClearAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return FaultedDisposed();

        if (TryWaitStateLock())
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                _stateLock.Release();
                return FaultedDisposed();
            }

            bool idle;
            try
            {
                idle = _active.Count == 0 && _pendingQueue.Count == 0;
            }
            finally
            {
                _stateLock.Release();
            }

            if (idle)
            {
                Notify();
                RaiseCanExecuteChanged();
                return Task.CompletedTask;
            }
        }

        return ClearAsyncSlow();
    }

    private async Task ClearAsyncSlow()
    {
        List<CommandEventArgs<TParam, TResult>>? activeToCancel = null;
        List<CommandEventArgs<TParam, TResult>>? pendingToCancel = null;

        await LockCoreAsync(user: false).ConfigureAwait(false);

        await WaitStateLockAsync().ConfigureAwait(false);
        try
        {
            foreach (var it in _active)
            {
                if (it.TryClaimTerminal(CommandEventType.Canceled))
                    (activeToCancel ??= []).Add(it);
            }
            _active.Clear();

            while (_pendingQueue.Count > 0)
            {
                var item = _pendingQueue.Dequeue();
                Interlocked.Decrement(ref _busyCount);
                item.TryClaimTerminal(CommandEventType.Canceled);
                (pendingToCancel ??= []).Add(item);
            }
        }
        finally
        {
            _stateLock.Release();
        }

        if (pendingToCancel is not null)
        {
            foreach (var it in pendingToCancel)
            {
                RaiseCommandEventAs(Dequeued, it, CommandEventType.Dequeued);
            }

            foreach (var it in pendingToCancel)
            {
                EmitCanceled(it);
                it.Cts?.Cancel();
                it.TakeCts()?.Dispose();
                it.CompleteTyped(CommandOutcome.Canceled, null, default!);
            }
        }

        if (activeToCancel is not null)
        {
            foreach (var it in activeToCancel)
            {
                EmitCanceled(it);
                try
                {
                    it.Cts?.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
                catch (AggregateException)
                {
                }
            }
        }

        await RestoreBorrowedLockAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task ContinueAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return FaultedDisposed();

        if (TryWaitStateLock())
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                _stateLock.Release();
                return FaultedDisposed();
            }

            bool locked;
            try
            {
                locked = _isForceLocked;
            }
            finally
            {
                _stateLock.Release();
            }

            if (locked)
            {
                return Task.CompletedTask;
            }

            return TryStartPendingAsync();
        }

        return ContinueAsyncSlow();
    }

    private async Task ContinueAsyncSlow()
    {
        var locked = false;

        await WaitStateLockAsync().ConfigureAwait(false);
        try
        {
            locked = _isForceLocked;
        }
        finally
        {
            _stateLock.Release();
        }

        if (locked)
        {
            return;
        }

        await TryStartPendingAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="semaphore"/> is less than 1.</exception>
    public Task ChangeSemaphoreAsync(int semaphore)
    {
        if (semaphore < 1)
            return Task.FromException(new ArgumentOutOfRangeException(nameof(semaphore), semaphore, "Semaphore must be >= 1."));

        if (Volatile.Read(ref _disposed) != 0)
            return FaultedDisposed();

        if (TryWaitStateLock())
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                _stateLock.Release();
                return FaultedDisposed();
            }

            try
            {
                _maxConcurrency = semaphore;
            }
            finally
            {
                _stateLock.Release();
            }

            return TryStartPendingAsync();
        }

        return ChangeSemaphoreAsyncSlow(semaphore);
    }

    private async Task ChangeSemaphoreAsyncSlow(int semaphore)
    {
        await WaitStateLockAsync().ConfigureAwait(false);
        try
        {
            _maxConcurrency = semaphore;
        }
        finally
        {
            _stateLock.Release();
        }

        await TryStartPendingAsync().ConfigureAwait(false);
    }

    private CommandEventArgs<TParam, TResult>? DequeuePendingUnderLock()
    {
        if (_pendingQueue.Count == 0 ||
            _active.Count >= _maxConcurrency ||
            _isForceLocked)
        {
            return null;
        }

        var next = _pendingQueue.Dequeue();
        OnPendingActivation();
        _active.Add(next);
        Volatile.Write(ref _startingInProgress, 1);
        return next;
    }

    private void StartPending(CommandEventArgs<TParam, TResult> item)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            Volatile.Write(ref _startingInProgress, 0);
            _ = FinishExecution(
                item,
                CommandOutcome.Failed,
                new ObjectDisposedException(GetType().FullName),
                default!);
            return;
        }

        if (item.IsFinished)
        {
            Volatile.Write(ref _startingInProgress, 0);
            _ = FinishExecution(item, CommandOutcome.Canceled, null, default!);
            return;
        }

        RaiseCommandEventAs(Dequeued, item, CommandEventType.Dequeued);

        if (item.IsFinished)
        {
            Volatile.Write(ref _startingInProgress, 0);
            _ = FinishExecution(item, CommandOutcome.Canceled, null, default!);
            return;
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            Volatile.Write(ref _startingInProgress, 0);
            _ = FinishExecution(
                item,
                CommandOutcome.Failed,
                new ObjectDisposedException(GetType().FullName),
                default!);
            return;
        }

        _ = ExecuteCoreAsync(item);
    }

    private Task TryStartPendingAsync()
    {
        if (Volatile.Read(ref _disposed) != 0) return Task.CompletedTask;

        if (TryWaitStateLock())
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                _stateLock.Release();
                return Task.CompletedTask;
            }

            if (_drainingPending)
            {
                _stateLock.Release();
                RaiseCanExecuteChanged();
                return Task.CompletedTask;
            }

            return RunDrainOwnedLocked();
        }

        return TryStartPendingAsyncSlow();
    }

    // 进入时持锁且未持有排空权；每次只出队一个再释放锁执行事件与启动，避免同步体递归和批量预留窗口。
    private Task RunDrainOwnedLocked()
    {
        while (true)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                _drainingPending = false;
                _stateLock.Release();
                return Task.CompletedTask;
            }

            var next = DequeuePendingUnderLock();
            if (next is null)
            {
                _drainingPending = false;
                _stateLock.Release();
                RaiseCanExecuteChanged();
                return Task.CompletedTask;
            }

            _drainingPending = true;
            _stateLock.Release();
            StartPending(next);
            RaiseCanExecuteChanged();

            if (!TryWaitStateLock())
                return ContinueDrainSlowAsync();

            if (Volatile.Read(ref _disposed) != 0)
            {
                _drainingPending = false;
                _stateLock.Release();
                return Task.CompletedTask;
            }
        }
    }

    private async Task TryStartPendingAsyncSlow()
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        try
        {
            await WaitStateLockAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            _stateLock.Release();
            return;
        }

        if (_drainingPending)
        {
            _stateLock.Release();
            RaiseCanExecuteChanged();
            return;
        }

        await RunDrainOwnedLocked().ConfigureAwait(false);
    }

    private async Task ContinueDrainSlowAsync()
    {
        while (true)
        {
            try
            {
                await WaitStateLockAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            if (Volatile.Read(ref _disposed) != 0)
            {
                _drainingPending = false;
                _stateLock.Release();
                return;
            }

            var next = DequeuePendingUnderLock();
            if (next is null)
            {
                _drainingPending = false;
                _stateLock.Release();
                RaiseCanExecuteChanged();
                return;
            }

            _stateLock.Release();
            StartPending(next);
            RaiseCanExecuteChanged();
        }
    }

    /// <summary>
    /// Releases the command and rejects every call that has not finished.
    /// </summary>
    /// <remarks>
    /// <para>
    /// New calls and every control call (<c>Lock</c>/<c>Interrupt</c>/…) fail with
    /// <see cref="ObjectDisposedException"/>; waiters already parked on the state lock are woken and fail the same
    /// way; queued calls are completed with <see cref="CommandOutcome.Failed"/> carrying that exception. An
    /// execution whose body is already running is allowed to finish — its sink is completed by its own finally.
    /// </para>
    /// <para>
    /// A command that is merely dropped needs no teardown: the lock and its wake source hold no unmanaged
    /// resource, so they are left to the GC rather than disposed under a possible holder. Disposal is final.
    /// </para>
    /// </remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        // 唤醒所有挂在状态门上的等待者；它们以 ObjectDisposedException 结束。
        _disposeCts.Cancel();

        // 排队项不占锁，但它们等的是各自的 sink；尽力在短窗口内把它们一并收掉。
        if (_stateLock.Wait(TimeSpan.FromMilliseconds(100)))
        {
            try { DrainPendingOnDispose(); }
            finally { _stateLock.Release(); }
        }
        else
        {
            // 有人正持锁：等它释放后再收；不在这里阻塞调用方。
            _ = Task.Run(async () =>
            {
                try
                {
                    await _stateLock.WaitAsync().ConfigureAwait(false);
                    try { DrainPendingOnDispose(); }
                    finally { _stateLock.Release(); }
                }
                catch (Exception) { }
            });
        }
    }

    // 仅 Debug 构建调用：Release 下调用点被 [Conditional] 移除，测试钩子不进入生产路径。
    [Conditional("DEBUG")]
    private void OnPendingActivation() => PendingActivationBarrier?.Invoke();

    private void DrainPendingOnDispose()
    {
        var disposed = new ObjectDisposedException(GetType().FullName);
        while (_pendingQueue.Count > 0)
        {
            var item = _pendingQueue.Dequeue();
            Interlocked.Decrement(ref _busyCount);
            item.Cts?.Cancel();
            item.TakeCts()?.Dispose();
            item.CompleteTyped(CommandOutcome.Failed, disposed, default!);
        }
    }
}
