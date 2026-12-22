namespace VeloxDev.MVVM;

/// <summary>
/// Handles one lifecycle stage of an execution.
/// </summary>
/// <param name="e">The stage that was reached.</param>
public delegate void CommandEventHandler(CommandEventArgs e);

/// <summary>
/// One stage of one execution, as reported by <see cref="IVeloxCommand"/>'s events.
/// </summary>
/// <remarks>
/// <para>
/// Every stage of an execution carries the same <see cref="Parameter"/> and <see cref="Cts"/>, so a handler can
/// correlate the stages of a single execution with each other.
/// </para>
/// <para>
/// <see cref="Exception"/> is populated only on <see cref="CommandEventType.Failed"/>; every other stage,
/// including <see cref="CommandEventType.Exited"/>, leaves it <see langword="null"/>. Do not treat
/// <see cref="CommandEventType.Exited"/> as a success signal.
/// </para>
/// </remarks>
public class CommandEventArgs(
    object? parameter,
    CommandEventType type,
    Exception? ex = null,
    CancellationTokenSource? cts = null)
{
    private CancellationTokenSource? _cts = cts;

    /// <summary>
    /// Creates the object-shaped projection of one execution stage, leaving <see cref="Parameter"/> to a
    /// subclass.
    /// </summary>
    /// <param name="type">The stage to report.</param>
    /// <param name="ex">The failure the stage should carry, if any.</param>
    /// <param name="cts">This execution's cancellation source, if it has one.</param>
    /// <remarks>
    /// For a subclass that holds the argument in its own typed field, which is what keeps a value-type parameter
    /// from being boxed on the way in. The base slot stays <see langword="null"/> and the subclass overrides
    /// <see cref="Parameter"/>.
    /// </remarks>
    protected CommandEventArgs(CommandEventType type, Exception? ex, CancellationTokenSource? cts)
        : this(null, type, ex, cts)
    {
    }

    /// <summary>
    /// The argument passed to <see cref="System.Windows.Input.ICommand.Execute"/>.
    /// </summary>
    /// <remarks>
    /// Virtual so that <see cref="CommandEventArgs{TParam, TResult}"/> can hand back its own typed argument.
    /// Reading it through this member boxes a value type; reading the subclass's typed member does not.
    /// </remarks>
    public virtual object? Parameter => parameter;

    /// <summary>The failure that ended the execution, on <see cref="CommandEventType.Failed"/> only.</summary>
    public Exception? Exception { get; } = ex;

    /// <summary>The lifecycle stage this instance reports.</summary>
    public CommandEventType EventType { get; } = type;

    // 这次执行的取消源；命令体的形参里没有 token 的形态下为 null。
    // 故意不公开：命令在本次执行结束时就会把它释放掉，暴露出去只会让人从 Exited 里读到一个正在失效的对象。
    // Interrupt/Clear 经它取消，命令之外没有第二个取用者。
    internal CancellationTokenSource? Cts
    {
        get => _cts;
        set => _cts = value;
    }

    /// <summary>
    /// Takes ownership of <see cref="Cts"/>, leaving the property <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// Exactly one caller can win, which is what makes disposal safe to attempt from more than one place at
    /// once. The winner is responsible for disposing it.
    /// </remarks>
    internal CancellationTokenSource? TakeCts() => Interlocked.Exchange(ref _cts, null);

    // 等结果的槽，只有等待型入口会挂上它；泛型子类与这里共用同一个槽，省一个引用字段。
    // With() 产生的副本不带 —— 副本不该能收尾。
    private object? _completionSlot;

    internal TaskCompletionSource<CommandCompletion>? Completion
    {
        get => _completionSlot as TaskCompletionSource<CommandCompletion>;
        set => _completionSlot = value;
    }

    internal object? CompletionSlot
    {
        get => _completionSlot;
        set => _completionSlot = value;
    }

    // 无 sink 的同步等待标记：完成方把终态写进槽，等待方再决定返回 Task 还是补挂 TCS。
    internal static readonly object CompletionWaiting = new();
    internal static readonly object CompletionCompleted = new();
    internal static readonly object CompletionCanceled = new();
    internal static readonly object CompletionRefused = new();

    internal object? ReadCompletionSlot() => Volatile.Read(ref _completionSlot);

    internal void MarkCompletionWaiting() => Volatile.Write(ref _completionSlot, CompletionWaiting);

    internal bool TryReplaceCompletionSlot(object expected, object? value)
        => Interlocked.CompareExchange(ref _completionSlot, value, expected) == expected;

    internal bool TrySetSyncCompletion(CommandOutcome outcome, Exception? exception)
    {
        var value = outcome switch
        {
            CommandOutcome.Completed => CompletionCompleted,
            CommandOutcome.Failed => (object?)exception ?? new InvalidOperationException("The execution failed."),
            CommandOutcome.Canceled => CompletionCanceled,
            _ => CompletionRefused,
        };

        return Interlocked.CompareExchange(ref _completionSlot, value, CompletionWaiting) == CompletionWaiting;
    }

    // 终态所有权：低两位记唯一的终态事件（0=未定）。
    // 终态只能有一个声明者，杜绝 Canceled 晚于 Completed 或在终态事件上互相覆盖。
    private const int TerminalMask = 3;
    private const int TerminalCanceled = 3;
    private const int EventBusyFlag = 4;
    private const int TypedParameterFlag = 8;
    private const int EventBusyWaiterFlag = 16;
    private const int ExternalCancelFlag = 32;
    private const int StartedReachedFlag = 64;
    private const int EnqueuedPendingFlag = 128;
    private int _terminalState;

    // 泛型子类是否有类型化参数：塞进终态字的常量位，避免为布尔字段多占一个对齐槽。
    internal void MarkTypedParameter() => _terminalState |= TypedParameterFlag;

    internal bool HasTypedParameter => (Volatile.Read(ref _terminalState) & TypedParameterFlag) != 0;

    internal bool TryClaimTerminal(CommandEventType type)
    {
        var terminal = type switch
        {
            CommandEventType.Completed => 1,
            CommandEventType.Failed => 2,
            CommandEventType.Canceled => TerminalCanceled,
            _ => 0,
        };

        if (terminal == 0)
            return false;

        var current = Volatile.Read(ref _terminalState);
        if ((current & TerminalMask) != 0)
            return false;

        var updated = (current & ~TerminalMask) | terminal;
        return Interlocked.CompareExchange(ref _terminalState, updated, current) == current;
    }

    // Interrupt/Clear 抢占取消终态时同时立起外部取消标记，收尾线程据此把 Exited 排进对应事件 lane。
    internal bool TryClaimExternalCancel()
    {
        var current = Volatile.Read(ref _terminalState);
        if ((current & TerminalMask) != 0)
            return false;

        var updated = (current & ~TerminalMask) | TerminalCanceled | ExternalCancelFlag;
        return Interlocked.CompareExchange(ref _terminalState, updated, current) == current;
    }

    internal bool IsFinished => (Volatile.Read(ref _terminalState) & TerminalMask) != 0;

    internal bool IsExternalCancel => (Volatile.Read(ref _terminalState) & ExternalCancelFlag) != 0;

    internal void MarkStartedReached() => OrTerminalState(StartedReachedFlag);

    internal bool HasStartedReached => (Volatile.Read(ref _terminalState) & StartedReachedFlag) != 0;

    internal void MarkEnqueuedPending() => OrTerminalState(EnqueuedPendingFlag);

    internal bool IsEnqueuedPending => (Volatile.Read(ref _terminalState) & EnqueuedPendingFlag) != 0;

    internal void ClearEnqueuedPending()
    {
        int current, updated;
        do
        {
            current = Volatile.Read(ref _terminalState);
            updated = current & ~EnqueuedPendingFlag;
        }
        while (Interlocked.CompareExchange(ref _terminalState, updated, current) != current);
    }

    // 预终态事件（Enqueued/Dequeued/Started）与外部取消竞争时用 EventBusy 串行化：
    // 事件要么在 Canceled lane 启动前完整跑完，要么看到终态已抢先声明而被抑制。
    internal bool TryBeginEventDispatch()
    {
        var current = Volatile.Read(ref _terminalState);
        if ((current & (TerminalMask | EventBusyFlag)) != 0)
            return false;

        var updated = current | EventBusyFlag;
        return Interlocked.CompareExchange(ref _terminalState, updated, current) == current;
    }

    internal void EndEventDispatch()
    {
        int current, updated;
        do
        {
            current = Volatile.Read(ref _terminalState);
            updated = current & ~EventBusyFlag;
        }
        while (Interlocked.CompareExchange(ref _terminalState, updated, current) != current);

        if ((current & EventBusyWaiterFlag) != 0)
        {
            lock (this)
            {
                Monitor.PulseAll(this);
            }
        }
    }

    internal void WaitForEventDispatch()
    {
        if ((Volatile.Read(ref _terminalState) & EventBusyFlag) == 0)
            return;

        OrTerminalState(EventBusyWaiterFlag);
        if ((Volatile.Read(ref _terminalState) & EventBusyFlag) == 0)
            return;

        lock (this)
        {
            while ((Volatile.Read(ref _terminalState) & EventBusyFlag) != 0)
            {
                Monitor.Wait(this);
            }
        }
    }

    private int OrTerminalState(int flags)
    {
        int current, updated;
        do
        {
            current = Volatile.Read(ref _terminalState);
            updated = current | flags;
        }
        while (Interlocked.CompareExchange(ref _terminalState, updated, current) != current);
        return current;
    }

    // 恰好收尾一次。没有等的人在时是空操作。
    internal void Complete(CommandOutcome outcome, Exception? exception, object? result = null)
        => Completion?.TrySetResult(new CommandCompletion(outcome, exception, result));

    /// <summary>
    /// Projects this instance onto another lifecycle stage, keeping the parameter, the cancellation source and —
    /// unless another is given — the failure.
    /// </summary>
    /// <param name="newType">The stage to report.</param>
    /// <param name="ex">
    /// The failure the new instance should carry. When omitted, the receiver's own failure is kept instead.
    /// </param>
    /// <remarks>
    /// The command itself never hits that fallback: it projects from the execution's origin instance, which is
    /// created without an exception and never mutated, so <see cref="CommandEventType.Failed"/> is the only stage
    /// that comes out carrying one. The fallback only matters to a caller chaining <see cref="With"/> by hand.
    /// </remarks>
    public CommandEventArgs With(CommandEventType newType, Exception? ex = null)
        => new(Parameter, newType, ex ?? Exception, Cts);
}
