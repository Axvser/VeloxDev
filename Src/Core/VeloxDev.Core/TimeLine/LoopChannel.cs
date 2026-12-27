using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Timing;
namespace VeloxDev.TimeLine;

#if NET5_0_OR_GREATER
internal sealed class LoopChannel : IThreadPoolWorkItem
#else
internal sealed class LoopChannel
#endif
{
    public readonly string Name;

    // 强注册按引用相等键存放；弱注册用 CWT 查找（表键不 root 行为）并用集合枚举与清扫。
    // 集合只强持有 wrapper，wrapper 内只有 WeakReference，因此不会 root 行为。
    private readonly Dictionary<ITickable, BehaviorWrapper> _strongBehaviors = new(TickableReferenceComparer.Instance);
    private ConditionalWeakTable<ITickable, BehaviorWrapper> _weakBehaviors = new();
    private readonly HashSet<BehaviorWrapper> _weakWrappers = new();
    // 注册与注销共用一条 FIFO 队列，结算顺序与调用顺序一致。
    private readonly ConcurrentQueue<TickBehaviorOperation> _behaviorQueue = new();
    private readonly ConcurrentQueue<ConfigChangeRequest> _configQueue = new();
    private readonly ConcurrentQueue<Action> _mainThreadQueue = new();

    private volatile bool _isRunning;
    // 拆卸后置 true：通道已从注册表移除，不能再次启动。
    private volatile bool _isRemoved;

    /// <summary>
    /// The channel's transport. Pause, resume and rate all live here rather than in channel fields, and
    /// exposing it is what lets an animation share this channel's clock: one <c>Pause()</c> then stops the
    /// frame callbacks and the animations together, and the rate multiplies both.
    /// </summary>
    private readonly ITimeSourceControl _bus = TimerCore.CreateTimeSource<ITimeSourceControl>();

    /// <summary>Best-effort interval sampling: what each frame is told has elapsed.</summary>
    private readonly IUncompensatedTimeSampler _updateSampler;

    /// <summary>Fixed-step sampling for FixedUpdate, whose push count has to come out exact.</summary>
    private readonly ICompensatingTimeSampler _fixedSampler;

    // 从其它线程交进来的固定步配置，由泵线程在轮到 Advance 之前落到采样器上；0 表示没有待处理值。
    private int _pendingFixedIntervalMs;
    private int _pendingFixedMaxSteps;
    // 跨线程累加的跳过请求，由泵线程在 Advance 之后与每步之后取走并落到采样器上。
    private long _pendingSkipFixedSteps;
    // 通道级固定步投递模式；首次 SetFixedUpdateMode 绑定，之后不同值的请求报错并保留原值。
    private int _fixedMode = (int)TickFixedMode.Step;
    private int _fixedModeBound;

    private int _targetFPS = TickManager.DEFAULT_TARGET_FPS;
    private long _totalTimeTicks;
    private volatile int _currentFPS;
    private int _fpsCounter;
    private long _fpsLastUpdateTimestamp;
    private long _totalFrames;
    private int _instanceCounter;

    private CancellationTokenSource? _cts;
    private Thread? _pumpThread;
    private volatile bool _isUpdateThreadActive;
    private volatile bool _isFixedUpdateThreadActive;
    private long _updateThreadLastActivityTimestamp;
    private long _fixedUpdateThreadLastActivityTimestamp;
    // 异步模式用 Task 替代 Thread 驱动同一个泵
    private Task? _pumpTask;

    // Per-channel override of UseAsyncLoop; falls back to TickManager.UseAsyncLoop when null
    private bool? _useAsyncLoopOverride;

    private readonly ObjectPool<FrameEventArgs> _frameEventArgsPool = new(TickManager.DEFAULT_OBJECT_POOL_SIZE);
    private readonly ObjectPool<FixedBatchEventArgs> _fixedBatchEventArgsPool = new(TickManager.DEFAULT_OBJECT_POOL_SIZE);
    private readonly ObjectPool<ConfigChangeRequest> _configRequestPool = new(TickManager.DEFAULT_OBJECT_POOL_SIZE);
    private readonly ObjectPool<BehaviorWrapper> _wrapperPool = new(TickManager.DEFAULT_OBJECT_POOL_SIZE);
    private double _cachedTargetFrameDurationTicks = (double)Stopwatch.Frequency / TickManager.DEFAULT_TARGET_FPS;
    private volatile BehaviorWrapper[] _cachedWrappers = [];
    // 与 _cachedWrappers 同序对齐：强行为缓存解析后的直接引用，弱行为位置为 null（不能强持有弱目标）。
    private volatile ITickable?[] _cachedStrongTargets = [];
    // 仅在增删结算、拆卸或派发发现弱目标已回收时置位；没有周期性重建。
    private volatile bool _wrappersNeedSort;
    // 有新注册等待首次帧前补跑 Start；稳态为 false，帧路径不扫描。
    private bool _hasPendingStarts;

    private readonly long[] _frameIntervals = new long[TickChannelStatistics.IntervalWindowSize];
    private readonly object _statisticsGate = new();
    private int _frameIntervalNext;
    private int _frameIntervalCount;
    private long _longFrameCount;
    private long _lastProducedFrameTimestamp;
    private long _fixedPendingSteps;
    private long _fixedSkippedSteps;
    // -1 表示没有待落值；0 表示关闭预算；正值是 Stopwatch tick。
    private long _pendingFrameBudgetTicks = -1;
    private long _frameBudgetTicks;

    // Start/StopAsync 的状态翻转与 `_cts` 换代数必须互斥：只靠 `_isRunning` 是 check-then-act。
    private readonly object _lifecycleGate = new();
    // 缓存重建只允许一个线程做；固定泵只读发布的数组。
    private readonly object _wrappersGate = new();
    // 每一代循环/驱动带自己的代号；旧一代的 finally 不能把新一代的活跃标志清掉。
    private int _generation;

    // 帧驱动：_hostDriver 是配置值（null = 内置定时泵）；_activeHostDriver 只在运行中已挂接时非空。
    private volatile ITickFrameDriver? _hostDriver;
    private ITickFrameDriver? _activeHostDriver;
    // 当前内置泵是否已切到「投递到宿主上下文」模式。
    private bool _builtInOwnerMode;
    // 换驱动/首次挂接后置位：下一次迭代按迟到规则重锚更新截止点，避免补帧爆发。
    private volatile bool _reanchorDeadline;
    // 更新截止点；只在迭代所有权内读写，跨驱动切换保留，暂停/重锚规则与原先一致。
    private long _nextFrameDeadline;

    // 迭代串行门：同一时刻只允许一个泵迭代（内置泵、宿主回调或投递的 owner 迭代互斥）。
    private readonly object _iterationGate = new();
    // 0 空闲 / 1 已投递待执行 / 2 执行中。
    private int _iterationState;
    private long _iterationSession;
    private PostedIterationState? _pendingIteration;
    // 投递到宿主上下文的统一缓存回调：状态对象自己带代数、令牌与完成信号，调用方无需每帧建闭包。
    private readonly SendOrPostCallback _postedIterationCallback;

    // Owner 线程绑定：第一条带非空上下文的 Owner 注册决定渠道的宿主上下文与线程。
    private volatile SynchronizationContext? _ownerContext;
    private int _ownerThreadId;

    // 混合模式分派：绑定宿主上下文后，Background/冲突回退行为交给线程池执行，保持派发顺序不变。
    private readonly object _backgroundCallGate = new();
    private readonly object _backgroundDispatchGate = new();
    private bool _backgroundCompleted;
    private ITickable? _backgroundBehavior;
    private FrameEventArgs? _backgroundArgs;
    private string? _backgroundStage;
#if !NET5_0_OR_GREATER
    private readonly WaitCallback _backgroundDispatchCallback;
#endif
    // 缓存数组里是否有不属于绑定宿主上下文的行为（仅在该置位时走混合分派路径）。
    private volatile bool _cachedHasBackgroundBehaviors;

    // 同步编组到 owner 上下文：串行复用槽位与缓存回调，稳态不分配事件或闭包。
    private readonly object _ownerSyncCallGate = new();
    private readonly SendOrPostCallback _ownerSyncCallback;
    private OwnerSyncDispatchSlot? _ownerSyncSlot;

    public LoopChannel(string name)
    {
        Name = name;
        _updateSampler = TimerCore.CreateTimeSampler<IUncompensatedTimeSampler>(_bus);
        _fixedSampler = TimerCore.CreateTimeSampler<ICompensatingTimeSampler>(_bus);
        // 步长显式取自渠道自己的默认值，而不是依赖注册表恰好配了一样的数字。
        _fixedSampler.Step = TimeSpan.FromMilliseconds(TickManager.DEFAULT_FIXED_UPDATE_INTERVAL_MS);
#if !NET5_0_OR_GREATER
        _backgroundDispatchCallback = RunBackgroundDispatch;
#endif
        _postedIterationCallback = RunPostedIterationCallback;
        _ownerSyncCallback = RunOwnerSyncDispatch;
        _ownerSyncSlot = new OwnerSyncDispatchSlot();
    }

    public event EventHandler? Started;
    public event EventHandler? Paused;
    public event EventHandler? Resumed;
    public event EventHandler? Stopped;

    #region Public properties

    public bool IsRunning => _isRunning;
    public bool IsPaused => _bus.IsPaused;
    public int CurrentFPS => _currentFPS;
    public int TargetFPS => Volatile.Read(ref _targetFPS);
    public TimeSpan TotalTime => TimeSpan.FromTicks(Interlocked.Read(ref _totalTimeTicks));
    public long TotalTimeMs => (long)TotalTime.TotalMilliseconds;
    public long TotalFrames => Interlocked.Read(ref _totalFrames);
    public int ActiveBehaviorCount
    {
        get
        {
            var count = 0;
            lock (_wrappersGate)
            {
                foreach (var wrapper in _strongBehaviors.Values)
                {
                    if (wrapper.IsActive && wrapper.Resolve() is not null) count++;
                }

                foreach (var wrapper in _weakWrappers)
                {
                    if (wrapper.IsActive && wrapper.Resolve() is not null) count++;
                }
            }

            return count;
        }
    }
    public float TimeScale => (float)_bus.Rate;
    public string SystemStatus => !_isRunning ? "Stopped" : _bus.IsPaused ? "Paused" : "Running";

    /// <summary>This channel's transport, so a consumer can anchor to the same clock the frames advance on.</summary>
    public ITimeSourceControl Bus => _bus;

    // 已被 RemoveChannel 拆卸：注册表不再持有它，任何入口都不应再启动它。
    public bool IsRemoved => _isRemoved;

    // 停摆中的循环仍然活着：它 park 在总线上等唤醒而不是空转，于是「最近有没有活动」这个判据在暂停时
    // 必然为假。不改的话，暂停超过 TickManager.THREAD_INACTIVITY_TIMEOUT_MS 就会把一条好线程报成已死，
    // RestartAsync 也会因此等不到关闭确认而走 ForceCleanup。
    public bool IsUpdateThreadAlive => _isRunning && _isUpdateThreadActive &&
        (!_bus.IsAdvancing || IsRecentActivity(Interlocked.Read(ref _updateThreadLastActivityTimestamp)));

    public bool IsFixedUpdateThreadAlive => _isRunning && _isFixedUpdateThreadActive &&
        (!_bus.IsAdvancing || IsRecentActivity(Interlocked.Read(ref _fixedUpdateThreadLastActivityTimestamp)));

    #endregion

    #region Configuration

    public ITickFrameDriver? FrameDriver => _hostDriver;

    // 运行时热插拔驱动：与 Start/Stop 同门；旧驱动先失效再摘除，新驱动随即挂上，渠道状态不清。
    public void SetFrameDriver(ITickFrameDriver? driver)
    {
        lock (_lifecycleGate)
        {
            if (_isRemoved) return;
            if (ReferenceEquals(_hostDriver, driver)) return;
            _hostDriver = driver;
            if (!_isRunning) return;

            var oldGeneration = Volatile.Read(ref _generation);
            var oldCts = _cts;
            var oldHost = _activeHostDriver;
            var oldWasHost = oldHost is not null;

            var newGeneration = oldGeneration + 1;
            Volatile.Write(ref _generation, newGeneration);
            InvalidatePendingIteration(oldGeneration);

            try { oldCts?.Cancel(); }
            catch (ObjectDisposedException) { }

            _activeHostDriver = null;
            if (oldHost is not null)
            {
                try { oldHost.Detach(); }
                catch (Exception ex) { TickManager.ReportBehaviorError(Name, "FrameDriver", ex); }
            }

            _pumpThread = null;
            _pumpTask = null;
            _cts = null;
            _builtInOwnerMode = false;
            _reanchorDeadline = true;

            var cts = new CancellationTokenSource();
            _cts = cts;

            if (driver is not null)
            {
                StartHostDriverLocked(driver, newGeneration, cts);
            }
            else if (_ownerContext is not null)
            {
                StartOwnerPumpLocked(cts, newGeneration);
            }
            else if (EffectiveUseAsyncLoop)
            {
                _pumpTask = PumpAsync(cts, newGeneration);
            }
            else
            {
                StartSyncPumpLocked(cts, newGeneration);
            }

            // 宿主驱动的会话令牌没有泵的 finally 负责释放；旧内置泵的令牌仍由它自己释放。
            if (oldWasHost && !ReferenceEquals(oldCts, cts))
                DisposeCtsQuietly(oldCts);
        }
    }

    public void SetTargetFPS(int fps)
    {
        if (fps < TickManager.MIN_FPS || fps > TickManager.MAX_FPS) return;
        var req = _configRequestPool.Get();
        req.Reset();
        req.TargetFPS = fps;
        _configQueue.Enqueue(req);
    }

    // 固定步长只交给泵线程落：采样器归泵线程所有，从调用方直接写 Step 会与 Advance 争它要重置的累加器。
    public void SetFixedUpdateInterval(int intervalMs)
    {
        if (intervalMs < TickManager.MIN_UPDATE_INTERVAL_MS || intervalMs > TickManager.MAX_UPDATE_INTERVAL_MS) return;
        Volatile.Write(ref _pendingFixedIntervalMs, intervalMs);
    }

    // 单次 Advance 的步数上限，同样交给泵线程在下次采样前落下；越界静默忽略。
    public void SetFixedUpdateMaxSteps(int maxStepsPerCall)
    {
        if (maxStepsPerCall < 1) return;
        Volatile.Write(ref _pendingFixedMaxSteps, maxStepsPerCall);
    }

    // 首次调用绑定通道模式；之后不同值上报 FixedMode 错误并保留原模式，同值重复调用为空操作。
    public void SetFixedUpdateMode(TickFixedMode mode)
    {
        var normalized = mode == TickFixedMode.Batch ? TickFixedMode.Batch : TickFixedMode.Step;
        var conflict = false;
        lock (_lifecycleGate)
        {
            if (_isRemoved) return;
            if (_fixedModeBound == 0)
            {
                _fixedMode = (int)normalized;
                _fixedModeBound = 1;
                Volatile.Write(ref _fixedMode, (int)normalized);
            }
            else if (Volatile.Read(ref _fixedMode) != (int)normalized)
            {
                conflict = true;
            }
        }

        if (conflict)
        {
            var current = (TickFixedMode)Volatile.Read(ref _fixedMode);
            TickManager.ReportBehaviorError(
                Name,
                "FixedMode",
                new InvalidOperationException(
                    $"Channel '{Name}' is already bound to fixed mode {current} and cannot switch to {normalized}."));
        }
    }

    // 跳过请求只累加，由泵线程在自己的线程上消费，避免与采样器读写竞争。
    public void SkipFixedSteps(long steps)
    {
        if (steps <= 0) return;
        while (true)
        {
            var current = Interlocked.Read(ref _pendingSkipFixedSteps);
            var next = current > long.MaxValue - steps ? long.MaxValue : current + steps;
            if (Interlocked.CompareExchange(ref _pendingSkipFixedSteps, next, current) == current) return;
        }
    }

    // 帧预算交给泵线程在下一帧前落下；≤0 关闭，正值换算成 Stopwatch tick 并至少保留 1 tick。
    public void SetFrameBudget(TimeSpan budget)
    {
        long ticks;
        if (budget <= TimeSpan.Zero)
        {
            ticks = 0;
        }
        else
        {
            var exact = budget.TotalSeconds * Stopwatch.Frequency;
            ticks = exact >= long.MaxValue ? long.MaxValue : Math.Max(1L, (long)exact);
        }

        Interlocked.Exchange(ref _pendingFrameBudgetTicks, ticks);
    }

    public TickChannelStatistics GetStatistics()
    {
        int count;
        long[] intervals;
        long longFrameCount;
        lock (_statisticsGate)
        {
            count = _frameIntervalCount;
            intervals = new long[count];
            Array.Copy(_frameIntervals, 0, intervals, 0, count);
            longFrameCount = _longFrameCount;
        }

        double average = 0d;
        double p50 = 0d;
        double p95 = 0d;
        double p99 = 0d;
        double max = 0d;
        if (count > 0)
        {
            Array.Sort(intervals);
            double sum = 0d;
            for (var i = 0; i < count; i++) sum += intervals[i];
            average = TicksToMilliseconds(sum / count);
            p50 = TicksToMilliseconds(PercentileTicks(intervals, 50d));
            p95 = TicksToMilliseconds(PercentileTicks(intervals, 95d));
            p99 = TicksToMilliseconds(PercentileTicks(intervals, 99d));
            max = TicksToMilliseconds(intervals[count - 1]);
        }

        return new TickChannelStatistics(
            _currentFPS,
            Volatile.Read(ref _targetFPS),
            Interlocked.Read(ref _totalFrames),
            average,
            p50,
            p95,
            p99,
            max,
            Interlocked.Read(ref _fixedPendingSteps),
            Interlocked.Read(ref _fixedSkippedSteps),
            longFrameCount,
            TicksToMilliseconds(Interlocked.Read(ref _frameBudgetTicks)));
    }

    private static long PercentileTicks(long[] sortedIntervals, double percentile)
    {
        var rank = (int)Math.Ceiling(percentile / 100d * sortedIntervals.Length) - 1;
        if (rank < 0) rank = 0;
        if (rank >= sortedIntervals.Length) rank = sortedIntervals.Length - 1;
        return sortedIntervals[rank];
    }

    private static double TicksToMilliseconds(double ticks)
        => ticks <= 0d ? 0d : ticks * 1000d / Stopwatch.Frequency;

    /// <summary>
    /// Sets the channel's rate, which is the bus's rate verbatim.
    /// </summary>
    /// <remarks>
    /// Applied straight to the bus instead of through the config queue: the bus serialises its own writers,
    /// and the queue existed only because the rate used to be a channel field the loop had to own. It also
    /// follows the bus's rule rather than a channel-local one — no clamping, and a negative rate is rejected
    /// rather than silently ignored. A rate of zero freezes the clock, which parks both loops rather than
    /// leaving them running against a clock that never moves.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeScale"/> is negative.</exception>
    public void SetTimeScale(float timeScale) => _bus.SetRate(timeScale);

    public void ExecuteOnMainThread(Action action) => _mainThreadQueue.Enqueue(action);

    /// <summary>
    /// Sets whether the current channel uses async/await instead of native Threads to drive the frame loop.
    /// When null, falls back to the global <see cref="TickManager.UseAsyncLoop"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the channel is already running.</exception>
    public void SetUseAsyncLoop(bool useAsyncLoop)
    {
        lock (_lifecycleGate)
        {
            if (_isRunning)
                throw new InvalidOperationException(
                    $"Cannot change UseAsyncLoop while channel '{Name}' is running. Stop the channel first.");
            _useAsyncLoopOverride = useAsyncLoop;
        }
    }

    /// <summary>
    /// Clears the current channel's independent override, falling back to the global
    /// <see cref="TickManager.UseAsyncLoop"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the channel is already running.</exception>
    public void ClearUseAsyncLoopOverride()
    {
        lock (_lifecycleGate)
        {
            if (_isRunning)
                throw new InvalidOperationException(
                    $"Cannot clear UseAsyncLoop override while channel '{Name}' is running. Stop the channel first.");
            _useAsyncLoopOverride = null;
        }
    }

    private bool EffectiveUseAsyncLoop => _useAsyncLoopOverride ?? TickManager.UseAsyncLoop;

    #endregion

    #region Lifecycle

    // 返回 false 仅当通道已被拆卸；静态入口据此换到同名新通道。
    public bool Start()
    {
        lock (_lifecycleGate)
        {
            if (_isRemoved) return false;
            // 判断与置位必须在同一临界区：并发的两个 Start 各自通过检查会起两套循环。
            if (_isRunning) return true;

            _isRunning = true;
            _isUpdateThreadActive = false;
            _isFixedUpdateThreadActive = false;
            Interlocked.Exchange(ref _updateThreadLastActivityTimestamp, 0);
            Interlocked.Exchange(ref _fixedUpdateThreadLastActivityTimestamp, 0);

            var generation = ++_generation;
            var cts = new CancellationTokenSource();
            _cts = cts;
            _pumpThread = null;
            _pumpTask = null;
            _builtInOwnerMode = false;
            _activeHostDriver = null;

            // 采样器重新锚定到「现在」：这就是原来那句 _lastFrameTimestamp = GetTimestamp()，只是累计量
            // 现在归采样器所有。不清的话，重启后的第一帧会带上整个停机时间。
            _updateSampler.Reset();
            _fixedSampler.Reset();
            ResetStatistics();

            // 启动要清掉上一个生命周期留下的暂停，与旧实现的 _isPaused = false 对齐。不清的话，
            // 一个「暂停中被停掉」的渠道重启后会立刻 park，再也跑不起来。
            _bus.Resume();

            Interlocked.Exchange(ref _fpsLastUpdateTimestamp, GetTimestamp());
            _nextFrameDeadline = 0;
            _reanchorDeadline = false;

            RebuildCachedWrappers();

            var driver = _hostDriver;
            if (driver is not null)
            {
                StartHostDriverLocked(driver, generation, cts);
            }
            else if (_ownerContext is not null)
            {
                StartOwnerPumpLocked(cts, generation);
            }
            else if (EffectiveUseAsyncLoop)
            {
                _pumpTask = PumpAsync(cts, generation);
            }
            else
            {
                StartSyncPumpLocked(cts, generation);
            }
        }

        Started?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void StartSyncPumpLocked(CancellationTokenSource cts, int generation)
    {
        // Update 与 FixedUpdate 由同一条泵线程串行驱动，两者不再各占一条线程。
        _pumpThread = new Thread(() => Pump(cts, generation))
        {
            Name = $"VeloxDev.Tick[{Name}]",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        _pumpThread.Start();
    }

    private void StartOwnerPumpLocked(CancellationTokenSource cts, int generation)
    {
        _builtInOwnerMode = true;
        SetActiveFlags(true);
        var started = GetTimestamp();
        Interlocked.Exchange(ref _updateThreadLastActivityTimestamp, started);
        Interlocked.Exchange(ref _fixedUpdateThreadLastActivityTimestamp, started);
        _pumpTask = OwnerPumpAsync(cts, generation, _ownerContext!);
    }

    private void StartHostDriverLocked(ITickFrameDriver driver, long generation, CancellationTokenSource cts)
    {
        _activeHostDriver = driver;
        SetActiveFlags(true);
        var started = GetTimestamp();
        Interlocked.Exchange(ref _updateThreadLastActivityTimestamp, started);
        Interlocked.Exchange(ref _fixedUpdateThreadLastActivityTimestamp, started);

        var callback = CreateHostFrameCallback(new PostedIterationState(generation, cts.Token, awaitsCompletion: false));
        try
        {
            driver.Attach(callback);
        }
        catch (Exception ex)
        {
            _activeHostDriver = null;
            SetActiveFlags(false);
            TickManager.ReportBehaviorError(Name, "FrameDriver", ex);
        }
    }

    private void SetActiveFlags(bool active)
    {
        _isUpdateThreadActive = active;
        _isFixedUpdateThreadActive = active;
    }

    private Action CreateHostFrameCallback(PostedIterationState state)
        => () => OnHostFrame(state);

    public Task StopAsync() => TryStopAsync();

    public async Task<bool> TryStopAsync()
    {
        CancellationTokenSource? cts;
        Thread? pumpThread;
        Task? pumpTask;
        var hostSession = false;

        lock (_lifecycleGate)
        {
            if (!_isRunning) return true;

            _isRunning = false;
            _isUpdateThreadActive = false;
            _isFixedUpdateThreadActive = false;

            // 捕获这一代的句柄：字段可能已被并发的 Start 换成下一代，Join 不能去等新的那套。
            cts = _cts;
            pumpThread = _pumpThread;
            pumpTask = _pumpTask;

            var oldGeneration = Volatile.Read(ref _generation);
            Volatile.Write(ref _generation, oldGeneration + 1);
            InvalidatePendingIteration(oldGeneration);

            var activeHost = _activeHostDriver;
            hostSession = activeHost is not null;
            _activeHostDriver = null;
            _builtInOwnerMode = false;
            if (activeHost is not null)
            {
                try { activeHost.Detach(); }
                catch (Exception ex) { TickManager.ReportBehaviorError(Name, "FrameDriver", ex); }
            }
        }

        // 与旧实现的 _isPaused = false 对齐：停下的渠道不留一个暂停状态给下一个生命周期。
        // 注意这不会解除 rate 为 0 造成的冻结——那不是一个暂停，只有把 rate 调回非零才行。
        _bus.Resume();

        try { cts?.Cancel(); }
        catch (ObjectDisposedException) { }
        if (hostSession)
            DisposeCtsQuietly(cts);

        var pumpExited = false;
        try
        {
            if (pumpTask is not null)
            {
                pumpExited = ReferenceEquals(
                    await Task.WhenAny(pumpTask, Task.Delay(TickManager.RESTART_SHUTDOWN_TIMEOUT_MS)).ConfigureAwait(false),
                    pumpTask);
            }
            else if (pumpThread is not null)
            {
                pumpExited = await Task.Run(() => pumpThread.Join(TickManager.RESTART_SHUTDOWN_TIMEOUT_MS)).ConfigureAwait(false);
            }
            else
            {
                pumpExited = true;
            }
        }
        catch (Exception)
        {
            pumpExited = false;
        }
        finally
        {
            // 只清理自己捕获的那一代：并发的 Start 可能已经把字段换成下一代，抹掉它会毁掉新循环。
            lock (_lifecycleGate)
            {
                if (cts is not null && ReferenceEquals(_cts, cts))
                {
                    _pumpThread = null;
                    _pumpTask = null;
                    ResetStatistics();
                    ClearQueues();
                    // 令牌源归这一代的泵所有，由泵在 finally 里释放；超时退出时仍由它稍后释放。
                    _cts = null;
                }
            }
        }

        Stopped?.Invoke(this, EventArgs.Empty);
        return pumpExited;
    }

    /// <summary>
    /// Freezes the channel: no frame callbacks, no fixed pushes, and no time accrued, for as long as it lasts.
    /// </summary>
    /// <remarks>
    /// The bus is the one source of truth for the paused state, so this is what an animation anchored to the
    /// same transport observes too. Nothing polls: the pump parks on the bus's signal, so a paused channel
    /// costs no wake-ups at all — where it used to wake every 10 ms to re-read a flag.
    /// </remarks>
    public void Pause()
    {
        if (!_isRunning || _bus.IsPaused) return;
        _bus.Pause();
        Paused?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Lets a paused channel run again, at the rate it was last set to.</summary>
    /// <remarks>
    /// After a rate of zero this lifts the pause without making the clock advance, so the channel stays
    /// parked; only a non-zero rate starts it. That is the bus's rule, and it is deliberately not papered
    /// over here.
    /// </remarks>
    public void Resume()
    {
        if (!_isRunning || !_bus.IsPaused) return;
        _bus.Resume();
        Resumed?.Invoke(this, EventArgs.Empty);
    }

    public async Task RestartAsync()
    {
        await StopAsync().ConfigureAwait(false);

        var shutdownConfirmed = await WaitForConditionAsync(
            timeout: TimeSpan.FromMilliseconds(TickManager.RESTART_SHUTDOWN_TIMEOUT_MS),
            checkInterval: TimeSpan.FromMilliseconds(TickManager.DEFAULT_RESTART_CHECK_INTERVAL_MS),
            condition: () => !_isRunning && !_isUpdateThreadActive && !_isFixedUpdateThreadActive
        ).ConfigureAwait(false);

        if (!shutdownConfirmed)
        {
            Debug.WriteLine($"[{Name}] Warning: Force restarting after timeout");
            ForceCleanup();
        }

        await WaitForConditionAsync(
            timeout: TimeSpan.FromMilliseconds(TickManager.RESTART_QUEUE_CLEAR_TIMEOUT_MS),
            checkInterval: TimeSpan.FromMilliseconds(TickManager.DEFAULT_RESTART_CHECK_INTERVAL_MS / 2),
            condition: () => _behaviorQueue.IsEmpty &&
                           _configQueue.IsEmpty && _mainThreadQueue.IsEmpty
        ).ConfigureAwait(false);

        Start();
    }

    // 入队统一走 _lifecycleGate：与拆卸互斥，拆卸之后不再收新操作；返回 false 表示通道已拆卸。
    public bool RegisterBehaviour(ITickable behavior)
        => EnqueueBehavior(TickBehaviorOperation.Add(behavior, TickThreadMode.Background, null, 0));

    // 弱注册：渠道只在 owner 还持有它时驱动它；死条目的表项随行为回收自动消失，不再永久 root。
    public bool RegisterBehaviourWeak(ITickable behavior)
        => EnqueueBehavior(TickBehaviorOperation.AddWeak(behavior, TickThreadMode.Background, null, 0));

    public bool RegisterBehaviour(ITickable behavior, TickThreadMode threadMode, SynchronizationContext? ownerContext)
    {
        var ownerThreadId = threadMode == TickThreadMode.Owner && ownerContext is not null
            ? Environment.CurrentManagedThreadId
            : 0;
        return EnqueueBehavior(TickBehaviorOperation.Add(behavior, threadMode, ownerContext, ownerThreadId));
    }

    public bool RegisterBehaviourWeak(ITickable behavior, TickThreadMode threadMode, SynchronizationContext? ownerContext)
    {
        var ownerThreadId = threadMode == TickThreadMode.Owner && ownerContext is not null
            ? Environment.CurrentManagedThreadId
            : 0;
        return EnqueueBehavior(TickBehaviorOperation.AddWeak(behavior, threadMode, ownerContext, ownerThreadId));
    }

    public bool UnregisterBehaviour(ITickable behavior) => EnqueueBehavior(TickBehaviorOperation.Remove(behavior));

    private bool EnqueueBehavior(TickBehaviorOperation operation)
    {
        if (operation.Behavior is null) return true;
        lock (_lifecycleGate)
        {
            if (_isRemoved) return false;
            if (operation.ThreadMode == TickThreadMode.Owner && operation.OwnerContext is not null)
                BindOwnerContextLocked(operation.OwnerContext, operation.OwnerThreadId);
            _behaviorQueue.Enqueue(operation);
            return true;
        }
    }

    // 渠道的宿主上下文由第一条带非空上下文的 Owner 注册决定；冲突在结算时上报并回退到后台路径。
    private void BindOwnerContextLocked(SynchronizationContext context, int ownerThreadId)
    {
        if (_ownerContext is not null) return;
        _ownerThreadId = ownerThreadId;
        _ownerContext = context;
        lock (_wrappersGate)
        {
            _wrappersNeedSort = true;
        }

        if (_isRunning && _activeHostDriver is null && !_builtInOwnerMode)
            SwitchBuiltInPumpToOwnerModeLocked();
    }

    private void SwitchBuiltInPumpToOwnerModeLocked()
    {
        var oldGeneration = Volatile.Read(ref _generation);
        var oldCts = _cts;
        var newGeneration = oldGeneration + 1;
        Volatile.Write(ref _generation, newGeneration);
        InvalidatePendingIteration(oldGeneration);
        try { oldCts?.Cancel(); }
        catch (ObjectDisposedException) { }

        _pumpThread = null;
        _pumpTask = null;
        _reanchorDeadline = true;
        var cts = new CancellationTokenSource();
        _cts = cts;
        StartOwnerPumpLocked(cts, newGeneration);
    }

    // 与 Start 的 _lifecycleGate 互斥：运行中或已拆卸则拒绝。
    public bool TryBeginRemoval()
    {
        lock (_lifecycleGate)
        {
            if (_isRunning || _isRemoved) return false;
            _isRemoved = true;
            return true;
        }
    }

    // 拆卸：丢弃未结算操作，已注册行为在调用线程上同步走 Exit，再清空全部状态。
    public void CompleteRemoval()
    {
        BehaviorWrapper[] snapshot;
        ITickFrameDriver? detachedHost = null;
        lock (_lifecycleGate)
        {
            ClearQueues();
            InvalidatePendingIteration(Volatile.Read(ref _generation));
            _hostDriver = null;
            detachedHost = _activeHostDriver;
            _activeHostDriver = null;
            _builtInOwnerMode = false;
            lock (_wrappersGate)
            {
                snapshot = BuildSortedWrappersLocked();
                _strongBehaviors.Clear();
                _weakBehaviors = new ConditionalWeakTable<ITickable, BehaviorWrapper>();
                _weakWrappers.Clear();
                _cachedWrappers = [];
                _cachedStrongTargets = [];
                _wrappersNeedSort = false;
                _cachedHasBackgroundBehaviors = false;
            }
        }

        if (detachedHost is not null)
        {
            try { detachedHost.Detach(); }
            catch (Exception ex) { TickManager.ReportBehaviorError(Name, "FrameDriver", ex); }
        }

        for (var i = 0; i < snapshot.Length; i++)
        {
            if (snapshot[i].Resolve() is { } behavior)
            {
                InvokeHook(behavior, snapshot[i], "Exit", IsOnOwnerThread());
            }
        }

        for (var i = 0; i < snapshot.Length; i++)
        {
            snapshot[i].Clear();
            _wrapperPool.Return(snapshot[i]);
        }

        lock (_lifecycleGate)
        {
            _ownerContext = null;
            _ownerThreadId = 0;
        }
    }

    public void TogglePause() { if (_bus.IsPaused) Resume(); else Pause(); }

    #endregion

    #region Main loop

    // 同步泵：一条后台线程串行驱动固定步与更新帧。令牌源由本泵独占，退出时在 finally 释放。
    private void Pump(CancellationTokenSource cts, int generation)
    {
        var token = cts.Token;
        // 旧一代晚起的线程不能把新一代的活跃标志写成 true。
        if (Volatile.Read(ref _generation) != generation)
        {
            cts.Dispose();
            return;
        }
        _isUpdateThreadActive = true;
        _isFixedUpdateThreadActive = true;
        var started = GetTimestamp();
        Interlocked.Exchange(ref _updateThreadLastActivityTimestamp, started);
        Interlocked.Exchange(ref _fixedUpdateThreadLastActivityTimestamp, started);
        using var precise = PreciseWaitableTimer.TryCreate();

        try
        {
            while (_isRunning && !token.IsCancellationRequested && Volatile.Read(ref _generation) == generation)
            {
                var stamp = GetTimestamp();
                Interlocked.Exchange(ref _updateThreadLastActivityTimestamp, stamp);
                Interlocked.Exchange(ref _fixedUpdateThreadLastActivityTimestamp, stamp);

                // 停摆时 park 在总线上，而不是每 10 ms 醒来轮询一次：专用线程不能 await，这里同步阻塞；
                // 总线会观察令牌，所以 StopAsync 的取消会立刻穿透这个等待。
                if (!_bus.IsAdvancing)
                {
                    Interlocked.Exchange(ref _nextFrameDeadline, 0);
                    _bus.WaitWhileStalledAsync(token).GetAwaiter().GetResult();
                    continue;
                }

                if (!TryBeginInlineIteration(generation))
                {
                    if (Volatile.Read(ref _generation) != generation || token.IsCancellationRequested) break;
                    Thread.Yield();
                    continue;
                }

                TimeSpan wait;
                try
                {
                    if (!_isRunning || token.IsCancellationRequested || Volatile.Read(ref _generation) != generation) break;
                    wait = PumpOnce(token, onOwnerContext: false);
                }
                finally
                {
                    EndIteration(generation);
                }

                if (wait > TimeSpan.Zero)
                    Sleep(wait, token, precise);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            // 只有自己仍是当前代时才清：新 Start 的 true 不能被旧线程的 finally 抹掉。
            if (Volatile.Read(ref _generation) == generation)
            {
                _isUpdateThreadActive = false;
                _isFixedUpdateThreadActive = false;
            }
            cts.Dispose();
        }
    }

    // 异步泵：语义与同步泵一致，只把线程与阻塞等待换成 Task 与 PreciseTimerWait。
    private async Task PumpAsync(CancellationTokenSource cts, int generation)
    {
        var token = cts.Token;
        if (Volatile.Read(ref _generation) != generation)
        {
            cts.Dispose();
            return;
        }
        _isUpdateThreadActive = true;
        _isFixedUpdateThreadActive = true;
        var started = GetTimestamp();
        Interlocked.Exchange(ref _updateThreadLastActivityTimestamp, started);
        Interlocked.Exchange(ref _fixedUpdateThreadLastActivityTimestamp, started);
        using var timerWait = new PreciseTimerWait();
        var yield = new ReusableYield();

        try
        {
            while (_isRunning && !token.IsCancellationRequested && Volatile.Read(ref _generation) == generation)
            {
                var stamp = GetTimestamp();
                Interlocked.Exchange(ref _updateThreadLastActivityTimestamp, stamp);
                Interlocked.Exchange(ref _fixedUpdateThreadLastActivityTimestamp, stamp);

                if (!_bus.IsAdvancing)
                {
                    Interlocked.Exchange(ref _nextFrameDeadline, 0);
                    await _bus.WaitWhileStalledAsync(token).ConfigureAwait(false);
                    continue;
                }

                if (!TryBeginInlineIteration(generation))
                {
                    if (Volatile.Read(ref _generation) != generation || token.IsCancellationRequested) break;
                    await yield;
                    continue;
                }

                TimeSpan wait;
                try
                {
                    if (!_isRunning || token.IsCancellationRequested || Volatile.Read(ref _generation) != generation) break;
                    wait = PumpOnce(token, onOwnerContext: false);
                }
                finally
                {
                    EndIteration(generation);
                }

                if (wait > TimeSpan.Zero)
                    await timerWait.Await(wait, token);
                else
                    await yield;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (Volatile.Read(ref _generation) == generation)
            {
                _isUpdateThreadActive = false;
                _isFixedUpdateThreadActive = false;
            }
            cts.Dispose();
        }
    }

    // Owner 模式内置泵：每个周期只投递一次迭代到捕获的上下文，等它完成后再装下一次定时等待。
    // 状态对象、完成信号与让出对象都按泵建立一次，异步方法的续体与回调委托也只在启动时分配。
    private async Task OwnerPumpAsync(CancellationTokenSource cts, int generation, SynchronizationContext context)
    {
        var token = cts.Token;
        if (Volatile.Read(ref _generation) != generation)
        {
            cts.Dispose();
            return;
        }
        _isUpdateThreadActive = true;
        _isFixedUpdateThreadActive = true;
        var started = GetTimestamp();
        Interlocked.Exchange(ref _updateThreadLastActivityTimestamp, started);
        Interlocked.Exchange(ref _fixedUpdateThreadLastActivityTimestamp, started);
        using var timerWait = new PreciseTimerWait();
        var yield = new ReusableYield();
        var iterationState = new PostedIterationState(generation, token, awaitsCompletion: true);

        try
        {
            var wait = TimeSpan.Zero;
            while (_isRunning && !token.IsCancellationRequested && Volatile.Read(ref _generation) == generation)
            {
                var stamp = GetTimestamp();
                Interlocked.Exchange(ref _updateThreadLastActivityTimestamp, stamp);
                Interlocked.Exchange(ref _fixedUpdateThreadLastActivityTimestamp, stamp);

                if (!_bus.IsAdvancing)
                {
                    Interlocked.Exchange(ref _nextFrameDeadline, 0);
                    wait = TimeSpan.Zero;
                    await _bus.WaitWhileStalledAsync(token).ConfigureAwait(false);
                    continue;
                }

                if (wait > TimeSpan.Zero)
                    await timerWait.Await(wait, token);
                else
                    await yield;

                if (!_isRunning || token.IsCancellationRequested || Volatile.Read(ref _generation) != generation)
                    break;
                if (!_bus.IsAdvancing) continue;

                wait = TimeSpan.Zero;
                if (!IsSessionRunnable(generation, token)) continue;

                // 内置 Owner 泵的每一次迭代都投递到捕获的上下文，等它完成后再装下一次定时等待。
                iterationState.ResetWait();
                if (!TryBeginPostedIteration(generation, iterationState)) continue;
                try
                {
                    context.Post(_postedIterationCallback, iterationState);
                }
                catch (Exception ex)
                {
                    CancelPendingIteration(generation);
                    TickManager.ReportBehaviorError(Name, "OwnerPost", ex);
                    continue;
                }

                wait = await iterationState;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (Volatile.Read(ref _generation) == generation)
            {
                _isUpdateThreadActive = false;
                _isFixedUpdateThreadActive = false;
            }
            cts.Dispose();
        }
    }

    // 宿主驱动的每帧回调；到了绑定宿主线程上就内联，否则投递一次（已有待执行迭代时丢弃重叠帧）。
    private void OnHostFrame(PostedIterationState state)
    {
        var generation = state.Generation;
        var token = state.Token;
        if (!IsSessionRunnable(generation, token) || !_bus.IsAdvancing) return;

        var owner = _ownerContext;
        if (owner is null || IsOnOwnerThread())
        {
            if (owner is not null)
                Volatile.Write(ref _ownerThreadId, Environment.CurrentManagedThreadId);
            if (!TryBeginInlineIteration(generation)) return;
            try
            {
                if (!IsSessionRunnable(generation, token) || !_bus.IsAdvancing) return;
                UpdateActivityTimestamps();
                PumpOnce(token, onOwnerContext: owner is not null);
            }
            finally
            {
                EndIteration(generation);
            }

            return;
        }

        if (!TryBeginPostedIteration(generation, state)) return;
        PostHostFrameToOwner(owner, state);
    }

    // 单独放进方法，避免闭包分配被提升到 OnHostFrame 入口：内联宿主路径必须逐帧零分配。
    // state 由当前驱动会话持有并在帧间复用，回调与状态对象都不需要每帧新建。
    private void PostHostFrameToOwner(SynchronizationContext owner, PostedIterationState state)
    {
        try
        {
            owner.Post(_postedIterationCallback, state);
        }
        catch (Exception ex)
        {
            CancelPendingIteration(state.Generation);
            TickManager.ReportBehaviorError(Name, "OwnerPost", ex);
        }
    }

    private void RunPostedIterationCallback(object? state)
    {
        if (state is PostedIterationState posted)
            RunPostedIteration(posted);
    }

    private void RunPostedIteration(PostedIterationState posted)
    {
        var generation = posted.Generation;
        var token = posted.Token;
        lock (_iterationGate)
        {
            if (_iterationState != 1 || _iterationSession != generation) return;
            _iterationState = 2;
        }

        // 投递回调真正执行在宿主上下文的线程上：记下它，供拆卸路径判断当前线程是否就在宿主线程。
        if (_ownerContext is not null)
            Volatile.Write(ref _ownerThreadId, Environment.CurrentManagedThreadId);

        var result = TimeSpan.Zero;
        var ran = false;
        try
        {
            if (IsSessionRunnable(generation, token) && _bus.IsAdvancing)
            {
                UpdateActivityTimestamps();
                result = PumpOnce(token, onOwnerContext: true);
                ran = true;
            }
        }
        catch (Exception ex)
        {
            TickManager.ReportBehaviorError(Name, "Pump", ex);
        }
        finally
        {
            EndIteration(generation);
            if (posted.AwaitsCompletion)
            {
                if (!ran && (token.IsCancellationRequested || !IsSessionRunnable(generation, token)))
                    posted.Cancel();
                else
                    posted.Complete(result);
            }
        }
    }

    private bool IsSessionRunnable(long generation, CancellationToken token)
        => _isRunning && !token.IsCancellationRequested && Volatile.Read(ref _generation) == generation;

    private void UpdateActivityTimestamps()
    {
        var stamp = GetTimestamp();
        Interlocked.Exchange(ref _updateThreadLastActivityTimestamp, stamp);
        Interlocked.Exchange(ref _fixedUpdateThreadLastActivityTimestamp, stamp);
    }

    private bool TryBeginInlineIteration(long generation)
    {
        lock (_iterationGate)
        {
            if (_iterationState != 0) return false;
            _iterationState = 2;
            _iterationSession = generation;
            return true;
        }
    }

    private bool TryBeginPostedIteration(long generation, PostedIterationState? state)
    {
        lock (_iterationGate)
        {
            if (_iterationState != 0) return false;
            _iterationState = 1;
            _iterationSession = generation;
            _pendingIteration = state;
            return true;
        }
    }

    private void EndIteration(long generation)
    {
        lock (_iterationGate)
        {
            if (_iterationSession == generation && _iterationState == 2)
            {
                _iterationState = 0;
                _iterationSession = 0;
                _pendingIteration = null;
            }
        }
    }

    // 会话失效时撤掉尚未执行的投递：状态 1 直接放行槽位并取消等待的迭代；状态 2 等执行方自己收尾。
    private void InvalidatePendingIteration(long generation)
    {
        PostedIterationState? canceled = null;
        lock (_iterationGate)
        {
            if (_iterationState == 1 && _iterationSession == generation)
            {
                _iterationState = 0;
                _iterationSession = 0;
                canceled = _pendingIteration;
                _pendingIteration = null;
            }
        }
        if (canceled is { AwaitsCompletion: true }) canceled.Cancel();
    }

    private void CancelPendingIteration(long generation)
    {
        PostedIterationState? canceled = null;
        lock (_iterationGate)
        {
            if (_iterationState == 1 && _iterationSession == generation)
            {
                _iterationState = 0;
                _iterationSession = 0;
                canceled = _pendingIteration;
                _pendingIteration = null;
            }
        }
        if (canceled is { AwaitsCompletion: true }) canceled.Cancel();
    }

    private bool IsOnOwnerThread()
        => _ownerContext is not null &&
           (Environment.CurrentManagedThreadId == Volatile.Read(ref _ownerThreadId) ||
            ReferenceEquals(SynchronizationContext.Current, _ownerContext));

    private static void DisposeCtsQuietly(CancellationTokenSource? cts)
    {
        try { cts?.Dispose(); }
        catch (ObjectDisposedException) { }
    }

    // 一次泵迭代：同一次唤醒里先按需推固定步，再按需跑 Update+LateUpdate，返回距下一次唤醒的等待。
    private TimeSpan PumpOnce(CancellationToken token, bool onOwnerContext)
    {
        // 换驱动/首次挂接后：只把已经落后整整一个周期的截止点重锚到当前周期之后，避免连续补帧。
        if (_reanchorDeadline)
        {
            _reanchorDeadline = false;
            var targetTicks = (long)_cachedTargetFrameDurationTicks;
            var reanchorNow = GetTimestamp();
            if (_nextFrameDeadline != 0 && targetTicks > 0 && reanchorNow - _nextFrameDeadline >= targetTicks)
                _nextFrameDeadline = reanchorNow;
        }

        var iterationStart = GetTimestamp();
        ProcessMainThreadOperations(onOwnerContext);

        // 步长与上限只能在泵线程上落到采样器：它们会改 Advance 读写的步长与累加器。
        // 取出必须是原子的：Read 后再 Write(0) 会把这两步之间写入的新值静默抹掉。
        var pendingInterval = Interlocked.Exchange(ref _pendingFixedIntervalMs, 0);
        if (pendingInterval != 0)
            _fixedSampler.Step = TimeSpan.FromMilliseconds(pendingInterval);
        var pendingMaxSteps = Interlocked.Exchange(ref _pendingFixedMaxSteps, 0);
        if (pendingMaxSteps != 0)
            _fixedSampler.MaxStepsPerCall = pendingMaxSteps;
        var pendingBudget = Interlocked.Exchange(ref _pendingFrameBudgetTicks, -1);
        if (pendingBudget >= 0)
            Interlocked.Exchange(ref _frameBudgetTicks, pendingBudget);

        // 刚结算的增删先刷新缓存，固定步与更新帧才读到同一份派发数组。
        GetCachedWrappers();
        // 注册结算只跑 Awake；Start 在这里按派发顺序补跑，先于本轮 FixedUpdate/Update。
        InvokePendingStarts(onOwnerContext);

        // 固定步先于更新帧。模式按通道绑定：Step 逐步交付（一次 Advance 最多 MaxStepsPerCall 步），
        // Batch 一次醒来把全部欠步合成一个批量回调交付。
        var fixedSampleStart = GetTimestamp();
        if (Volatile.Read(ref _fixedMode) == (int)TickFixedMode.Batch)
            RunFixedBatchStage(token, onOwnerContext);
        else
            RunFixedStepsStage(token, onOwnerContext);

        var updateDue = _nextFrameDeadline == 0 || GetTimestamp() >= _nextFrameDeadline;
        var updateRetried = false;
        if (updateDue)
        {
            var sample = _updateSampler.Sample();
            if (sample.Delta == TimeSpan.Zero)
            {
                // 总线同一次 tick 内没有前进：下轮再采样，按 TickManager.MIN_SLEEP_MS 退让。
                _nextFrameDeadline = 0;
                updateRetried = true;
            }
            else
            {
                var frameArgs = CreateFrameEventArgs(
                    sample.Delta,
                    sample.Total,
                    ComputeFixedInterpolationAlpha());
                FillFixedMetadata(
                    frameArgs,
                    _fixedSampler.DeliveredSteps,
                    _fixedSampler.EarnedSteps,
                    _fixedSampler.PendingSteps,
                    _fixedSampler.Step,
                    _fixedSampler.AccumulatorFraction,
                    _fixedSampler.Epoch,
                    _fixedSampler.SkippedSteps);
                ExecuteBehaviorsUpdateSync(frameArgs, token, onOwnerContext);
                ExecuteBehaviorsLateUpdateSync(frameArgs, token, onOwnerContext);
                _frameEventArgsPool.Return(frameArgs);

                UpdatePerformanceStats(iterationStart, sample.Total);
                _nextFrameDeadline = AdvanceFrameDeadline(_nextFrameDeadline, iterationStart);
                Interlocked.Increment(ref _totalFrames);
            }
        }

        var now = GetTimestamp();
        var fixedWait = ComputeFixedWait(fixedSampleStart, now);
        TimeSpan updateWait;
        if (updateRetried)
        {
            updateWait = TimeSpan.FromMilliseconds(TickManager.MIN_SLEEP_MS);
        }
        else if (_nextFrameDeadline == 0)
        {
            updateWait = TimeSpan.Zero;
        }
        else
        {
            var waitTicks = _nextFrameDeadline - now;
            updateWait = waitTicks > 0
                ? TimeConversion.TicksToTimeSpan(waitTicks, TimeConversion.DefaultTicksPerSecond)
                : TimeSpan.Zero;
        }

        return updateWait < fixedWait ? updateWait : fixedWait;
    }

    // Step 模式固定阶段：一次 Advance 最多交付 MaxStepsPerCall 步，欠账留给后续迭代与让出间隔偿还。
    private void RunFixedStepsStage(CancellationToken token, bool onOwnerContext)
    {
        var fixedCount = _fixedSampler.Advance(out var fixedSample);
        var skippedBeforeAdvance = _fixedSampler.SkippedSteps;
        // 采样器归泵线程所有，欠账与跳过数由泵在每次 Advance/消费跳过请求后发布，查询方不碰采样器。
        PublishFixedStatistics();
        ConsumePendingSkip();
        if (fixedCount <= 0) return;

        var stepDuration = _fixedSampler.Step;
        var stepTicks = stepDuration.Ticks;
        var firstStep = fixedSample.Step - fixedCount + 1;
        var earned = _fixedSampler.EarnedSteps;

        for (var i = 0; i < fixedCount; i++)
        {
            var currentStep = firstStep + i;
            // 仍欠的步 = 本条及本轮批次剩余步之外尚未交付的步账；已按跳过请求记账的部分不再计入欠步。
            var skippedSinceAdvance = _fixedSampler.SkippedSteps - skippedBeforeAdvance;
            var pendingAfter = earned - currentStep - skippedSinceAdvance;
            if (pendingAfter < 0) pendingAfter = 0;

            // 固定步落在边界上，插值系数为 0；每一步的 Total 是自己的步序号乘步长。
            var fixedFrameArgs = CreateFrameEventArgs(
                stepDuration,
                MultiplyTicks(currentStep, stepTicks),
                0d);
            FillFixedMetadata(
                fixedFrameArgs,
                currentStep,
                earned,
                pendingAfter,
                stepDuration,
                _fixedSampler.AccumulatorFraction,
                _fixedSampler.Epoch,
                _fixedSampler.SkippedSteps);
            ExecuteBehaviorsFixedUpdateSync(fixedFrameArgs, token, onOwnerContext);
            _frameEventArgsPool.Return(fixedFrameArgs);
            // 钩子内可能刚发出跳过请求：在步与步之间立刻消费，欠账不必等到下一次唤醒才清。
            ConsumePendingSkip();
        }
    }

    // Batch 模式固定阶段：一次醒来把全部欠步合成一个批量事件，派发给全部行为一次。
    private void RunFixedBatchStage(CancellationToken token, bool onOwnerContext)
    {
        var steps = _fixedSampler.AdvanceAll(out var batchSample);
        PublishFixedStatistics();
        ConsumePendingSkip();
        if (steps <= 0) return;

        var stepDuration = _fixedSampler.Step;
        var stepTicks = stepDuration.Ticks;
        var lastStep = batchSample.Step;
        var firstStep = lastStep - steps + 1;
        var earned = _fixedSampler.EarnedSteps;
        var pending = _fixedSampler.PendingSteps;
        if (pending < 0) pending = 0;
        var accumulatorFraction = _fixedSampler.AccumulatorFraction;
        var epoch = _fixedSampler.Epoch;
        var skipped = _fixedSampler.SkippedSteps;

        var batchArgs = _fixedBatchEventArgsPool.Get();
        batchArgs.DeltaTime = MultiplyTicks(steps, stepTicks);
        batchArgs.TotalTime = MultiplyTicks(lastStep, stepTicks);
        batchArgs.CurrentFPS = _currentFPS;
        batchArgs.TargetFPS = Volatile.Read(ref _targetFPS);
        // 批量事件在交付完全部到期步之后，插值系数与余数比例一致。
        batchArgs.FixedInterpolationAlpha = accumulatorFraction;
        batchArgs.Handled = false;
        batchArgs.FirstStepIndex = firstStep;
        batchArgs.Steps = steps;
        batchArgs.FixedStepIndex = lastStep;
        batchArgs.FixedEarnedSteps = earned;
        batchArgs.FixedPendingSteps = pending;
        batchArgs.FixedStep = stepDuration;
        batchArgs.FixedAccumulatorFraction = accumulatorFraction;
        batchArgs.FixedEpoch = epoch;
        batchArgs.FixedSkippedSteps = skipped;

        ExecuteBehaviorsFixedBatchSync(batchArgs, token, onOwnerContext);
        _fixedBatchEventArgsPool.Return(batchArgs);
    }

    // 发布采样器的欠步与累计跳过数：只有泵线程读写采样器，查询面读这两个发布字段。
    private void PublishFixedStatistics()
    {
        Interlocked.Exchange(ref _fixedPendingSteps, _fixedSampler.PendingSteps);
        Interlocked.Exchange(ref _fixedSkippedSteps, _fixedSampler.SkippedSteps);
    }

    // 取走跨线程累加的跳过请求并落到采样器；采样器归属泵线程，这里正是唯一调用点。
    private void ConsumePendingSkip()
    {
        var request = Interlocked.Exchange(ref _pendingSkipFixedSteps, 0);
        if (request <= 0) return;
        if (_fixedSampler.SkipPendingSteps(request) > 0)
            PublishFixedStatistics();
    }

    // 下一次固定步边界的等待时长：采样器给的是虚拟时间，按总线速率折算成墙钟并扣掉已过去的墙钟时间。
    private TimeSpan ComputeFixedWait(long advanceTimestamp, long now)
    {
        // Step 模式仍有欠账时 TimeToNextStep 为 0，直接返回 0 会让同步泵与 Owner 泵热转；
        // 改为按协作让出间隔继续偿还，更新帧与宿主上下文因此仍有执行机会。
        if (_fixedSampler.PendingSteps > 0)
            return TimeSpan.FromMilliseconds(TickManager.FIXED_CATCHUP_YIELD_MS);

        var remaining = _fixedSampler.TimeToNextStep;
        if (remaining <= TimeSpan.Zero) return TimeSpan.Zero;

        var rate = _bus.Rate;
        if (rate <= 0d) return TimeSpan.Zero;

        var wall = TimeSpan.FromTicks((long)(remaining.Ticks / rate));
        var spent = now - advanceTimestamp;
        if (spent > 0)
            wall -= TimeConversion.TicksToTimeSpan(spent, TimeConversion.DefaultTicksPerSecond);
        return wall > TimeSpan.Zero ? wall : TimeSpan.Zero;
    }

    // 下一个更新帧的绝对截止点：在上一拍截止点上加一个周期；迟到超过一个周期才重锚到当前，避免连续补帧。
    private long AdvanceFrameDeadline(long nextFrameDeadline, long frameStartTime)
    {
        var target = (long)_cachedTargetFrameDurationTicks;
        if (target <= 0) return 0;

        nextFrameDeadline = nextFrameDeadline == 0 ? frameStartTime + target : nextFrameDeadline + target;
        var now = GetTimestamp();
        if (now - nextFrameDeadline >= target)
            nextFrameDeadline = now;
        return nextFrameDeadline;
    }

    // 固定步插值系数：余数占一个步长的比例，落在 [0,1)；仍有欠步时确定性取 0（下一步已到期，不越过最新固定态）。
    private double ComputeFixedInterpolationAlpha()
    {
        var step = _fixedSampler.Step;
        if (step <= TimeSpan.Zero) return 0d;
        if (_fixedSampler.PendingSteps > 0) return 0d;

        var stepTicks = step.Ticks;
        var elapsedTicks = stepTicks - _fixedSampler.TimeToNextStep.Ticks;
        if (elapsedTicks <= 0) return 0d;
        if (elapsedTicks >= stepTicks) return (stepTicks - 1) / (double)stepTicks;
        return elapsedTicks / (double)stepTicks;
    }

    #endregion

    #region Behavior execution

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ExecuteBehaviorsUpdateSync(FrameEventArgs frameArgs, CancellationToken token, bool onOwnerContext)
    {
        var wrappers = GetCachedWrappers();
        var strongTargets = _cachedStrongTargets;
        // 无 Owner 上下文，或绑定后全部行为都匹配且迭代就在宿主上下文上：沿用零分配的直通循环。
        var routed = _ownerContext is not null && (!onOwnerContext || _cachedHasBackgroundBehaviors);
        for (int i = 0; i < wrappers.Length; i++)
        {
            if (frameArgs.Handled || token.IsCancellationRequested) break;
            var behavior = strongTargets[i];
            if (behavior is null)
            {
                var w = wrappers[i];
                if (!w.IsActive) continue;
                behavior = w.ResolveWeak();
                if (behavior is null)
                {
                    // 弱目标已回收：置脏让下一份快照把它清掉，不依赖周期性全量重建。
                    _wrappersNeedSort = true;
                    continue;
                }
            }

            if (routed)
            {
                InvokeFrameStage(behavior, wrappers[i], frameArgs, "Update", onOwnerContext);
                continue;
            }

            try { behavior.InvokeUpdate(frameArgs); }
            catch (Exception ex) { TickManager.ReportBehaviorError(Name, "Update", ex); }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ExecuteBehaviorsLateUpdateSync(FrameEventArgs frameArgs, CancellationToken token, bool onOwnerContext)
    {
        var wrappers = GetCachedWrappers();
        var strongTargets = _cachedStrongTargets;
        var routed = _ownerContext is not null && (!onOwnerContext || _cachedHasBackgroundBehaviors);
        for (int i = 0; i < wrappers.Length; i++)
        {
            if (frameArgs.Handled || token.IsCancellationRequested) break;
            var behavior = strongTargets[i];
            if (behavior is null)
            {
                var w = wrappers[i];
                if (!w.IsActive) continue;
                behavior = w.ResolveWeak();
                if (behavior is null)
                {
                    _wrappersNeedSort = true;
                    continue;
                }
            }

            if (routed)
            {
                InvokeFrameStage(behavior, wrappers[i], frameArgs, "LateUpdate", onOwnerContext);
                continue;
            }

            try { behavior.InvokeLateUpdate(frameArgs); }
            catch (Exception ex) { TickManager.ReportBehaviorError(Name, "LateUpdate", ex); }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ExecuteBehaviorsFixedUpdateSync(FrameEventArgs frameArgs, CancellationToken token, bool onOwnerContext)
    {
        // 与更新帧共用同一份缓存数组；单泵下重建与派发都在同一条线程上。
        var wrappers = _cachedWrappers;
        var strongTargets = _cachedStrongTargets;
        var routed = _ownerContext is not null && (!onOwnerContext || _cachedHasBackgroundBehaviors);
        for (int i = 0; i < wrappers.Length; i++)
        {
            if (frameArgs.Handled || token.IsCancellationRequested) break;
            var behavior = strongTargets[i];
            if (behavior is null)
            {
                var w = wrappers[i];
                if (!w.IsActive) continue;
                behavior = w.ResolveWeak();
                if (behavior is null)
                {
                    _wrappersNeedSort = true;
                    continue;
                }
            }

            if (routed)
            {
                InvokeFrameStage(behavior, wrappers[i], frameArgs, "FixedUpdate", onOwnerContext);
                continue;
            }

            try { behavior.InvokeFixedUpdate(frameArgs); }
            catch (Exception ex) { TickManager.ReportBehaviorError(Name, "FixedUpdate", ex); }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ExecuteBehaviorsFixedBatchSync(FixedBatchEventArgs frameArgs, CancellationToken token, bool onOwnerContext)
    {
        // 与更新帧共用同一份缓存数组；单泵下重建与派发都在同一条线程上。
        var wrappers = _cachedWrappers;
        var strongTargets = _cachedStrongTargets;
        var routed = _ownerContext is not null && (!onOwnerContext || _cachedHasBackgroundBehaviors);
        for (int i = 0; i < wrappers.Length; i++)
        {
            if (frameArgs.Handled || token.IsCancellationRequested) break;
            var behavior = strongTargets[i];
            if (behavior is null)
            {
                var w = wrappers[i];
                if (!w.IsActive) continue;
                behavior = w.ResolveWeak();
                if (behavior is null)
                {
                    _wrappersNeedSort = true;
                    continue;
                }
            }

            if (routed)
            {
                InvokeFrameStage(behavior, wrappers[i], frameArgs, "FixedBatch", onOwnerContext);
                continue;
            }

            try { behavior.InvokeFixedBatch(frameArgs); }
            catch (Exception ex) { TickManager.ReportBehaviorError(Name, "FixedBatch", ex); }
        }
    }

    private bool IsOwnerRequirement(BehaviorWrapper wrapper)
        => wrapper.ThreadMode == TickThreadMode.Owner
           && wrapper.OwnerContext is not null
           && ReferenceEquals(wrapper.OwnerContext, _ownerContext);

    // 混合模式下的单行为分派：匹配绑定上下文的 Owner 行为留当前上下文；
    // 其余行为（Background、无上下文 Owner、冲突 Owner）回退到后台路径，顺序由调用方串行保证。
    private void InvokeFrameStage(
        ITickable behavior,
        BehaviorWrapper wrapper,
        FrameEventArgs args,
        string stage,
        bool onOwnerContext)
    {
        if (IsOwnerRequirement(wrapper))
        {
            if (onOwnerContext)
                ExecuteStage(behavior, args, stage);
            else
                RunOnOwnerContextSync(behavior, args, stage);
            return;
        }

        if (_ownerContext is not null && onOwnerContext)
            RunOnBackgroundThread(behavior, args, stage);
        else
            ExecuteStage(behavior, args, stage);
    }

    // 把刚结算的注册攒下的 Start 按派发顺序一次性补跑到本帧阶段之前。
    private void InvokePendingStarts(bool onOwnerContext)
    {
        if (!_hasPendingStarts) return;
        _hasPendingStarts = false;

        var wrappers = GetCachedWrappers();
        var strongTargets = _cachedStrongTargets;
        for (int i = 0; i < wrappers.Length; i++)
        {
            var wrapper = wrappers[i];
            if (!wrapper.StartPending) continue;
            var behavior = strongTargets[i] ?? wrapper.ResolveWeak();
            if (behavior is null) continue;
            wrapper.StartPending = false;
            InvokeHook(behavior, wrapper, "Start", onOwnerContext);
        }
    }

    private void InvokeHook(ITickable behavior, BehaviorWrapper wrapper, string stage, bool onOwnerContext)
    {
        if (IsOwnerRequirement(wrapper))
        {
            if (onOwnerContext)
                ExecuteStage(behavior, null, stage);
            else
                RunOnOwnerContextSync(behavior, null, stage);
            return;
        }

        if (_ownerContext is not null && onOwnerContext)
            RunOnBackgroundThread(behavior, null, stage);
        else
            ExecuteStage(behavior, null, stage);
    }

    private void ExecuteStage(ITickable behavior, FrameEventArgs? args, string stage)
    {
        try
        {
            switch (stage)
            {
                case "Awake":
                    behavior.InvokeAwake();
                    break;
                case "Start":
                    behavior.InvokeStart();
                    break;
                case "Update":
                    behavior.InvokeUpdate(args!);
                    break;
                case "LateUpdate":
                    behavior.InvokeLateUpdate(args!);
                    break;
                case "FixedUpdate":
                    behavior.InvokeFixedUpdate(args!);
                    break;
                case "FixedBatch":
                    behavior.InvokeFixedBatch((FixedBatchEventArgs)args!);
                    break;
                case "Exit":
                    if (behavior is ITickableLifecycle exit) exit.InvokeExit();
                    break;
            }
        }
        catch (Exception ex)
        {
            TickManager.ReportBehaviorError(Name, stage, ex);
        }
    }

    private void RunOnBackgroundThread(ITickable behavior, FrameEventArgs? args, string stage)
    {
        lock (_backgroundCallGate)
        {
            lock (_backgroundDispatchGate)
            {
                _backgroundBehavior = behavior;
                _backgroundArgs = args;
                _backgroundStage = stage;
                _backgroundCompleted = false;
            }

#if NET5_0_OR_GREATER
            // 渠道自身作为可复用工作项入队，避免 ThreadPool 为每次分派分配队列节点。
            ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
#else
            ThreadPool.UnsafeQueueUserWorkItem(_backgroundDispatchCallback, null);
#endif

            lock (_backgroundDispatchGate)
            {
                while (!_backgroundCompleted)
                    Monitor.Wait(_backgroundDispatchGate);
            }
        }
    }

    private void RunBackgroundDispatch(object? state)
    {
        ITickable? behavior;
        FrameEventArgs? args;
        string? stage;
        lock (_backgroundDispatchGate)
        {
            behavior = _backgroundBehavior;
            args = _backgroundArgs;
            stage = _backgroundStage;
        }

        try
        {
            if (behavior is not null && stage is not null)
                ExecuteStage(behavior, args, stage);
        }
        finally
        {
            lock (_backgroundDispatchGate)
            {
                _backgroundCompleted = true;
                Monitor.PulseAll(_backgroundDispatchGate);
            }
        }
    }

#if NET5_0_OR_GREATER
    void IThreadPoolWorkItem.Execute() => RunBackgroundDispatch(null);
#endif

    // 同步编组到 Owner 上下文：只在迭代之外（例如 RemoveChannel 拆卸钩子）且调用线程不是宿主线程时使用。
    // 宿主上下文迟迟不消费时兜底在当前调用线程执行，避免拆卸路径永久挂住（例如宿主已停摆或应用退出）；
    // 槽位 State 保证钩子只执行一次，超时后晚到的回调直接跳过。
    private void RunOnOwnerContextSync(ITickable behavior, FrameEventArgs? args, string stage)
    {
        var context = _ownerContext;
        if (context is null || IsOnOwnerThread())
        {
            ExecuteStage(behavior, args, stage);
            return;
        }

        lock (_ownerSyncCallGate)
        {
            var slot = _ownerSyncSlot ??= new OwnerSyncDispatchSlot();
            lock (slot)
            {
                slot.Behavior = behavior;
                slot.Args = args;
                slot.Stage = stage;
                slot.State = 0;
                slot.Completed = false;
            }

            try
            {
                context.Post(_ownerSyncCallback, slot);

                var start = GetTimestamp();
                lock (slot)
                {
                    while (!slot.Completed)
                    {
                        var elapsed = GetTimestamp() - start;
                        var remaining = TickManager.OwnerSyncTimeoutTicks - elapsed;
                        if (remaining <= 0) break;
                        var waitMilliseconds = (int)Math.Ceiling(remaining * 1000d / Stopwatch.Frequency);
                        if (waitMilliseconds < 1) waitMilliseconds = 1;
                        Monitor.Wait(slot, waitMilliseconds);
                    }

                    if (slot.Completed) return;
                }
            }
            catch (Exception ex)
            {
                TickManager.ReportBehaviorError(Name, stage, ex);
            }

            // 回调未执行完（或 Post 失败）仍引用旧槽：弃用它，下一次调用换新槽，晚到的旧回调只碰旧槽。
            _ownerSyncSlot = null;

            if (Interlocked.CompareExchange(ref slot.State, 2, 0) == 0 &&
                slot.Behavior is { } target &&
                slot.Stage is { } stageName)
            {
                ExecuteStage(target, slot.Args, stageName);
            }
        }
    }

    private void RunOwnerSyncDispatch(object? state)
    {
        if (state is not OwnerSyncDispatchSlot slot) return;
        if (Interlocked.CompareExchange(ref slot.State, 1, 0) != 0) return;

        ITickable? behavior;
        FrameEventArgs? args;
        string? stage;
        lock (slot)
        {
            behavior = slot.Behavior;
            args = slot.Args;
            stage = slot.Stage;
        }

        try
        {
            if (behavior is not null && stage is not null)
                ExecuteStage(behavior, args, stage);
        }
        finally
        {
            lock (slot)
            {
                slot.Completed = true;
                Monitor.PulseAll(slot);
            }
        }
    }

    #endregion

    #region Helper methods

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private BehaviorWrapper[] GetCachedWrappers()
    {
        if (_wrappersNeedSort) RebuildCachedWrappers();
        return _cachedWrappers;
    }

    private void ProcessMainThreadOperations(bool onOwnerContext)
    {
        // Limit the number processed per frame to prevent stutter
        int processed = 0;
        while (processed < 64 && _mainThreadQueue.TryDequeue(out var action))
        {
            try { action(); } catch (Exception ex) { TickManager.ReportBehaviorError(Name, "MainThread", ex); }
            processed++;
        }

        ProcessConfigChanges();
        ProcessBehaviorOperations(onOwnerContext);
    }

    private void ProcessConfigChanges()
    {
        while (_configQueue.TryDequeue(out var config))
        {
            // 目标帧率走队列是为了让这个字段和下面那个缓存一起改：它们必须同时生效，
            // 而两者都只有 update 循环会读。
            if (config.TargetFPS.HasValue)
            {
                Volatile.Write(ref _targetFPS, config.TargetFPS.Value);
                _cachedTargetFrameDurationTicks = (double)Stopwatch.Frequency / config.TargetFPS.Value;
            }

            config.Reset();
            _configRequestPool.Return(config);
        }
    }

    // 按入队顺序结算注册与注销。同一实例已注册（或已在先一条入队操作里注册）时，重复注册是空操作：
    // 不重跑 Awake/Start，不产生第二个 wrapper。移除后再次注册会重新走完整起始钩子。
    private void ProcessBehaviorOperations(bool onOwnerContext)
    {
        bool changed = false;
        while (_behaviorQueue.TryDequeue(out var operation))
        {
            var behavior = operation.Behavior;
            if (behavior is null) continue;

            if (operation.IsRemove)
            {
                BehaviorWrapper? existing;
                lock (_wrappersGate)
                {
                    if (!TryGetWrapperLocked(behavior, out existing)) continue;
                }

                // 注销结算：Exit → 移出存储。钩子异常隔离，抛了也继续移除。
                InvokeHook(behavior, existing!, "Exit", onOwnerContext);

                lock (_wrappersGate)
                {
                    var removed = false;
                    if (_strongBehaviors.TryGetValue(behavior, out var strong) && ReferenceEquals(strong, existing))
                    {
                        removed = _strongBehaviors.Remove(behavior);
                    }
                    else if (_weakBehaviors.TryGetValue(behavior, out var weak) && ReferenceEquals(weak, existing))
                    {
                        _weakBehaviors.Remove(behavior);
                        _weakWrappers.Remove(existing);
                        removed = true;
                    }

                    if (removed)
                    {
                        existing!.Clear();
                        _wrapperPool.Return(existing);
                        changed = true;
                    }
                }

                continue;
            }

            BehaviorWrapper? addedWrapper = null;
            var contextConflict = false;
            // 与 RebuildCachedWrappers 的快照同门：否则新增可能落在快照之后、标志又在清位之后被抹掉。
            lock (_wrappersGate)
            {
                if (!IsRegisteredLocked(behavior))
                {
                    var wrapper = _wrapperPool.Get();
                    var order = ReadOrder(behavior);
                    var executionOrder = Interlocked.Increment(ref _instanceCounter);
                    if (operation.IsWeak)
                    {
                        wrapper.ResetWeak(
                            behavior,
                            order,
                            executionOrder,
                            operation.ThreadMode,
                            operation.OwnerContext,
                            operation.OwnerThreadId);
                        _weakBehaviors.Add(behavior, wrapper);
                        _weakWrappers.Add(wrapper);
                    }
                    else
                    {
                        wrapper.Reset(
                            behavior,
                            order,
                            executionOrder,
                            operation.ThreadMode,
                            operation.OwnerContext,
                            operation.OwnerThreadId);
                        _strongBehaviors[behavior] = wrapper;
                    }

                    contextConflict = operation.ThreadMode == TickThreadMode.Owner
                        && operation.OwnerContext is not null
                        && _ownerContext is not null
                        && !ReferenceEquals(operation.OwnerContext, _ownerContext);
                    addedWrapper = wrapper;
                }
            }

            if (addedWrapper is null) continue;
            _hasPendingStarts = true;
            if (contextConflict)
            {
                TickManager.ReportBehaviorError(
                    Name,
                    "ThreadMode",
                    new InvalidOperationException(
                        "A behaviour requested an owner SynchronizationContext different from the channel's bound host context and falls back to the background thread path."));
            }

            // 注册结算只跑 Awake；Start 在首次帧阶段前由 InvokePendingStarts 统一补跑。
            InvokeHook(behavior, addedWrapper, "Awake", onOwnerContext);
            changed = true;
        }

        if (changed) _wrappersNeedSort = true;
    }

    private static int ReadOrder(ITickable behavior)
        => behavior is ITickableOrder ordered ? ordered.Order : 0;

    private bool IsRegisteredLocked(ITickable behavior)
        => _strongBehaviors.ContainsKey(behavior) || _weakBehaviors.TryGetValue(behavior, out _);

    private bool TryGetWrapperLocked(ITickable behavior, out BehaviorWrapper? wrapper)
    {
        if (_strongBehaviors.TryGetValue(behavior, out var strong))
        {
            wrapper = strong;
            return true;
        }

        if (_weakBehaviors.TryGetValue(behavior, out var weak))
        {
            wrapper = weak;
            return true;
        }

        wrapper = null;
        return false;
    }

    /// <summary>
    /// Builds the arguments for one frame. Both times come from a <see cref="TimeSample"/>, so the rate has
    /// already been applied by the clock rather than scaled here afterwards — which is also why
    /// <c>DeltaTime</c> is the virtual interval and <c>TotalTime</c> excludes everything spent stalled.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private FrameEventArgs CreateFrameEventArgs(TimeSpan delta, TimeSpan total, double fixedInterpolationAlpha)
    {
        var frameArgs = _frameEventArgsPool.Get();
        frameArgs.DeltaTime = delta;
        frameArgs.TotalTime = total;
        frameArgs.CurrentFPS = _currentFPS;
        frameArgs.TargetFPS = Volatile.Read(ref _targetFPS);
        frameArgs.FixedInterpolationAlpha = fixedInterpolationAlpha;
        frameArgs.Handled = false;
        // 池化复用时先把固定步元数据清零，再由调用方按阶段补齐。
        frameArgs.FixedStepIndex = 0;
        frameArgs.FixedEarnedSteps = 0;
        frameArgs.FixedPendingSteps = 0;
        frameArgs.FixedStep = TimeSpan.Zero;
        frameArgs.FixedAccumulatorFraction = 0d;
        frameArgs.FixedEpoch = 0;
        frameArgs.FixedSkippedSteps = 0;
        return frameArgs;
    }

    // 补齐固定步元数据；每帧每条参数都重写全部字段，池化复用不残留上一帧。
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FillFixedMetadata(
        FrameEventArgs args,
        long stepIndex,
        long earnedSteps,
        long pendingSteps,
        TimeSpan step,
        double accumulatorFraction,
        long epoch,
        long skippedSteps)
    {
        args.FixedStepIndex = stepIndex;
        args.FixedEarnedSteps = earnedSteps;
        args.FixedPendingSteps = pendingSteps;
        args.FixedStep = step;
        args.FixedAccumulatorFraction = accumulatorFraction;
        args.FixedEpoch = epoch;
        args.FixedSkippedSteps = skippedSteps;
    }

    // 步数乘步长换算成 TimeSpan；超出 TimeSpan 范围时饱和到 MaxValue，不抛溢出异常。
    private static TimeSpan MultiplyTicks(long count, long ticksPerUnit)
    {
        if (count <= 0 || ticksPerUnit <= 0) return TimeSpan.Zero;
        if (count > long.MaxValue / ticksPerUnit) return TimeSpan.MaxValue;
        return TimeSpan.FromTicks(count * ticksPerUnit);
    }

    // 睡满 duration。分块是为了在 TickManager.MAX_SLEEP_CHUNK_MS 内察觉取消；有高分辨率可等待定时器时走它，
    // 否则退回 Thread.Sleep（粗粒度系统 tick 会把 16ms 等待抬到约 31ms）。
    private static void Sleep(TimeSpan duration, CancellationToken token, PreciseWaitableTimer? precise)
    {
        var chunk = TimeSpan.FromMilliseconds(TickManager.MAX_SLEEP_CHUNK_MS);
        for (var remaining = duration; remaining > TimeSpan.Zero; remaining -= chunk)
        {
            if (token.IsCancellationRequested) return;
            var slice = remaining < chunk ? remaining : chunk;
            if (precise is not null && precise.Arm(slice))
            {
                precise.WaitOne();
            }
            else
            {
#if NET5_0_OR_GREATER
                PreciseSleep.Sleep(slice);
#else
                Thread.Sleep(slice);
#endif
            }
        }
    }

    private void RebuildCachedWrappers()
    {
        // 注册/注销也在这把门内改存储与排序标志，所以快照与「清标志」之间不会漏掉一次新增。
        lock (_wrappersGate)
        {
            var arr = BuildSortedWrappersLocked();
            var strongTargets = new ITickable?[arr.Length];
            var ownerContext = _ownerContext;
            var hasBackground = false;
            for (var i = 0; i < arr.Length; i++)
            {
                // 弱包装的 Behavior 为 null：缓存数组不能强持有可回收的弱目标。
                strongTargets[i] = arr[i].Behavior;
                if (ownerContext is not null && !IsOwnerRequirement(arr[i]))
                    hasBackground = true;
            }

            _cachedWrappers = arr;
            _cachedStrongTargets = strongTargets;
            _cachedHasBackgroundBehaviors = hasBackground;
            _wrappersNeedSort = false;
        }
    }

    private BehaviorWrapper[] BuildSortedWrappersLocked()
    {
        var list = new List<BehaviorWrapper>(_strongBehaviors.Count + 4);
        foreach (var wrapper in _strongBehaviors.Values)
        {
            if (wrapper.IsActive && wrapper.Resolve() is not null) list.Add(wrapper);
        }

        List<BehaviorWrapper>? deadWeak = null;
        foreach (var wrapper in _weakWrappers)
        {
            if (wrapper.IsActive && wrapper.Resolve() is not null)
            {
                list.Add(wrapper);
            }
            else
            {
                (deadWeak ??= new List<BehaviorWrapper>()).Add(wrapper);
            }
        }

        if (deadWeak is not null)
        {
            foreach (var wrapper in deadWeak)
            {
                _weakWrappers.Remove(wrapper);
                wrapper.Clear();
                _wrapperPool.Return(wrapper);
            }
        }

        // O(N log N) 按 (Order, 注册序号)：注册序号全局唯一，比较无相等项，等价于稳定排序。
        list.Sort(WrapperOrderComparison);
        return list.ToArray();
    }

    private static readonly Comparison<BehaviorWrapper> WrapperOrderComparison = CompareOrder;

    private static int CompareOrder(BehaviorWrapper left, BehaviorWrapper right)
    {
        var byOrder = left.Order.CompareTo(right.Order);
        return byOrder != 0 ? byOrder : left.ExecutionOrder.CompareTo(right.ExecutionOrder);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long GetTimestamp() => Stopwatch.GetTimestamp();

    // 发布采样器刚报的总时间，而不是在这里累加增量：总时间归时钟所有，不含停摆期，速率也已由总线施加。
    private void UpdatePerformanceStats(long frameStartTime, TimeSpan total)
    {
        Interlocked.Exchange(ref _totalTimeTicks, total.Ticks);
        _fpsCounter++;

        lock (_statisticsGate)
        {
            if (_lastProducedFrameTimestamp != 0)
            {
                var intervalTicks = frameStartTime - _lastProducedFrameTimestamp;
                if (intervalTicks > 0)
                {
                    _frameIntervals[_frameIntervalNext] = intervalTicks;
                    _frameIntervalNext = (_frameIntervalNext + 1) % _frameIntervals.Length;
                    if (_frameIntervalCount < _frameIntervals.Length) _frameIntervalCount++;
                }

                var budgetTicks = Interlocked.Read(ref _frameBudgetTicks);
                if (budgetTicks > 0 && intervalTicks > budgetTicks) _longFrameCount++;
            }

            _lastProducedFrameTimestamp = frameStartTime;
        }

        // FPS 量的是墙钟，所以这里用泵的开始时刻而不是虚拟时间。
        if (frameStartTime - Interlocked.Read(ref _fpsLastUpdateTimestamp) >= Stopwatch.Frequency)
        {
            _currentFPS = _fpsCounter;
            _fpsCounter = 0;
            Interlocked.Exchange(ref _fpsLastUpdateTimestamp, frameStartTime);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsRecentActivity(long lastActivityTimestamp)
    {
        if (lastActivityTimestamp <= 0)
            return false;

        return TimeConversion.TicksToMilliseconds(
            GetTimestamp() - lastActivityTimestamp,
            TimeConversion.DefaultTicksPerSecond) < TickManager.THREAD_INACTIVITY_TIMEOUT_MS;
    }

    private void ResetStatistics()
    {
        Interlocked.Exchange(ref _totalTimeTicks, 0);
        _currentFPS = 0;
        _fpsCounter = 0;
        Interlocked.Exchange(ref _fpsLastUpdateTimestamp, 0);
        Interlocked.Exchange(ref _totalFrames, 0);
        Interlocked.Exchange(ref _fixedPendingSteps, 0);
        Interlocked.Exchange(ref _fixedSkippedSteps, 0);
        Interlocked.Exchange(ref _pendingSkipFixedSteps, 0);
        lock (_statisticsGate)
        {
            Array.Clear(_frameIntervals, 0, _frameIntervals.Length);
            _frameIntervalNext = 0;
            _frameIntervalCount = 0;
            _longFrameCount = 0;
            _lastProducedFrameTimestamp = 0;
        }
    }

    private void ClearQueues()
    {
        Interlocked.Exchange(ref _pendingSkipFixedSteps, 0);
        while (_configQueue.TryDequeue(out var config))
        {
            config.Reset();
            _configRequestPool.Return(config);
        }

        while (_mainThreadQueue.TryDequeue(out _)) { }
        while (_behaviorQueue.TryDequeue(out _)) { }
    }

    private void ForceCleanup()
    {
        lock (_lifecycleGate)
        {
            // 并发的 Start 已经起了新一代：这里清的是上一次超时没关掉的那些，不能动新的。
            if (_isRunning) return;

            // 不在这里 Dispose：未退出的泵可能还会用到令牌，退出后由该泵自己在 finally 释放。
            try { _cts?.Cancel(); }
            catch (ObjectDisposedException) { }
            _cts = null;

            _pumpThread = null;
            _pumpTask = null;
            _isRunning = false;
            _isUpdateThreadActive = false;
            _isFixedUpdateThreadActive = false;

            ClearQueues();
        }
    }

    private static async Task<bool> WaitForConditionAsync(TimeSpan timeout, TimeSpan checkInterval, Func<bool> condition)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (condition()) return true;
            await Task.Delay((int)Math.Max(1, checkInterval.TotalMilliseconds)).ConfigureAwait(false);
        }
        return false;
    }

    #endregion
}
