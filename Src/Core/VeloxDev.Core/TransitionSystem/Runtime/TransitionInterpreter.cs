using System.Diagnostics;
using VeloxDev.Threading;
using VeloxDev.Timing;

namespace VeloxDev.TransitionSystem.Abstractions;

/// <summary>The interpreter base for a host with a dispatcher priority.</summary>
public abstract class TransitionInterpreterCore<
    TTransitionEffectCore,
    TPriorityCore> : TransitionInterpreterCore, ITransitionInterpreter<TPriorityCore>
    where TTransitionEffectCore : ITransitionEffect<TPriorityCore>
{
    /// <inheritdoc />
    public virtual Task Execute(
        object target,
        SamplerSet<TPriorityCore> frameSet,
        ITransitionEffect<TPriorityCore> effect,
        CancellationTokenSource cts)
    {
        return ExecuteSamplingLoopAsync(
            target,
            frameSet,
            effect,
            cts,
            easedT => frameSet.Apply(target, easedT, effect.Priority));
    }
}

/// <summary>The interpreter base for a host with no dispatcher priority.</summary>
public abstract class TransitionInterpreterCore<
    TTransitionEffectCore> : TransitionInterpreterCore, ITransitionInterpreter<NonPriority>
    where TTransitionEffectCore : ITransitionEffectCore
{
    /// <summary>
    /// Entry point for a host with no dispatcher priority. Sampling stays on the priority-free path
    /// (<c>frameSet.Apply(target, easedT)</c>), so <see cref="NonPriority"/> costs nothing per frame.
    /// </summary>
    public virtual Task Execute(
        object target,
        SamplerSet<NonPriority> frameSet,
        ITransitionEffect<NonPriority> effect,
        CancellationTokenSource cts)
    {
        return ExecuteSamplingLoopAsync(
            target,
            frameSet,
            effect,
            cts,
            easedT => frameSet.Apply(target, easedT));
    }
}

/// <summary>The interpreter base: the sampling loop and the effect callbacks it drives.</summary>
public abstract class TransitionInterpreterCore : IDisposable
{
    /// <summary>The cancellation source of the current run, or <see langword="null"/> when none is running.</summary>
    protected CancellationTokenSource? cts = null;
    private ReusableTimerWait? _wait;
    private FramePacerCore? _pacer;
    private bool _pacerResolved;

    // 这一趟跑到的位置：Loop 是本段的第几轮（0 起），Cycle 是整条运行的第几趟。主循环每轮开头刷新它们，
    // EmitFrame 只负责抄到 Args 上 —— 回调是缓存好的静态委托，闭包这两个值会让每帧多一次分配。
    private int _loop;
    private long _cycle;

    // 帧的时间：DeltaTime 是距上一帧推进了多少，TotalTime 是本段开工以来的累计（不随趟重置，趟位由 Loop 表达）。
    private double _lastElapsedMs;
    private double _totalMs;

    /// <summary>The arguments handed to every effect callback of one animation.</summary>
    public virtual TransitionEventArgs Args { get; set; } = new();

    /// <summary>
    /// The host's own frame pacer, or null to wait on the default thread-pool timer.
    /// </summary>
    /// <param name="target">The object being sampled — whose thread this loop belongs on.</param>
    /// <param name="affinity">
    /// The host the frame set was built with, and the very instance whose <c>Post</c> runs every property write. A
    /// host should derive the pacer from <c>affinity.ThreadFor(target)</c>: a pacer that disagrees with the write
    /// path turns every frame into a dispatch, which is the one thing the sampling path is built to avoid.
    /// </param>
    /// <remarks>
    /// Called at most once per run, before the loop's first frame, and still synchronously on the thread the loop was
    /// started on — so an implementation may also capture the current thread's dispatcher. See
    /// <see cref="FramePacerCore"/> for why waiting on that thread is the only allocation-free way to keep the loop
    /// there.
    /// <para>
    /// <see cref="ThreadRef.None"/> and null are both supported answers and mean the loop waits on the default
    /// thread-pool timer.
    /// </para>
    /// </remarks>
    protected virtual FramePacerCore? CreateFramePacer(object target, IThreadAffinity affinity) => null;

    /// <summary>
    /// Arranges for <paramref name="continuation"/> to run once, no earlier than <paramref name="interval"/> from
    /// now, or as soon as <paramref name="cancellationToken"/> is cancelled.
    /// </summary>
    /// <remarks>
    /// The default reuses one timer for the whole loop. The timeline is what makes a frame correct, so this only
    /// decides how often the loop looks: waking late is merely a frame drawn further along.
    /// <para>
    /// Must not block the calling thread, and must invoke <paramref name="continuation"/> exactly once — including
    /// when cancelled. An implementation that simply stopped calling back would park the loop for good; nothing else
    /// would wake it.
    /// </para>
    /// </remarks>
    protected virtual void ArmNextFrame(Action continuation, TimeSpan interval, CancellationToken cancellationToken)
    {
        // 已经取消就立刻放行，不等一个间隔：否则一次 Stop 要等到下一帧才生效，而这里不必花任何代价。
        if (cancellationToken.IsCancellationRequested)
        {
            continuation();
            return;
        }

        if (_pacer is not null)
        {
            _pacer.Schedule(continuation, interval, cancellationToken);
            return;
        }

        (_wait ??= new ReusableTimerWait()).Schedule(continuation, interval, cancellationToken);
    }

    /// <summary>
    /// The awaitable the sampling loop waits through. Routed through <see cref="ArmNextFrame"/> so an override is
    /// what actually decides the wait.
    /// </summary>
    /// <remarks>
    /// Implements <see cref="System.Runtime.CompilerServices.INotifyCompletion"/> and deliberately <b>not</b>
    /// <c>ICriticalNotifyCompletion</c>, so the builder flows the caller's <see cref="ExecutionContext"/> into the
    /// continuation instead of suppressing it.
    /// <para>
    /// That does <b>not</b> keep the loop on the UI thread: restoring the <see cref="SynchronizationContext"/> is
    /// <c>Task</c>'s doing, so a custom awaiter's continuation resumes on whatever thread completed the wait. A loop
    /// started on a UI thread therefore drifts to a pool thread after its first frame unless the host supplied a
    /// pacer, and the effect's <c>Update</c>/<c>LateUpdate</c> callbacks run there; the property writes are
    /// marshalled either way, because <see cref="SamplerSet{TPriorityCore}.Apply"/> goes through the host.
    /// </para>
    /// </remarks>
    internal readonly struct FrameWait(TransitionInterpreterCore interpreter, TimeSpan interval, CancellationToken token)
        : System.Runtime.CompilerServices.INotifyCompletion
    {
        public FrameWait GetAwaiter() => this;

        /// <summary>Always false: arming is what completes the wait, so there is nothing to short-circuit.</summary>
        public bool IsCompleted => false;

        /// <summary>Throws when the wait was ended by cancellation rather than by the interval elapsing.</summary>
        public void GetResult() => token.ThrowIfCancellationRequested();

        public void OnCompleted(Action continuation) => interpreter.ArmNextFrame(continuation, interval, token);
    }

    /// <summary>
    /// Timeline-driven continuous sampling loop: the normalized time is the distance from the running pass's anchor
    /// into the animation's <see cref="ITimeSource"/>, so <see cref="Task.Delay(TimeSpan)"/> is never a
    /// timing source — its imprecision does not affect correctness. The yield interval is capped at
    /// <c>1000 / FPS</c> ms (<c>FPS</c> is a maximum sample rate, not a frame grid): this bounds the allocation rate
    /// and prevents the loop from flooding the UI render thread when the system timer resolution is fine (e.g.
    /// <c>timeBeginPeriod(1)</c> would otherwise push <c>Task.Delay(1)</c> to ~1000Hz). Each pass samples eased time
    /// in [0,1] and applies via the frame set (which marshals the writes to the UI thread). The final frame of each
    /// pass is the exact endpoint.
    /// </summary>
    /// <remarks>
    /// <b>An exception never leaves this method.</b> A callback, a sampler or a host that throws ends the run and is
    /// reported through the effect's <c>Error</c>; the run then unwinds down its normal cancellation path so that
    /// <c>Canceled</c> and <c>Finally</c> still fire and the loop's own resources are still released.
    /// </remarks>
    protected async Task ExecuteSamplingLoopAsync<TPriorityCore>(
        object target,
        SamplerSet<TPriorityCore> frameSet,
        ITransitionEffectCore effect,
        CancellationTokenSource cts,
        Action<double> apply)
    {
        this.cts = cts;
        frameSet.SetCancellation(cts);
        var run = frameSet.Run;
        var durationMs = effect.Duration.TotalMilliseconds;
        var foreverloop = effect.LoopTime == int.MaxValue;

        // 计数器整趟共用，而一段只是链中的一段，所以本段的环按它自己起点时的计数器起算。少了这个偏移，
        // 链里第二段一上来计数就已越过 LoopTime，头一趟之前就 break：报了 Start 与 Completed 却一帧不写。
        var startCycle = run.Cycle;
        _lastElapsedMs = 0d;
        _totalMs = 0d;
        StampPosition();
        var diagnostics = new TransitionDiagnostics(effect, target, Args);
        frameSet.SetDiagnostics(diagnostics);

        try
        {
            // Resolved here rather than on the first arm: everything up to the first await in this method still runs
            // synchronously on the thread that started the loop, which is the thread a host's timer has to be built
            // on (Avalonia's DispatcherTimer and WinForms' Timer tick on their creating thread and cannot name one).
            // `_pacerResolved` is still needed because null is a meaningful answer: it means "asked once, and the
            // answer was no".
            if (!_pacerResolved)
            {
                _pacerResolved = true;
                _pacer = CreateFramePacer(target, frameSet.Host);
            }

            if (Report(effect, target, Args, diagnostics, ErrorStage.Start, StartCallback))
            {
                throw new OperationCanceledException();
            }
            while (true)
            {
                // 计数器是读来的不是存下的，所以 Seek 仍能把动画挪到另一趟：这个环没有自己的「第几趟」。
                // 零时长的趟不占时间，也只有它能表示趟位。相对本段起点读：Seek 照旧重定位，链中更早的段不算在它头上。
                if (!foreverloop && run.Cycle - startCycle > effect.LoopTime) break;

                _cycle = run.Cycle;
                _loop = (int)(run.Cycle - startCycle);

                if (cts.IsCancellationRequested || Args.Handled) throw new OperationCanceledException();
                await RunPassAsync(target, effect, run, durationMs, cts, apply, diagnostics, forward: true);
                if (effect.IsAutoReverse)
                {
                    if (cts.IsCancellationRequested || Args.Handled) throw new OperationCanceledException();
                    await RunPassAsync(target, effect, run, durationMs, cts, apply, diagnostics, forward: false);
                }
                run.NextCycle();
            }
            Report(effect, target, Args, diagnostics, ErrorStage.Completed, CompletedCallback);
        }
        catch (OperationCanceledException)
        {
            Report(effect, target, Args, diagnostics, ErrorStage.Canceled, CanceledCallback);
        }
        catch (Exception exception)
        {
            // 任何一条没在本地报过的逃逸路径，都在这里收口。
            diagnostics.Error(ErrorStage.Run, exception);
            Report(effect, target, Args, diagnostics, ErrorStage.Canceled, CanceledCallback);
        }
        finally
        {
            // Nested, so a throwing callback cannot take the loop's own resources with it. The callback is host code
            // and a host may throw from it; the resources are this loop's, and a host's pacer can own a live timer
            // whose only release point is its own Dispose — so skipping this leaks one timer per animation.
            try
            {
                Report(effect, target, Args, diagnostics, ErrorStage.Finally, FinallyCallback);
            }
            finally
            {
                // The loop is over, so this is where its own resources stop being needed — releasing them here rather
                // than in Dispose() covers every caller, including a test that drives the interpreter directly, and
                // releases the pacer without cancelling the token source, which is not always this interpreter's to
                // cancel (the scheduler resolves it from the caller, and Transition hands one source to every segment).
                ReleaseLoopResources();
            }
        }
    }

    /// <summary>Runs one callback, reporting rather than propagating whatever it throws. True when it threw.</summary>
    /// <remarks>
    /// The callback arrives as an argument rather than as a closure written at the call site: the frame path runs
    /// these three times per frame, and a lambda there would capture the frame's locals and allocate every time.
    /// </remarks>
    private static bool Report(
        ITransitionEffectCore effect,
        object target,
        TransitionEventArgs args,
        TransitionDiagnostics diagnostics,
        ErrorStage stage,
        Action<ITransitionEffectCore, object, TransitionEventArgs> callback)
    {
        try { callback(effect, target, args); return false; }
        catch (Exception exception) { diagnostics.Error(stage, exception); return true; }
    }

    private static bool ReportMarshaling(Action<double> apply, double easedT, TransitionDiagnostics diagnostics)
    {
        try { apply(easedT); return false; }
        catch (Exception exception) { diagnostics.Error(ErrorStage.Marshaling, exception); return true; }
    }

    // 把这一趟的位置落到共享的那个 Args 实例上。主循环每轮开头刷新 _loop/_cycle，这里只负责抄。
    private void StampPosition()
    {
        Args.Loop = _loop;
        Args.Cycle = _cycle;
    }

    private static readonly Action<ITransitionEffectCore, object, TransitionEventArgs> UpdateCallback = static (e, t, a) => e.InvokeUpdate(t, a);
    private static readonly Action<ITransitionEffectCore, object, TransitionEventArgs> LateUpdateCallback = static (e, t, a) => e.InvokeLateUpdate(t, a);
    private static readonly Action<ITransitionEffectCore, object, TransitionEventArgs> StartCallback = static (e, t, a) => e.InvokeStart(t, a);
    private static readonly Action<ITransitionEffectCore, object, TransitionEventArgs> CompletedCallback = static (e, t, a) => e.InvokeCompleted(t, a);
    private static readonly Action<ITransitionEffectCore, object, TransitionEventArgs> CanceledCallback = static (e, t, a) => e.InvokeCancled(t, a);
    private static readonly Action<ITransitionEffectCore, object, TransitionEventArgs> FinallyCallback = static (e, t, a) => e.InvokeFinally(t, a);

    private async Task RunPassAsync(
        object target,
        ITransitionEffectCore effect,
        TransitionRun run,
        double durationMs,
        CancellationTokenSource cts,
        Action<double> apply,
        TransitionDiagnostics diagnostics,
        bool forward)
    {
        var timeline = run.Timeline;

        // The pass starts at the timeline's present. This is an anchor rather than a reset, which is what lets
        // several animations share one timeline: starting a pass here cannot move any other animation, and a seek
        // is simply a different anchor.
        run.PassAnchor = timeline.Ticks;

        long nextFrameDeadline = 0;
        while (true)
        {
            if (cts.IsCancellationRequested || Args.Handled) throw new OperationCanceledException();

            if (!timeline.IsAdvancing)
            {
                // Draw the frozen position first, then park. Drawing first is what makes a seek while paused visible
                // without resuming: the wait is replaced by a nudge, so the loop wakes, draws the new position and
                // parks again. A plain pause therefore costs one frame and then no timer wake-ups at all.
                // IsAdvancing rather than IsPaused: a rate of zero freezes the timeline without pausing it, and this
                // loop has to park for that too.
                EmitFrame(target, effect, durationMs, forward, ToMilliseconds(timeline, timeline.Ticks - run.PassAnchor), apply, diagnostics);
                nextFrameDeadline = 0;

                // 不是 ConfigureAwait(false)：这里等的是一个 Task，所以把它投回捕获的上下文是有意义的。
                await timeline.WaitWhileStalledAsync(cts.Token);
                continue;
            }

            var frameStart = Stopwatch.GetTimestamp();

            // A pass ends in exactly one place: at its far end. The timeline only ever moves forwards, so there is no
            // second bound to check.
            var elapsedTicks = timeline.Ticks - run.PassAnchor;
            if (EmitFrame(target, effect, durationMs, forward, ToMilliseconds(timeline, elapsedTicks), apply, diagnostics)) return;

            // Read per frame rather than once up front, so a rate cap can be tightened on a running animation.
            // FPS is a *maximum* sample rate, not a frame grid: an animation slows down when it is lowered and
            // never runs faster than it, whatever the system timer resolution happens to be.
            var sampleIntervalMs = 1000.0 / Math.Max(1, effect.FPS);
            var intervalTicks = TimeConversion.SpanToTicks(
                TimeSpan.FromMilliseconds(sampleIntervalMs),
                TimeConversion.DefaultTicksPerSecond);
            if (intervalTicks < 1) intervalTicks = 1;

            // 绝对截止网格：在上一拍截止点上加一个周期；从上一拍截止点而不是本帧结束起算，
            // 固定唤醒延迟不会累积成帧率偏低。
            nextFrameDeadline = nextFrameDeadline == 0 ? frameStart + intervalTicks : nextFrameDeadline + intervalTicks;
            var now = Stopwatch.GetTimestamp();
            var waitTicks = nextFrameDeadline - now;
            if (waitTicks > 0)
            {
                await new FrameWait(
                    this,
                    TimeConversion.TicksToTimeSpan(waitTicks, TimeConversion.DefaultTicksPerSecond),
                    cts.Token); // yield; the timeline is the timing authority
            }
            else
            {
                // 落后于截止点：重锚到当前，避免卡顿后连续补帧；仍经 FrameWait 让宿主 pacer 与取消正常参与。
                nextFrameDeadline = now;
                await new FrameWait(this, TimeSpan.FromMilliseconds(1), cts.Token);
            }
        }
    }

    /// <summary>
    /// Converts a tick distance into the milliseconds the pass position is expressed in, using the source's own
    /// unit rather than a framework clock's.
    /// </summary>
    private static double ToMilliseconds(ITimeSource source, long ticks)
        => TimeConversion.TicksToMilliseconds(ticks, source.TicksPerSecond);

    /// <summary>
    /// Draws one frame at <paramref name="elapsedMs"/> into the pass. Returns true when the pass has reached its
    /// far end.
    /// </summary>
    private bool EmitFrame(
        object target,
        ITransitionEffectCore effect,
        double durationMs,
        bool forward,
        double elapsedMs,
        Action<double> apply,
        TransitionDiagnostics diagnostics)
    {
        if (elapsedMs < 0d) elapsedMs = 0d;

        // 时间与位置一起交给回调。换趟（以及反程重锚）时 elapsedMs 会从头数，diff 因此是负的 —— 那是「这一帧
        // 自己走了多少」，不是倒退。TotalTime 不随趟重置：趟位由 Loop 说，它只需要回答「这一段开工多久了」。
        var deltaMs = elapsedMs - _lastElapsedMs;
        if (deltaMs < 0d) deltaMs = elapsedMs;
        _lastElapsedMs = elapsedMs;
        _totalMs += deltaMs;

        StampPosition();
        Args.DeltaTime = TimeSpan.FromMilliseconds(deltaMs);
        Args.TotalTime = TimeSpan.FromMilliseconds(_totalMs);

        var rawT = durationMs <= 0d ? 1d : elapsedMs / durationMs;

        double easedT;
        if (rawT >= 1d)
        {
            // 每程末帧精确 = end（正向）/ start（反向）—— 不依赖 Ease(1) 是否精确为 1
            easedT = forward ? 1d : 0d;
        }
        else
        {
            var easeIn = forward ? rawT : 1d - rawT;
            // Deliberately unclamped: Back and Elastic are defined by leaving [0,1], and clamping here flattened
            // them. The eased value is handed to the samplers as-is; each sampler decides whether it can
            // extrapolate (numeric ones can) or has to pin to its endpoint.
            easedT = effect.Ease.Ease(easeIn);
        }

        // 一个抛异常的帧整帧作废：后面的回调不再跑，这一趟也就此结束 —— 半坏的动画不该继续以帧率出错。
        // 回调是缓存好的静态委托，不是就地写的 lambda：后者每帧都会捕获本方法的局部变量，一个闭包就是一次分配。
        if (Report(effect, target, Args, diagnostics, ErrorStage.Update, UpdateCallback)
            || ReportMarshaling(apply, easedT, diagnostics)
            || Report(effect, target, Args, diagnostics, ErrorStage.LateUpdate, LateUpdateCallback))
        {
            throw new OperationCanceledException();
        }

        return rawT >= 1d;
    }

    /// <inheritdoc />
    public virtual void Exit()
    {
        Dispose();
    }

    /// <inheritdoc />
    public virtual void Dispose()
    {
        // 先取消：唤醒循环是它停下来的方式。pacer 后释放——即使顺序反过来也不会卡住（已释放的 pacer 会立刻唤醒
        // 续体），但先取消能让循环走的是正常的取消路径，而不是异常路径。
        var oldCts = Interlocked.Exchange(ref cts, null);
        if (oldCts != null && !oldCts.IsCancellationRequested)
        {
            oldCts.Cancel();
        }

        ReleaseLoopResources();

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Releases the resources the loop itself owns — the frame pacer and the reused wait — without touching the token
    /// source.
    /// </summary>
    /// <remarks>
    /// Called by the sampling loop when it ends, and by <see cref="Dispose"/>. Cancelling the token source is the part
    /// that is deliberately left out: the scheduler resolves a run's token source from its caller
    /// (<c>externCts</c>), and one caller can hand the same source to several runs — <c>Transition</c> loops over its
    /// segments passing a single source to every <c>Execute</c> — so cancelling it on the way out would end the
    /// animation after its first segment.
    /// <para>
    /// What the interpreter does own is the pacer, and a host's pacer can own a disposable timer whose
    /// unsubscribe-and-release lives only in its own <c>Dispose</c> — WinForms' does — so releasing it here is the
    /// difference between dropping that timer and leaking one per animation.
    /// </para>
    /// </remarks>
    internal void ReleaseLoopResources()
    {
        _pacer?.Dispose();
        _pacer = null;
        _pacerResolved = false;
        _wait?.Dispose();
        _wait = null;
    }
}
