using System.Collections.ObjectModel;
using VeloxDev.Serialization;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// One runtime execution session (also the public VM carrying the UID):
/// shared context (UID / sequence / logs / shared variables) plus execution position and decision
/// state (maintained by the engine, bound to UI progress).
/// Inherits <see cref="ITaskContext"/>: the compiler passes this session object directly into
/// <see cref="INodeHelper.ReceiveAsync"/>, writing <see cref="Input"/> per node and <see cref="Result"/> after each
/// drive.
/// </summary>
public sealed partial class RuntimeContext : IRuntimeContext, IInputSettable, IIdempotentTaskContext, IRuntimeServices, IRuntimeState, IRuntimePayloadHost, IRunServiceHost, IPlanRuntimeState, ITransactionHost, IDriveTransactionCoordinatesHost, IRuntimeExecutionHost
{
    /// <summary>The run-scoped provider attached by the DI package; <c>null</c> when no container is used.</summary>
    [Archive(ArchiveOptions.IgnoreField)]
    public IWorkflowServiceProvider? Services { get; set; }

    /// <summary>The port the engine uses to address nodes. Defaults to <see cref="DefaultEngineSignalPort"/>.</summary>
    [Archive(ArchiveOptions.IgnoreField)]
    public IEngineSignalPort SignalPort { get; set; } = DefaultEngineSignalPort.Instance;

    /// <summary>The publisher nodes use for source signals. Defaults to the no-op publisher.</summary>
    [Archive(ArchiveOptions.IgnoreField)]
    public IEngineSignalPublisher SignalPublisher { get; set; } = NoOpEngineSignalPublisher.Instance;

    /// <summary>The DI observation sinks; empty when the host registered none.</summary>
    [Archive(ArchiveOptions.IgnoreField)]
    public IReadOnlyList<IPipelineObservationSink> ObservationSinks { get; set; } = [];

    // ── General-plan host overrides ───────────────────────────────────────────
    // 驱动与令牌选项只存在于具体会话：它们不是运行能力，也不该出现在 IRuntimeServices 上。
    // 宿主自带 IRuntimeContext 时拿不到它们，执行器回落到内置行为。

    /// <summary>The node driver the general executor uses; <c>null</c> means <see cref="DefaultNodeDriver"/>.</summary>
    [Archive(ArchiveOptions.IgnoreField)]
    public INodeDriver? NodeDriver { get; set; }

    /// <summary>An explicit plan executor; <c>null</c> lets the runtime construct the default one.</summary>
    [Archive(ArchiveOptions.IgnoreField)]
    public IPlanExecutor? PlanExecutor { get; set; }

    /// <inheritdoc />
    [Archive(ArchiveOptions.IgnoreField)]
    public IJoinPolicy? JoinPolicy { get; set; }

    /// <inheritdoc />
    [Archive(ArchiveOptions.IgnoreField)]
    public ILoopPolicy? LoopPolicy { get; set; }

    /// <summary>The token bounds a cyclic run applies; <c>null</c> uses the defaults.</summary>
    [Archive(ArchiveOptions.IgnoreField)]
    public TokenGraphOptions? TokenOptions { get; set; }

    /// <summary>The executor's live plan view; <c>null</c> outside a general run.</summary>
    internal IPlanRuntimeState? PlanState { get; set; }

    /// <summary>Fills the plan-specific fields into a checkpoint snapshot; set by the general executor.</summary>
    internal Action<ExecutionCheckpoint>? PlanCheckpointEnricher { get; set; }

    /// <summary>
    /// When set, the node driver skips its per-node checkpoint save. A general executor saves at its own quiescent
    /// boundaries instead, where its edge buffers and activation table are consistent with the completed outputs.
    /// </summary>
    internal bool SuppressNodeCheckpoint { get; set; }

    /// <summary>Runtime execution session — always false (only the compile phase is true).</summary>
    public bool IsCompilePhase => false;

    /// <summary>Optional target node the caller wants this run to reach (result/terminal runs).</summary>
    public INodeComponent? Target { get; set; }

    /// <summary>Whether <see cref="Target"/> was actually driven this run (false = condition not satisfied / branch not taken).</summary>
    public bool TargetReached { get; set; }

    // ── Shared context ──
    [VeloxProperty] private Guid _uid = Guid.NewGuid();

    private int _sequence;
    private ObservableCollection<string> _logs = [];

    /// <summary>The last sequence number issued; setting it atomically rebases the counter.</summary>
    /// <remarks>
    /// The setter and <see cref="Next"/> are both read-modify-writes on the same field: a host that rebases the
    /// counter is serialised against an increment instead of racing it with a plain store.
    /// </remarks>
    public int Sequence
    {
        get => Volatile.Read(ref _sequence);
        set
        {
            var old = Interlocked.Exchange(ref _sequence, value);
            if (old != value) OnPropertyChanged(nameof(Sequence));
        }
    }

    /// <summary>The run's log view, shared by the engine, nodes and the host.</summary>
    /// <remarks>
    /// For display use <see cref="SnapshotLogs"/>: appends are serialised under <c>_logsGate</c>, but enumerating
    /// the live collection from another thread is not.
    /// </remarks>
    public ObservableCollection<string> Logs
    {
        get { lock (_logsGate) return _logs; }
        set
        {
            lock (_logsGate)
            {
                if (ReferenceEquals(_logs, value)) return;
                _logs = value ?? [];
            }
            OnPropertyChanged(nameof(Logs));
        }
    }

    // ── Execution position / decision state (maintained by the engine) ──
    [VeloxProperty] private int _nodeIndex = -1;
    [VeloxProperty] private object? _branchKey;
    [VeloxProperty] private int _attempt;
    [VeloxProperty] private bool _isRunning;
    [VeloxProperty] private string _status = "Idle";

    /// <summary>
    /// Current execution status code = the **compile-time fixed number** (CompileContext.Order) of the
    /// node currently executing. At runtime it only jumps between these fixed numbers, never renumbers.
    /// </summary>
    [VeloxProperty] private int _currentOrder = -1;

    // ── Data-flow payload (injected per node by the compiler while driving; exposed as ITaskContext) ──
    // Input is the node's delivery; Seed is the host's entry value; Result is the current (and final) payload.
    [VeloxProperty] private object? _seed;
    [VeloxProperty] private object? _result;
    [VeloxProperty] private ISlotComponent? _sender;
    [VeloxProperty] private ISlotComponent? _receiver;

    /// <summary>The node's input for the current drive.</summary>
    public NodeInput Input { get; set; }

    /// <summary>The edge payload; a compiled drive never sets the slot pair, so it is always null.</summary>
    public object? Value => null;

    // Shared variables (blackboard): readable/writable by nodes, the engine, and the UI; not directly
    // UI-bound, accessed through methods
    private readonly Dictionary<string, object?> _variables = new(StringComparer.OrdinalIgnoreCase);

    // Output registry (Key = source Node reference identity, Value = the output registered this pass + pass stamp):
    // the engine registers after driving each node, and join points aggregate per input group; the pass stamp
    // distinguishes "actually ran this pass" from "old outputs skipped on a re-run".
    private readonly Dictionary<INodeComponent, (int Attempt, object? Value)> _outputs =
        new(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);

    // 扇出分支与检查点读取方可能落在不同线程：产物表、完成列表与黑板共用这一把门。
    // 日志另有 _logsGate（见 AppendLog），两把锁不嵌套。
    private readonly object _stateGate = new();

    // 这次驱动报了什么级别：null = 干净返回，Warning = Warn()，Error = Error() 或抛异常。
    // 引擎按它决定停不停 —— Warning 完全不影响控制流（值照常传下去），Error 在没有处理者时结束整轮。
    internal ExecutionReportLevel? ReportedLevel { get; set; }

    // 本次运行的编译绑定，RunAsync 开头从根图取一份写进来。引擎的主路径把绑定当参数往下传（宿主自带
    // IRuntimeContext 时也拿得到），这里只服务具体类自己的两个方法：节点报错时取 Order、汇合聚合判保留前缀。
    internal IReadOnlyDictionary<INodeComponent, NodeCompileInfo>? CompileBindings { get; set; }

    internal bool TryGetCompileInfo(INodeComponent? node, out NodeCompileInfo? info)
    {
        if (node is not null && CompileBindings is { } bindings && bindings.TryGetValue(node, out info))
            return true;

        info = null;
        return false;
    }

    /// <summary>
    /// Whether this drive reported anything at all — a warning, an error, or a throw. The engine clears it before
    /// each drive; what it reported is what decides where the run goes.
    /// </summary>
    /// <remarks>The setter is here because the contract declares one; assigning <c>true</c> counts as the gravest reading, an error.</remarks>
    public bool RedirectRequested
    {
        get => ReportedLevel is not null;
        set => ReportedLevel = value ? ExecutionReportLevel.Error : null;
    }

    /// <summary>Whether the flow ended early because the node errored and did not answer <c>ResolveRedirect</c> (status set to -1).</summary>
    public bool EndedWithError { get; set; }

    /// <summary>
    /// How many branches of one fan-out may be in flight at once; <c>null</c> (the default) means no cap.
    /// </summary>
    /// <remarks>
    /// A fan-out starts its branches concurrently, so a wide one — thirty processors, say — starts thirty
    /// pieces of work at once. Set this when the branches are heavy (each one spawning a process, holding a
    /// large buffer) and the machine would rather work through them in waves.
    /// <para>
    /// Not on <see cref="IRuntimeContext"/> on purpose: adding a member to that contract would break every
    /// external implementation, and this is engine policy rather than session state. A custom context simply
    /// gets the uncapped behaviour.
    /// </para>
    /// </remarks>
    [Archive(ArchiveOptions.IgnoreField)]
    public int? MaxParallelBranches { get; set; }

    /// <summary>
    /// The run's two-phase coordinator; <see langword="null"/> (the default) keeps the engine's existing
    /// at-least-once behaviour. Set together with <see cref="TransactionsEnabled"/>.
    /// </summary>
    /// <remarks>
    /// Concrete rather than a member of <see cref="IRuntimeContext"/>: two-phase commits are host policy, and adding
    /// them to the contract would break every external implementation. The node driver reads this through
    /// <see cref="ITransactionHost"/>.
    /// </remarks>
    [Archive(ArchiveOptions.IgnoreField)]
    public ITransactionCoordinator? Transactions { get; set; }

    /// <summary>Whether node drives open transactions; <see langword="false"/> (the default) pushes no ambient scope.</summary>
    [Archive(ArchiveOptions.IgnoreField)]
    public bool TransactionsEnabled { get; set; }

    /// <summary>The transaction of the drive currently running on this session; branch contexts keep their own.</summary>
    [Archive(ArchiveOptions.IgnoreField)]
    public string? CurrentTransactionId { get; set; }

    // 执行器在驱动前写入的节点坐标；分支门面各存一份，主会话只在顺序驱动时用。
    internal DriveTransactionCoordinates? DriveTransactionCoordinates { get; set; }

    DriveTransactionCoordinates? IDriveTransactionCoordinatesHost.DriveTransactionCoordinates
    {
        get => DriveTransactionCoordinates;
        set => DriveTransactionCoordinates = value;
    }

    /// <summary>
    /// The "current re-run target Order" the engine writes at the start of each pass (null on the first pass).
    /// The output collector uses it to tell the two kinds of skipped nodes apart: nodes before the target are the
    /// contract-preserved prefix (Order &lt; that value); nodes after the target not re-driven are stale branches.
    /// </summary>
    public int? ActiveRedirectTarget { get; set; }

    /// <summary>Gets the next execution sequence number (auto-incremented).</summary>
    public int Next() => Interlocked.Increment(ref _sequence);

    /// <inheritdoc />
    public int NextSequence() => Next();

    /// <summary>
    /// Where the run's lines are diverted to, in addition to <see cref="Logs"/>; <c>null</c> (the default) keeps
    /// them in memory only. Set it to a file-backed writer to stop trading memory for history — see
    /// <see cref="ILogWriter"/> for the threading contract.
    /// </summary>
    /// <remarks>
    /// Deliberately not on <see cref="IRuntimeContext"/>: adding a member there would break every external
    /// implementation, and this is host policy rather than session state (a custom context simply keeps the
    /// in-memory behaviour).
    /// </remarks>
    [Archive(ArchiveOptions.IgnoreField)]
    public ILogWriter? LogWriter { get; set; }

    /// <summary>
    /// How many lines <see cref="Logs"/> keeps — the oldest are dropped first. <c>null</c> (the default) keeps
    /// everything; <c>0</c> keeps none while <see cref="LogWriter"/> still receives every line.
    /// </summary>
    /// <remarks>
    /// Pair it with <see cref="LogWriter"/>: the writer is the full-fidelity record, this is the bounded view a
    /// host can leave in memory. Unbounded by default on purpose — the Agent's <c>RunCompiledWorkflow</c> tool
    /// serializes <see cref="Logs"/> into its result, so trimming by default would silently change what the model
    /// is shown.
    /// </remarks>
    [Archive(ArchiveOptions.IgnoreField)]
    public int? MaxRetainedLogs { get; set; }

    // 引擎用它决定要不要为每个节点构造日志参数；与 AppendLog 的快速路径同一条判据。
    internal bool LogsEnabled => LogWriter is not null || MaxRetainedLogs is not 0;

    // ── 可选能力 ─────────────────────────────────────────────────────────────
    // 默认全关，且刻意不放进 IRuntimeContext：给那个契约加成员会破坏每个外部实现（与上面几条策略同理）。
    // 引擎靠转型到具体类取它们 —— 宿主自带 IRuntimeContext 实现时一个也拿不到，与 MaxParallelBranches 同样的取舍。

    /// <summary>Where the run pauses between nodes; <c>null</c> (the default) means it never pauses.</summary>
    /// <seealso cref="IExecutionGate"/>
    [Archive(ArchiveOptions.IgnoreField)]
    public IExecutionGate? ExecutionGate { get; set; }

    /// <summary>Watches what the run does; <c>null</c> (the default) observes nothing.</summary>
    /// <seealso cref="IExecutionObserver"/>
    [Archive(ArchiveOptions.IgnoreField)]
    public IExecutionObserver? Observer { get; set; }

    /// <summary>Decides whether a node that threw gets another go; <c>null</c> (the default) means it does not.</summary>
    /// <seealso cref="INodeRetryPolicy"/>
    [Archive(ArchiveOptions.IgnoreField)]
    public INodeRetryPolicy? RetryPolicy { get; set; }

    /// <summary>Receives every failure as a record; <c>null</c> (the default) leaves them as log lines only.</summary>
    /// <seealso cref="IExecutionErrorSink"/>
    [Archive(ArchiveOptions.IgnoreField)]
    public IExecutionErrorSink? ErrorSink { get; set; }

    /// <summary>
    /// Asked where to go when a node reports an error but does not answer <c>ResolveRedirect</c>;
    /// <c>null</c> (the default) lets the failure end the flow.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The node's own contract wins.</b> A node answering <c>ResolveRedirect</c> owns the decision,
    /// including declining it by returning <see langword="null"/> — which carries on, exactly as before. The host
    /// is only asked for nodes that have no way to answer.
    /// </para>
    /// <para>
    /// The answer is validated like a node's: it must be an upstream node of the failing one in the compiled graph.
    /// An invalid answer is logged and <b>ends the flow</b>, unlike a node's invalid target which is ignored. A host
    /// that tried to place the run and named something that cannot be a fallback has a bug; carrying on would hide
    /// it and silently drop the error that prompted the question.
    /// </para>
    /// <para>
    /// A policy that throws ends the flow as a redirect-phase failure, the same way a node resolver that throws
    /// does. The run's existing 50-redirect cap still applies.
    /// </para>
    /// </remarks>
    [Archive(ArchiveOptions.IgnoreField)]
    public Func<IRuntimeContext, INodeComponent, INodeComponent?>? HostRedirect { get; set; }

    /// <summary>
    /// Told about the nodes a run that ends badly already drove, most recent first; <c>null</c> (the default) tells
    /// nobody.
    /// </summary>
    /// <seealso cref="IExecutionCompensation"/>
    [Archive(ArchiveOptions.IgnoreField)]
    public IExecutionCompensation? Compensation { get; set; }

    /// <summary>
    /// The run this session belongs to. <c>null</c> (the default) lets <see cref="RuntimeEngine.RunAsync(CompiledGraph, IRuntimeContext, CancellationToken, ExecutionCheckpoint?)"/> assign
    /// a new id, or adopt the checkpoint's id when resuming; a non-empty id must match the checkpoint being resumed.
    /// </summary>
    public string? RunId { get; set; }

    /// <summary>
    /// The stable key of the node most recently driven — <c>RunId:Order</c> — or <c>null</c> before the first drive.
    /// </summary>
    /// <remarks>
    /// The engine remains at-least-once: a retry or a resumed run can drive the same logical node again. A node
    /// that deduplicates its side effects by this key gets exactly-once effects across those drives; one that does
    /// not still runs at least once.
    /// </remarks>
    public string? CurrentIdempotencyKey { get; internal set; }

    private TimeSpan? _runTimeout;
    private TimeSpan? _nodeTimeout;
    private TimeSpan? _compensationTimeout;

    /// <summary>A bound for the whole run, or <see langword="null"/> (the default) for no bound.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative.</exception>
    public TimeSpan? RunTimeout
    {
        get => _runTimeout;
        set
        {
            if (value is { } timeout && timeout < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(value), value, "RunTimeout cannot be negative.");
            _runTimeout = value;
        }
    }

    /// <summary>A fallback bound for every node drive, or <see langword="null"/> (the default).</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative.</exception>
    public TimeSpan? NodeTimeout
    {
        get => _nodeTimeout;
        set
        {
            if (value is { } timeout && timeout < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(value), value, "NodeTimeout cannot be negative.");
            _nodeTimeout = value;
        }
    }

    /// <summary>A per-node bound that takes precedence over <see cref="NodeTimeout"/>, or <see langword="null"/>.</summary>
    [Archive(ArchiveOptions.IgnoreField)]
    public INodeTimeoutPolicy? NodeTimeoutPolicy { get; set; }

    /// <inheritdoc />
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative.</exception>
    public TimeSpan? CompensationTimeout
    {
        get => _compensationTimeout;
        set
        {
            if (value is { } timeout && timeout < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(value), value, "CompensationTimeout cannot be negative.");
            _compensationTimeout = value;
        }
    }

    /// <summary>
    /// Where the run's place is written down after each node succeeds; <c>null</c> (the default) keeps no place.
    /// Pair it with <see cref="RuntimeEngine.RunAsync(CompiledGraph, IRuntimeContext, CancellationToken, ExecutionCheckpoint?)"/>'s <c>resumeFrom</c> to carry a run across a stop.
    /// </summary>
    /// <seealso cref="IExecutionCheckpointStore"/>
    [Archive(ArchiveOptions.IgnoreField)]
    public IExecutionCheckpointStore? CheckpointStore { get; set; }

    private int _checkpointInterval = 1;

    /// <summary>
    /// How many completed nodes may accumulate between checkpoint saves. <c>1</c> (the default) saves after every
    /// node; a larger value bounds the re-drive window to at most this many nodes while cutting full-snapshot
    /// writes by the same factor.
    /// </summary>
    /// <remarks>
    /// A checkpoint is a full snapshot: on a large graph, saving one after every node is quadratic work and, with
    /// a file-backed store such as <c>FileCheckpointStore</c>, one fsync per node. The run still saves at a
    /// fan-out boundary and once at the end, so a completed group or a stopped run is not left unsaved.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than <c>1</c>.</exception>
    public int CheckpointInterval
    {
        get => _checkpointInterval;
        set
        {
            if (value < 1)
                throw new ArgumentOutOfRangeException(nameof(value), value, "CheckpointInterval must be at least 1.");
            _checkpointInterval = value;
        }
    }

    /// <summary>
    /// How the last run ended, as a precise reading of <see cref="Status"/> + <see cref="EndedWithError"/>;
    /// <see cref="RunOutcome.Unknown"/> until a run ends.
    /// </summary>
    public RunOutcome Outcome { get; set; } = RunOutcome.Unknown;

    // 本轮成功驱动的节点及其产物，按驱动序，补偿按它逆序走。
    // 有次序（_outputs 没有），且每个节点只占一条：重定向会重跑，重跑过的节点移到末尾，而不是记两条、补偿两次。
    // 只有 ResetOutputs 清它，绝不按趟清 —— 于是重定向跳过的前缀（第一趟驱动过、之后再不驱动）也仍在这一轮该负责的范围内。
    private readonly List<(INodeComponent Node, object? Output)> _completed = [];

    // 本轮的成功列表（含产物），补偿器按它逆序回调。
    internal IReadOnlyList<(INodeComponent Node, object? Output)> CompletedThisRun
    {
        get { lock (_stateGate) return [.. _completed]; }
    }

    // 检查点节流用：当前完成数（决定保存周期）与登记版本（决定“这份快照是否已经保存过”）。
    // 版本而不是数量：重定向会重驱同一节点，数量可能不变，但产物变了，仍必须保存。
    internal int CompletedCount
    {
        get { lock (_stateGate) return _completed.Count; }
    }

    internal int CompletedVersion { get; private set; }

    internal int LastCheckpointVersion { get; set; }

    // 检查点用：这次运行那张图的「节点 → 键」有序表，RunAsync 开头算一次。形状与键都从它来。
    internal IReadOnlyList<(INodeComponent Node, string Key)>? CheckpointNodes { get; set; }

    // Snapshot 每次保存都要按节点取键；没有索引时 TryKeyOf 线性扫描，整份快照退化成 O(n²)。
    // shape/types 在一次运行里不变，缓存后每份快照共享同一组只读列表。
    internal IReadOnlyDictionary<INodeComponent, string>? CheckpointKeys { get; private set; }
    internal List<string>? CheckpointShape { get; private set; }
    internal List<string>? CheckpointTypes { get; private set; }

    internal void BuildCheckpointIndex(IReadOnlyList<(INodeComponent Node, string Key)> nodes)
    {
        var keys = new Dictionary<INodeComponent, string>(
            nodes.Count, WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        var shape = new List<string>(nodes.Count);
        var types = new List<string>(nodes.Count);
        foreach (var entry in nodes)
        {
            keys[entry.Node] = entry.Key;
            shape.Add(entry.Key);
            types.Add(entry.Node.GetType().Name);
        }

        CheckpointKeys = keys;
        CheckpointShape = shape;
        CheckpointTypes = types;
    }

    // 把当前状态打成一份检查点：本 pass 的产物 + 重定向保留的前缀，外加运行自身的状态（Attempt / 跳过的目标 / 载荷）。
    internal ExecutionCheckpoint Snapshot()
    {
        // 逐节点保存检查点，扇出里两条分支会同时走到这里；枚举必须与 RegisterOutput 互斥。
        lock (_stateGate)
        {
            var keys = CheckpointKeys;
            // 按当前产物数分配，不按整图大小：10 万节点的前几份快照只该有几十个条目。
            var outputs = new Dictionary<string, object?>(_outputs.Count);
            if (keys is not null)
            {
                // 显式取 Key/Value：KeyValuePair 的 Deconstruct 在 netstandard2.0 / net461 上不存在。
                foreach (var pair in _outputs)
                {
                    if (!IsCurrentPassOrPreserved(pair.Key, pair.Value)) continue;
                    if (!keys.TryGetValue(pair.Key, out var key)) continue;
                    outputs[key] = Normalize(pair.Value.Value, keys);
                }
            }

            var checkpoint = new ExecutionCheckpoint
            {
                RunId = RunId,
                Attempt = Attempt,
                ActiveRedirectTarget = ActiveRedirectTarget,
                Data = Normalize(Result, keys),
                Outputs = outputs,
                // shape/types 在一次运行里不变；快照共享它们，调用方按只读使用。
                Shape = CheckpointShape ?? [],
                Types = CheckpointTypes ?? [],
            };

            // 一般执行器在静默点（批次/迭代边界）补齐计划状态；PNFJ 没有这个回调，字段保持默认。
            PlanCheckpointEnricher?.Invoke(checkpoint);
            return checkpoint;
        }
    }

    // 汇合载荷与节点输入都按「节点引用」携带来源 ⇒ 写进检查点前必须换成节点键：引用写不进文件，而序列化会顺着
    // 它把整棵树拖进去（与 CompiledGraphEx 排除 Parent 同一个坑）。运行中的对象不动，只换快照里这一份。
    // NodeInput 变成一份与拓扑无关的字典：声明形状 + 每个到达的来源键 / 边键 / 值 / token 字段。
    internal static object? Normalize(object? value, IReadOnlyDictionary<INodeComponent, string>? keys)
    {
        if (value is not NodeInput input || keys is null) return value;

        var arrivals = new List<object?>(input.Count);
        foreach (var arrival in input.Arrivals)
        {
            arrivals.Add(new Dictionary<string, object?>
            {
                ["source"] = arrival.Source is not null && keys.TryGetValue(arrival.Source, out var sourceKey)
                    ? sourceKey
                    : null,
                ["edgeId"] = arrival.EdgeId,
                ["edgeKey"] = arrival.EdgeKey,
                ["value"] = Normalize(arrival.Value, keys),
                ["tokenId"] = arrival.Token?.TokenId,
                ["rootTokenId"] = arrival.Token?.RootTokenId,
                ["iteration"] = arrival.Iteration,
                ["isBackEdge"] = arrival.IsBackEdge,
            });
        }

        return new Dictionary<string, object?>
        {
            ["isJoin"] = input.IsJoin,
            ["declaredCount"] = input.DeclaredCount,
            ["arrivals"] = arrivals,
        };
    }

    /// <summary>Raised when <see cref="LogWriter"/> throws. The line is still kept in <see cref="Logs"/> and the run
    /// carries on — diagnostics never change what the run does.</summary>
    public event EventHandler<LogWriteFailedEventArgs>? LogWriteFailed;

    // `ObservableCollection<T>` 不是线程安全的，而引擎一边跑、工具一边来读快照。
    // 不加这把锁的话，`Logs` 的读取方（`Enumerable.ToList`）会先读 `Count` 再 `CopyTo`，
    // 中间任何一次 Add / RemoveAt 都会让目标数组不够大，抛
    // "Source array was not long enough ... (Parameter 'sourceArray')" —— 而工具把它包成一次调用失败，
    // 于是「运行结束了」这件事永远报不出来。写与读都必须从这把锁过。
    private readonly object _logsGate = new();

    /// <summary>
    /// A point-in-time copy of <see cref="Logs"/>, safe to enumerate while the run is appending.
    /// </summary>
    /// <remarks>
    /// For anything outside the run's own thread — the run keeps writing while you read, and the live collection
    /// must not be enumerated across that.
    /// </remarks>
    public string[] SnapshotLogs()
    {
        lock (_logsGate) return [.. _logs];
    }

    /// <summary>Appends one line: the writer first (it is the complete record), then the retained view.</summary>
    private void AppendLog(string prefix, string entry)
    {
        // 不保留、也不落盘时，这一行没有任何读者；跳过格式化与集合事件，序号仍前进。
        if (MaxRetainedLogs == 0 && LogWriter is null)
        {
            Next();
            return;
        }

        // 取号与追加必须在同一临界区：并行分支先取号后入队，Logs 的次序会与序号相反。
        // writer 留在锁内是先写完整记录的一部分；它抛异常不能穿出节点帧，所以只记下来、出锁再报。
        string line;
        Exception? writeFailure = null;
        lock (_logsGate)
        {
            line = $"{Next():00}. {prefix}{entry}";
            if (LogWriter is { } writer)
            {
                try { writer.Write(line); }
                catch (Exception ex) { writeFailure = ex; }
            }

            _logs.Add(line);

            if (MaxRetainedLogs is int cap && cap >= 0)
                while (_logs.Count > cap) _logs.RemoveAt(0);
        }

        if (writeFailure is not null)
            LogWriteFailed?.Invoke(this, new LogWriteFailedEventArgs(line, writeFailure));
    }

    /// <summary>Nodes/the engine push a plain log line (with a sequence prefix).</summary>
    public void Log(string entry) => AppendLog(string.Empty, entry);

    /// <inheritdoc />
    public void Error(string message)
    {
        AppendLog("[Error] ", message);
        ReportedLevel = ExecutionReportLevel.Error;
    }

    /// <inheritdoc />
    public void Warn(string message)
    {
        AppendLog("[Warning] ", message);
        ReportedLevel = ExecutionReportLevel.Warning;
    }

    /// <inheritdoc />
    /// <remarks>
    /// The line and the record, in that order: the log is the complete record of the run and must keep it even
    /// when no sink is configured or the sink fails.
    /// </remarks>
    public async Task ErrorAsync(string message)
    {
        Error(message);
        await ReportNodeAsync(CurrentNode, ExecutionReportLevel.Error, message);
    }

    /// <inheritdoc />
    public async Task WarnAsync(string message)
    {
        Warn(message);
        await ReportNodeAsync(CurrentNode, ExecutionReportLevel.Warning, message);
    }

    /// <summary>
    /// The node being driven right now, written by the engine before each drive. A node's own report needs it: a
    /// structured record without the node that made it is not worth handing to a host.
    /// </summary>
    /// <remarks>
    /// The engine writes it on whichever context it is driving with, so a fan-out's branches keep their own — see
    /// <see cref="BranchRuntimeContext.CurrentNode"/>, and the same reason <see cref="Input"/> is branch-local.
    /// </remarks>
    internal INodeComponent? CurrentNode { get; set; }

    // 把节点自己报的这条交给宿主的 sink。node 由调用方给出，不查会话 —— 扇出里门面自带当前节点，
    // 问会话要会被交错的分支互相覆盖。报告不得失败：sink 抛异常只换回一行日志（同 NotifyErrorAsync）。
    // 令牌恒为 None：这是记录而不是可打断的工作，且这条调用发生在节点帧里、拿不到运行令牌。
    internal Task ReportNodeAsync(INodeComponent? node, ExecutionReportLevel level, string message)
    {
        if (ErrorSink is not { } sink) return Task.CompletedTask;
        var order = TryGetCompileInfo(node, out var info) ? info!.Order : -1;
        var record = new ExecutionError(ExecutionFailurePhase.Node, node, message, null, Attempt, order, level);

        // 节点体可能在池线程上报错；sink 属于宿主，记录必须回捕获的上下文。
        return ThreadPoolScheduler.DispatchIfOffloaded(() => WriteNodeReportAsync(sink, record));
    }

    private async Task WriteNodeReportAsync(IExecutionErrorSink sink, ExecutionError record)
    {
        try
        {
            await sink.OnErrorAsync(record, CancellationToken.None);
        }
        catch (Exception ex)
        {
            AppendLog("[ErrorSink] ", $"the report was not recorded: {ex.Message}");
        }
    }

    /// <summary>Writes a shared variable (ignored when the key is empty).</summary>
    public void Set(string key, object? value)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_stateGate) _variables[key] = value;
    }

    /// <summary>Reads a shared variable.</summary>
    public bool TryGet(string key, out object? value)
    {
        lock (_stateGate) return _variables.TryGetValue(key, out value);
    }

    /// <summary>Registers the node's output for this run (written by the engine after a drive — a failed drive registers <see langword="null"/>), stamped with the current pass.</summary>
    public void RegisterOutput(INodeComponent node, object? value)
    {
        if (node is null) return;

        lock (_stateGate)
        {
            // _outputs 的成员关系就是「这次运行已经登记过」：恢复铺设的前缀也在里面，重驱它会多一次扫描，
            // 但那只发生在恢复/重定向/重试，不是每节点路径。首次登记仍然 O(1)。
            var alreadyCompleted = _outputs.ContainsKey(node);
            _outputs[node] = (Attempt, value);

            // 登记即「这个节点本轮驱动过」，补偿走的就是这个信号；失败的驱动同样在这里登记 null。
            // 放在这里而不是引擎的调用点上，是因为这个方法本身就是驱动完毕的信号。重跑把它移到末尾：一轮结束时
            // 立着的效果，是这个节点最近一次驱动留下的那个。
            if (!alreadyCompleted)
            {
                _completed.Add((node, value));
            }
            else
            {
                _completed.RemoveAll(entry => ReferenceEquals(entry.Node, node));
                _completed.Add((node, value));
            }

            CompletedVersion++;
        }
    }

    /// <summary>
    /// Clears the output registry (once at the start of each RunAsync; redirect re-runs do not clear it → stale
    /// outputs are filtered by pass stamp, and <see cref="CompletedThisRun"/> keeps every node the run drove).
    /// </summary>
    public void ResetOutputs()
    {
        lock (_stateGate)
        {
            _outputs.Clear();
            _completed.Clear();
            CompletedVersion = 0;
            LastCheckpointVersion = 0;
        }
    }

    // 重定向那一趟会跳过目标之前的节点，但它们的产物仍是这一趟的输入。按驱动顺序把这些产物补回链式载荷，
    // 目标才拿得到与上一趟相同的输入；这里刻意不套「本趟 / 保留前缀」的过滤 —— 要取的正是上一趟的条目。
    internal bool TryGetRegisteredOutput(INodeComponent node, out object? value)
    {
        lock (_stateGate)
        {
            if (_outputs.TryGetValue(node, out var entry))
            {
                value = entry.Value;
                return true;
            }

            value = null;
            return false;
        }
    }

    /// <summary>
    /// Collects the outputs of a group of input nodes into a read-only dictionary; unregistered nodes are absent
    /// (TryGetValue returns false).
    /// Filter rule: only keep outputs "actually run this pass" (pass stamp == current Attempt) or the contract-preserved
    /// prefix before the redirect target (source Order &lt; ActiveRedirectTarget; the resume contract assumes its result
    /// did not change). Capacity is pre-sized by the input-source count, zero reallocations.
    /// </summary>
    public IReadOnlyDictionary<INodeComponent, object?> CollectGroupedInputs(
        IEnumerable<INodeComponent> inputNodes)
    {
        var capacity = inputNodes is IReadOnlyCollection<INodeComponent> rc ? rc.Count : 0;
        var result = new Dictionary<INodeComponent, object?>(capacity,
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        lock (_stateGate)
        {
            if (inputNodes is not null)
            {
                foreach (var n in inputNodes)
                    if (n is not null && _outputs.TryGetValue(n, out var entry) && IsCurrentPassOrPreserved(n, entry))
                        result[n] = entry.Value;
            }
        }
        return new ReadOnlyDictionary<INodeComponent, object?>(result);
    }

    /// <summary>
    /// Whether a source's output is still considered valid: it was just registered this pass (pass stamp == Attempt),
    /// or the source is before the redirect target and belongs to the contract-preserved prefix (skipped without
    /// re-driving, but its result did not change).
    /// </summary>
    private bool IsCurrentPassOrPreserved(INodeComponent source, (int Attempt, object? Value) entry)
        => entry.Attempt == Attempt
           || (ActiveRedirectTarget is int t
               && TryGetCompileInfo(source, out var info) && info!.Order < t);

    // The engine resolves these through the runtime services/state interfaces; explicit implementations keep
    // the concrete public surface unchanged.
    bool IRuntimeServices.LogsEnabled => LogsEnabled;

    string? IRuntimeState.CurrentIdempotencyKey
    {
        set => CurrentIdempotencyKey = value;
    }

    IReadOnlyDictionary<INodeComponent, NodeCompileInfo>? IRuntimeState.CompileBindings
    {
        get => CompileBindings;
        set => CompileBindings = value;
    }

    INodeComponent? IRuntimeState.CurrentNode
    {
        get => CurrentNode;
        set => CurrentNode = value;
    }

    ExecutionReportLevel? IRuntimeState.ReportedLevel
    {
        get => ReportedLevel;
        set => ReportedLevel = value;
    }

    IReadOnlyList<(INodeComponent Node, object? Output)> IRuntimeState.CompletedThisRun => CompletedThisRun;

    // 执行实现覆盖走 IRuntimeExecutionHost；公开属性保持不变，引擎不再转型具体会话。
    INodeDriver? IRuntimeExecutionHost.NodeDriver => NodeDriver;

    IPlanExecutor? IRuntimeExecutionHost.PlanExecutor => PlanExecutor;

    TokenGraphOptions? IRuntimeExecutionHost.TokenOptions => TokenOptions;

    IEngineSignalPort? IRuntimeExecutionHost.SignalPort => SignalPort;

    IEngineSignalPublisher? IRuntimeExecutionHost.SignalPublisher => SignalPublisher;

    IReadOnlyList<IPipelineObservationSink>? IRuntimeExecutionHost.ObservationSinks => ObservationSinks;

    int IRuntimeState.CompletedCount => CompletedCount;

    int IRuntimeState.CompletedVersion => CompletedVersion;

    int IRuntimeState.LastCheckpointVersion
    {
        get => LastCheckpointVersion;
        set => LastCheckpointVersion = value;
    }

    IReadOnlyList<(INodeComponent Node, string Key)>? IRuntimeState.CheckpointNodes
    {
        get => CheckpointNodes;
        set => CheckpointNodes = value;
    }

    void IRuntimeState.BuildCheckpointIndex(IReadOnlyList<(INodeComponent Node, string Key)> nodes)
        => BuildCheckpointIndex(nodes);

    ExecutionCheckpoint IRuntimeState.Snapshot() => Snapshot();

    bool IRuntimeState.TryGetRegisteredOutput(INodeComponent node, out object? value)
        => TryGetRegisteredOutput(node, out value);

    Task IRuntimeState.ReportNodeAsync(INodeComponent? node, ExecutionReportLevel level, string message)
        => ReportNodeAsync(node, level, message);

    // ── IPlanRuntimeState: plan-specific views, forwarded to the executor ──
    private static readonly ITokenBag EmptyTokenBag = new PlanTokenBag();
    private static readonly IReadOnlyDictionary<int, int> EmptyLoopIterations =
        new ReadOnlyDictionary<int, int>(new Dictionary<int, int>());

    IExecutionPlan IPlanRuntimeState.Plan
        => PlanState?.Plan
           ?? throw new InvalidOperationException("No general execution plan is active on this session.");

    ITokenBag IPlanRuntimeState.Tokens => PlanState?.Tokens ?? EmptyTokenBag;

    IReadOnlyDictionary<int, int> IPlanRuntimeState.LoopIterations
        => PlanState?.LoopIterations ?? EmptyLoopIterations;

    NodeActivationState IPlanRuntimeState.GetNodeState(INodeComponent node)
        => PlanState?.GetNodeState(node) ?? NodeActivationState.Inactive;
}
