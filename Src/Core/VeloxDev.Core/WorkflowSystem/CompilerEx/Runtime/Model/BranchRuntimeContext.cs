using System.Collections.ObjectModel;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// One parallel branch's view of a run session.
/// <para>
/// A fan-out's branches run concurrently, so the state a branch writes between an await and the node that reads
/// it back must not be shared with its siblings. It cannot be made flow-local either: a node calls
/// <see cref="Error"/> deep inside its own frame and the engine reads that flag several frames further up, and
/// an <see cref="System.Threading.AsyncLocal{T}"/> write does not travel back out to the caller — the first
/// attempt at this change failed exactly there, and the engine's existing redirect/prefix tests caught it.
/// </para>
/// <para>
/// So each branch gets its own object instead. It owns the node input, the current payload, the redirect request and
/// the progress position; identity, the log, the output registry and the shared variables are forwarded to the
/// session the host created. Progress is aggregated at the group boundary, so a sibling cannot overwrite what the
/// session shows.
/// Forwarding the log rather than buffering it is deliberate: the run's lines must read in the order they
/// happened, interleaved branches included, so that a file-backed <see cref="ILogWriter"/> and
/// <see cref="IRunLog.Logs"/> tell exactly the same story. That is also what keeps the host's single
/// session meaningful (the UI still binds one session) and keeps join points aggregating one registry.
/// </para>
/// <para>
/// Only nodes inside a fan-out see this type, and always as <see cref="IRuntimeContext"/>; a linear chain still
/// injects the host's session object itself, which is what
/// <c>EntrySemanticsTests.OneRunSession_IsInjectedAsTheSameInstance_ToEveryNode</c> pins.
/// </para>
/// </summary>
internal sealed class BranchRuntimeContext(IRuntimeContext session) : IRuntimeContext, IInputSettable,
    IIdempotentTaskContext, IRuntimeServices, IRuntimeState, IRuntimePayloadHost, IBranchExecutionScope,
    IRunServiceHost, ITransactionHost, IDriveTransactionCoordinatesHost
{
    private readonly IRuntimeContext _session = session;

    private IRuntimeServices? Services => _session as IRuntimeServices;
    private IRuntimeState? State => _session as IRuntimeState;

    IWorkflowServiceProvider? IRunServiceHost.Services => (_session as IRunServiceHost)?.Services;

    // 进度是分支私有的：扇出时每个分支都在推进自己的位置，写回共享会话只会让 UI 读到 last-writer-wins。
    // 批结束由执行器汇总 TargetReached / EndedWithError；Status 由会话自己维护。
    private int _nodeIndex = session.NodeIndex;
    private object? _branchKey = session.BranchKey;
    private string _status = session.Status;
    private int _currentOrder = session.CurrentOrder;
    private bool _targetReached = session.TargetReached;
    private bool _endedWithError = session.EndedWithError;

    /// <summary>
    /// The session this branch belongs to. The engine reads it so a capability configured on the session — the
    /// pause gate, the observer, the retry policy, the error sink, the compensator — keeps working <i>inside</i> a
    /// fan-out: this facade forwards <see cref="IRuntimeServices"/> and <see cref="IRuntimeState"/>
    /// to that session, so the engine never has to cast to a concrete type.
    /// </summary>
    internal IRuntimeContext Session => _session;

    /// <summary>Always false: only the compile phase is true. Not forwarded — it is a constant.</summary>
    public bool IsCompilePhase => false;

    // ── Private to the branch ────────────────────────────────────────────────
    // These are the four a sibling could otherwise overwrite between our await and our node's read.

    /// <inheritdoc />
    public NodeInput Input { get; set; }

    /// <inheritdoc />
    public object? Value => null;

    /// <summary>The branch's current payload, threaded by the engine within this branch.</summary>
    public object? Result { get; set; }

    /// <summary>The value this branch started from (the fan-out source's output).</summary>
    public object? Seed { get; set; }

    // 这次驱动报了什么级别。分支私有，与 Input / Result / RedirectRequested 同理：两个分支交错时报的级别不是同一个。
    internal ExecutionReportLevel? ReportedLevel { get; set; }

    /// <inheritdoc />
    public bool RedirectRequested
    {
        get => ReportedLevel is not null;
        set => ReportedLevel = value ? ExecutionReportLevel.Error : null;
    }

    /// <inheritdoc />
    public int? PendingRedirectTarget { get; set; }

    /// <inheritdoc />
    /// <remarks>
    /// Forwarded to the session, not buffered per branch: the run's lines must read in the order they actually
    /// happened — interleaved branches included — so that a file-backed <see cref="ILogWriter"/> and
    /// <see cref="IRunLog.Logs"/> tell exactly the same story.
    /// </remarks>
    public ObservableCollection<string> Logs
    {
        get => _session.Logs;
        set => _session.Logs = value;
    }

    // ── Forwarded to the session ─────────────────────────────────────────────

    /// <inheritdoc />
    public System.Guid Uid { get => _session.Uid; set => _session.Uid = value; }

    /// <inheritdoc />
    public int Sequence { get => _session.Sequence; set => _session.Sequence = value; }

    /// <inheritdoc />
    public int NodeIndex { get => _nodeIndex; set => _nodeIndex = value; }

    /// <inheritdoc />
    public object? BranchKey { get => _branchKey; set => _branchKey = value; }

    /// <inheritdoc />
    public int Attempt { get => _session.Attempt; set => _session.Attempt = value; }

    /// <inheritdoc />
    public bool IsRunning { get => _session.IsRunning; set => _session.IsRunning = value; }

    /// <inheritdoc />
    public string Status { get => _status; set => _status = value; }

    /// <inheritdoc />
    public int CurrentOrder { get => _currentOrder; set => _currentOrder = value; }

    /// <summary>The stable key of the node this branch most recently drove; branch-local because branches interleave.</summary>
    public string? CurrentIdempotencyKey { get; internal set; }

    /// <summary>The transaction of this branch's current drive; branch-local because branches interleave.</summary>
    public string? CurrentTransactionId { get; set; }

    // 分支私有的节点坐标：执行器在启动这一支的驱动前置入，交错时不会被兄弟分支覆盖。
    internal DriveTransactionCoordinates? DriveTransactionCoordinates { get; set; }

    DriveTransactionCoordinates? IDriveTransactionCoordinatesHost.DriveTransactionCoordinates
    {
        get => DriveTransactionCoordinates;
        set => DriveTransactionCoordinates = value;
    }

    // 协调器与开关属于整个运行，只有「当前事务 id」是分支私有的。
    ITransactionCoordinator? ITransactionHost.Transactions => (_session as ITransactionHost)?.Transactions;

    bool ITransactionHost.TransactionsEnabled => (_session as ITransactionHost)?.TransactionsEnabled ?? false;

    /// <inheritdoc />
    public INodeComponent? Target { get => _session.Target; set => _session.Target = value; }

    /// <inheritdoc />
    public bool TargetReached { get => _targetReached; set => _targetReached = value; }

    /// <inheritdoc />
    public bool EndedWithError { get => _endedWithError; set => _endedWithError = value; }

    /// <inheritdoc />
    public int? ActiveRedirectTarget { get => _session.ActiveRedirectTarget; set => _session.ActiveRedirectTarget = value; }

    /// <inheritdoc />
    public ISlotComponent? Sender => _session.Sender;

    /// <inheritdoc />
    public ISlotComponent? Receiver => _session.Receiver;

    private int _localSequence;

    /// <summary>
    /// Sequence numbers stay globally unique across branches, so they come from the session.
    /// <para>
    /// Via a cast because <c>Next()</c> — the <c>Interlocked</c> increment — lives on the concrete
    /// <see cref="RuntimeContext"/> and not on the contract; the interface only exposes the <c>Sequence</c>
    /// property, whose read-modify-write two branches could interleave. A session of some other implementation
    /// falls back to a local counter, which costs uniqueness across branches but never duplicates a number.
    /// </para>
    /// </summary>
    public int Next()
        => _session is IRuntimeState state
            ? state.NextSequence()
            : System.Threading.Interlocked.Increment(ref _localSequence);

    /// <inheritdoc />
    public int NextSequence() => Next();

    /// <inheritdoc />
    public void Log(string entry) => _session.Log(entry);

    /// <inheritdoc />
    /// <remarks>
    /// The line goes through the session — one formatting rule, one sequence counter, one writer — but the
    /// redirect request stays on this branch, so a sibling never sees it.
    /// </remarks>
    public void Error(string message)
    {
        _session.Log($"[Error] {message}");
        ReportedLevel = ExecutionReportLevel.Error;
    }

    /// <inheritdoc />
    public void Warn(string message)
    {
        _session.Log($"[Warning] {message}");
        ReportedLevel = ExecutionReportLevel.Warning;
    }

    /// <summary>The node being driven in this branch right now — this branch's own, so siblings cannot overwrite it.</summary>
    internal INodeComponent? CurrentNode { get; set; }

    /// <inheritdoc />
    public Task ErrorAsync(string message) => ReportAsync(ExecutionReportLevel.Error, message);

    /// <inheritdoc />
    public Task WarnAsync(string message) => ReportAsync(ExecutionReportLevel.Warning, message);

    /// <remarks>
    /// The record is built on the session (one sink, one counter) with <b>this</b> branch's node handed over: the
    /// session's own <c>CurrentNode</c> belongs to whichever branch was driven last. A session that is not the
    /// concrete type has no sink to reach — the line is still written, which is all a custom context ever gets.
    /// </remarks>
    private Task ReportAsync(ExecutionReportLevel level, string message)
    {
        if (level == ExecutionReportLevel.Warning) Warn(message);
        else Error(message);

        return State?.ReportNodeAsync(CurrentNode, level, message) ?? Task.CompletedTask;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Shared, not private: these are the run's blackboard, documented as readable and writable by nodes, the
    /// engine and the UI alike. Two branches writing the same key concurrently is a race the graph author owns.
    /// </remarks>
    public void Set(string key, object? value) => _session.Set(key, value);

    /// <inheritdoc />
    public bool TryGet(string key, out object? value) => _session.TryGet(key, out value);

    /// <inheritdoc />
    /// <remarks>
    /// Shared: the registry is keyed by source node, each branch touches distinct nodes, and the join point runs
    /// after the whole group — so one registry serves both, and the session serialises it under its own gate.
    /// </remarks>
    public void RegisterOutput(INodeComponent node, object? value) => _session.RegisterOutput(node, value);

    /// <inheritdoc />
    public void ResetOutputs() => _session.ResetOutputs();

    /// <inheritdoc />
    public IReadOnlyDictionary<INodeComponent, object?> CollectGroupedInputs(
        System.Collections.Generic.IEnumerable<INodeComponent> inputNodes)
        => _session.CollectGroupedInputs(inputNodes);

    // ── Optional engine interfaces: forward everything except the branch-local report/node state ─────────────
    private IReadOnlyDictionary<INodeComponent, NodeCompileInfo>? _compileBindings;
    private int _lastCheckpointVersion;
    private IReadOnlyList<(INodeComponent Node, string Key)>? _checkpointNodes;

    public string? RunId
    {
        get => _session.RunId;
        set => _session.RunId = value;
    }

    public RunOutcome Outcome
    {
        get => _session.Outcome;
        set => _session.Outcome = value;
    }

    bool IRuntimeServices.LogsEnabled => Services?.LogsEnabled ?? true;
    IExecutionGate? IRuntimeServices.ExecutionGate => Services?.ExecutionGate;
    IExecutionObserver? IRuntimeServices.Observer => Services?.Observer;
    INodeRetryPolicy? IRuntimeServices.RetryPolicy => Services?.RetryPolicy;
    IExecutionErrorSink? IRuntimeServices.ErrorSink => Services?.ErrorSink;
    IExecutionCompensation? IRuntimeServices.Compensation => Services?.Compensation;
    IExecutionCheckpointStore? IRuntimeServices.CheckpointStore => Services?.CheckpointStore;
    int? IRuntimeServices.MaxParallelBranches => Services?.MaxParallelBranches;
    IJoinPolicy? IRuntimeServices.JoinPolicy => Services?.JoinPolicy;
    ILoopPolicy? IRuntimeServices.LoopPolicy => Services?.LoopPolicy;
    TimeSpan? IRuntimeServices.CompensationTimeout => Services?.CompensationTimeout;
    Func<IRuntimeContext, INodeComponent, INodeComponent?>? IRuntimeServices.HostRedirect => Services?.HostRedirect;
    TimeSpan? IRuntimeServices.RunTimeout => Services?.RunTimeout;
    TimeSpan? IRuntimeServices.NodeTimeout => Services?.NodeTimeout;
    INodeTimeoutPolicy? IRuntimeServices.NodeTimeoutPolicy => Services?.NodeTimeoutPolicy;

    string? IRuntimeState.CurrentIdempotencyKey
    {
        set => CurrentIdempotencyKey = value;
    }

    IReadOnlyDictionary<INodeComponent, NodeCompileInfo>? IRuntimeState.CompileBindings
    {
        get => State?.CompileBindings ?? _compileBindings;
        set
        {
            if (State is { } state) state.CompileBindings = value;
            else _compileBindings = value;
        }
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

    IReadOnlyList<(INodeComponent Node, object? Output)> IRuntimeState.CompletedThisRun
        => State?.CompletedThisRun ?? [];

    int IRuntimeState.CompletedCount => State?.CompletedCount ?? 0;
    int IRuntimeState.CompletedVersion => State?.CompletedVersion ?? 0;

    int IRuntimeState.LastCheckpointVersion
    {
        get => State?.LastCheckpointVersion ?? _lastCheckpointVersion;
        set
        {
            if (State is { } state) state.LastCheckpointVersion = value;
            else _lastCheckpointVersion = value;
        }
    }

    int IRuntimeState.CheckpointInterval => State?.CheckpointInterval ?? 1;

    IReadOnlyList<(INodeComponent Node, string Key)>? IRuntimeState.CheckpointNodes
    {
        get => State?.CheckpointNodes ?? _checkpointNodes;
        set
        {
            if (State is { } state) state.CheckpointNodes = value;
            else _checkpointNodes = value;
        }
    }

    void IRuntimeState.BuildCheckpointIndex(IReadOnlyList<(INodeComponent Node, string Key)> nodes)
        => State?.BuildCheckpointIndex(nodes);

    ExecutionCheckpoint IRuntimeState.Snapshot()
        => State?.Snapshot() ?? new ExecutionCheckpoint();

    bool IRuntimeState.TryGetRegisteredOutput(INodeComponent node, out object? value)
    {
        if (State is { } state) return state.TryGetRegisteredOutput(node, out value);
        value = null;
        return false;
    }

    Task IRuntimeState.ReportNodeAsync(INodeComponent? node, ExecutionReportLevel level, string message)
        => State?.ReportNodeAsync(node, level, message) ?? Task.CompletedTask;
}
