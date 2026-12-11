using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// Drives a general <see cref="IExecutionPlan"/>: deterministic parallel DAG scheduling, per-edge token buffers,
/// joins, nested loop regions, redirect and checkpoint v3.
/// </summary>
/// <remarks>
/// <para>
/// <b>Linear fast path.</b> A plan that is one acyclic single-incoming chain is driven node by node in
/// <see cref="EngineNode.Order"/> without the ready-queue scan. Any non-linear event — a redirect that resets the
/// suffix, or a missing predecessor arrival — hands the rest to the general scheduler, so the observable behavior is
/// the same as driving the plan through the scheduler from the start.
/// </para>
/// <para>
/// <b>Sequential scheduler, parallel batch.</b> Readiness is evaluated in one scheduling round; ready nodes are
/// ordered by <c>(Order, Epoch, Sequence)</c> and driven in batches capped by
/// <see cref="IRuntimeServices.MaxParallelBranches"/>. By default branches are interleaved async operations on the
/// host's synchronization context; under <c>ExecutionThreading.ThreadPool</c> the node driver dispatches them to the
/// thread pool. Results are applied in launch order, so the final output registry and the session's
/// <see cref="ITaskContext.Input"/> / <c>Result</c> are reproducible either way.
/// </para>
/// <para>
/// <b>Input invariant.</b> A node with no incoming edges, or a loop header seeded before its first arrival, receives
/// a single-arrival entry input built from the run seed. A node with declared incoming edges receives a
/// <see cref="NodeInput"/> join built from the edge buffers; its shape follows the declared count, never the active
/// count. The node driver is always <see cref="DefaultNodeDriver"/>; this type only builds the input view and the
/// surrounding scheduling.
/// </para>
/// <para>
/// <b>Nested loops.</b> Each <see cref="LoopRegion"/> is driven by its own frame on <c>RunRegionAsync</c>. A
/// node is driven only by its innermost region frame; child regions are entered from the enclosing iteration when
/// their entry edges deliver. A back edge feeds only its owning region's next iteration, and a first iteration
/// ignores back-edge inputs that have not arrived so an entry edge can start the loop. Nested counters therefore
/// stay independent: resetting an outer iteration resets the whole subtree below it, and no ancestor frame resets.
/// </para>
/// <para>
/// <b>Redirect.</b> Acyclic plans accept a target that dominates the failing node and reset exactly the dominated
/// suffix. A cyclic plan accepts a target whose region is the failing node's innermost region or an ancestor of it,
/// maps it to that region's header and restarts the region subtree from iteration zero; sibling, descendant and
/// out-of-loop targets are rejected with <c>RedirectUnsupported</c>. A target and failing node both outside every
/// loop still take the acyclic dominator rule over the forward skeleton. The 50-redirect cap is shared with PNFJ,
/// and each accepted redirect increments <see cref="ITaskContext.Attempt"/>, the pass epoch.
/// </para>
/// <para>
/// <b>Exactly-once resume (state level).</b> Every drive is recorded under
/// <c>(NodeKey, RegionPath, Iteration, PassEpoch)</c>. On resume a restored <c>Completed</c> or <c>Skipped</c>
/// record is not driven again: a completed node's saved output is republished only when it had not reached its
/// outgoing edges, and a skipped node's outgoing edges are marked dead again so downstream joins still advance. A
/// <c>Pending</c> record is driven again, so the boundary is at-least-once for work that stopped before its
/// checkpoint. External side effects are not made exactly-once by this: a node must deduplicate them with the
/// idempotency key, which carries the same iteration and pass epoch.
/// </para>
/// </remarks>
public sealed class GeneralGraphExecutor : IPlanExecutor, IRunOptionsAware
{
    private const int MaxRedirects = 50;

    private static readonly IReadOnlyList<int> NoEdges = Array.Empty<int>();
    private static readonly IComparer<ReadyItem> ReadyComparer = Comparer<ReadyItem>.Create(CompareReady);

    private readonly INodeDriver? _explicitDriver;

    private WorkflowRunOptions? _runOptions;

    /// <inheritdoc />
    public WorkflowRunOptions? RunOptions
    {
        get => _runOptions;
        set => _runOptions = value;
    }

    // 纯链快路径：无区域、单入单出、无条件/回边/运行期校验时按 Order 直接逐节点驱动，
    // 省掉每轮全图扫描与汇合分配。UseFastPath 只给测试对比完整调度器。
    private ChainPlan? _chain;
    internal bool UseFastPath { get; set; } = true;
    internal bool IsFastPathEligible => _chain is not null;

    private IRuntimeContext _context = null!;
    private RuntimeContext? _runtime;
    private IRuntimeServices? _services;
    private IRuntimeState? _state;
    private INodeDriver _driver = DefaultNodeDriver.Instance;

    // 调度只读不可变的 EngineGraph；组件只在驱动与信号处按 id 查一次表。
    private EngineGraph _engine = null!;
    private EngineComponentTable _table = null!;
    private NodeActivationState[] _states = null!;
    private EdgeBuffer[] _buffers = null!;
    private RegionRunState[] _regionStates = null!;
    private Dictionary<int, RegionRunState> _regionsById = null!;
    private Dictionary<int, EntryRunState> _entriesById = null!;
    private Dictionary<int, EntryRunState> _backEdgeEntryById = null!;
    private Dictionary<int, List<RegionRunState>> _childRegions = null!;
    private List<RegionRunState> _topRegions = null!;
    private int[] _driveCounts = null!;

    // 按节点执行记录：键是 (NodeKey, RegionPath, Iteration, PassEpoch)。恢复时 Completed/Skipped 不再重驱，
    // Pending/Failed 照常重驱；每轮循环开始与区域重开时把过期轮次的记录剪掉，检查点只留当前轮。
    private Dictionary<string, NodeExecutionRecord> _executions = null!;

    // 还立着的节点效果与补偿器。只有存在补偿器的 Completed/Failed 驱动会登记；重定向重置前与运行失败/取消后按逆序补偿。
    private CompensationLedger _ledger = null!;

    private PlanRuntimeStateView _view = null!;
    private TokenGraphOptions _tokenOptions = new();

    private long _nextTokenId;
    private long _readySequence;
    private int _totalSteps;
    private int _redirects;
    private object? _seed;
    private bool _redirectPending;
    private string? _limitFailure;

    // 接受区域重定向时记下的目标区域：区域栈里的每一帧据此判断「重开自己」还是「把控制权交还祖先」。
    private RegionRunState? _restartRegion;

    // 最近一次区域重定向的目标路径键，写进检查点让恢复知道哪个区域被重开过。
    private string? _redirectRegionPath;

    // 任意跨区域重定向的两处过程信号：Downward 只把子区域重开、当前轮次继续；
    // 失败节点不在重置范围内（Into/Acyclic 目标在它下游）时把它记成终态，避免整轮等它重驱。
    private bool _continueRegionAfterRedirect;
    private bool _redirectFailingSkipped;
    private bool _coarseRedirectWarned;

    // 活动区域框架：外层在前，当前帧在末尾。离开所有活动区域的产物先落在第 0 帧的 ExternalOutputs。
    private readonly List<RegionRunState> _regionStack = [];

    /// <summary>Creates the executor with the default node driver.</summary>
    public GeneralGraphExecutor()
    {
    }

    /// <summary>Creates the executor bound to a specific node driver.</summary>
    /// <param name="driver">
    /// The driver to use; <see langword="null"/> falls back to the run context's driver and then
    /// <see cref="DefaultNodeDriver.Instance"/>.
    /// </param>
    public GeneralGraphExecutor(INodeDriver? driver) => _explicitDriver = driver;

    /// <inheritdoc />
    public async Task<RunOutcome> ExecuteAsync(
        IExecutionPlan plan,
        IRuntimeContext context,
        CancellationToken ct,
        ExecutionCheckpoint? resumeFrom = null)
    {
        if (plan is null || context is null) return RunOutcome.Unknown;
        Setup(plan, context);

        if (resumeFrom is not null) Restore(resumeFrom);

        try
        {
            if (_chain is { } chain)
            {
                if (await RunChainAsync(chain, ct).ConfigureAwait(false) == ChainOutcome.Fallback)
                {
                    // 重定向已把后缀复位成非纯链状态：剩下的交给完整调度器，语义与一直走完整路径相同。
                    await RunSchedulerAsync(ct).ConfigureAwait(false);
                }
            }
            else
            {
                await RunSchedulerAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 运行令牌已经取消；补偿必须用新令牌，否则清理永远不会发生。
            await FlushCompensationAsync(CompensationScope.RunCancelled, CancellationToken.None).ConfigureAwait(false);
            await SavePostCompensationCheckpointAsync(CancellationToken.None).ConfigureAwait(false);
            throw;   // the facade distinguishes cancellation from timeout
        }

        if (_context.EndedWithError)
        {
            await FlushCompensationAsync(CompensationScope.RunFailure, CancellationToken.None).ConfigureAwait(false);
            await SavePostCompensationCheckpointAsync(CancellationToken.None).ConfigureAwait(false);
        }

        return _context.EndedWithError ? RunOutcome.Failed : RunOutcome.Completed;
    }

    // ── 初始化 / 恢复 ──────────────────────────────────────────────────────

    private void Setup(IExecutionPlan plan, IRuntimeContext context)
    {
        _context = context;
        var host = context as IRuntimeExecutionHost;
        _runtime = context as RuntimeContext;
        _services = context as IRuntimeServices;
        _state = context as IRuntimeState;
        _driver = _explicitDriver ?? host?.NodeDriver ?? DefaultNodeDriver.Instance;
        _tokenOptions = host?.TokenOptions ?? new TokenGraphOptions();

        // 计划带引擎图就复用；外部计划当场构建一次。之后调度只读 _engine / _table。
        _engine = plan is IEngineGraphPlan enginePlan ? enginePlan.EngineGraph : EngineGraphCompiler.Build(plan);
        _table = EngineComponentTable.Create(_engine, plan);
        _chain = UseFastPath ? BuildChainPlan() : null;

        _states = new NodeActivationState[_engine.NodeCount];
        _buffers = new EdgeBuffer[_table.EdgeCapacity];
        for (var i = 0; i < _buffers.Length; i++) _buffers[i] = new EdgeBuffer();
        _regionStates = new RegionRunState[_table.RegionCapacity];
        _driveCounts = new int[_engine.NodeCount];
        _executions = new Dictionary<string, NodeExecutionRecord>(StringComparer.Ordinal);
        _ledger = new CompensationLedger();

        BuildRegionStates();

        _view = new PlanRuntimeStateView(plan, _table, _states);
        _seed = RuntimeEngine.SeedOf(context);

        _regionStack.Clear();

        if (_runtime is not null)
        {
            _runtime.PlanState = _view;
            _runtime.PlanCheckpointEnricher = EnrichCheckpoint;
            _runtime.SuppressNodeCheckpoint = true;
        }
    }

    private void BuildRegionStates()
    {
        _regionsById = new Dictionary<int, RegionRunState>(_engine.RegionCount);
        _entriesById = new Dictionary<int, EntryRunState>();
        _backEdgeEntryById = new Dictionary<int, EntryRunState>();
        _childRegions = new Dictionary<int, List<RegionRunState>>();

        foreach (var region in _engine.Regions)
        {
            var pathKey = region.Id < _table.RegionPathKeys.Length
                ? _table.RegionPathKeys[region.Id] ?? region.Id.ToString()
                : region.Id.ToString();
            var state = new RegionRunState(region, pathKey);
            _regionStates[region.Id] = state;
            _regionsById[region.Id] = state;

            // 多入口 / 环簇：每个 entry 一条 regionPath@entryHeaderKey 的检查点路径。
            if (region.Kind != LoopRegionKind.Natural)
            {
                foreach (var entry in region.Entries)
                {
                    var entryKey = entry.Id < _table.EntryPathKeys.Length && _table.EntryPathKeys[entry.Id] is { } key
                        ? key
                        : pathKey;
                    var bodySet = entry.Id < _table.EntryBodySets.Length && _table.EntryBodySets[entry.Id] is { } set
                        ? set
                        : new HashSet<int>(entry.Body);
                    var loopView = entry.Id < _table.EntryViews.Length
                        ? _table.EntryViews[entry.Id]
                        : null!;

                    var entryState = new EntryRunState(entry, region.Id, entryKey, loopView, bodySet);
                    state.EntryStates[entry.Id] = entryState;
                    _entriesById[entry.Id] = entryState;

                    foreach (var backEdgeId in entry.BackEdges)
                        if (!_backEdgeEntryById.ContainsKey(backEdgeId))
                            _backEdgeEntryById[backEdgeId] = entryState;
                }
            }

            if (region.ParentId >= 0 && _regionsById.TryGetValue(region.ParentId, out var owner))
            {
                if (!_childRegions.TryGetValue(region.ParentId, out var children))
                {
                    children = [];
                    _childRegions[region.ParentId] = children;
                }
                children.Add(state);
            }
        }

        _topRegions = [];
        foreach (var state in _regionsById.Values)
        {
            if (state.Region.ParentId < 0) _topRegions.Add(state);
        }
        _topRegions.Sort((left, right) => RegionOrder(left).CompareTo(RegionOrder(right)));

        foreach (var children in _childRegions.Values)
            children.Sort((left, right) => RegionOrder(left).CompareTo(RegionOrder(right)));
    }

    private RegionRunState? RegionOfPath(string path)
        => _table.RegionIdByPathKey.TryGetValue(path, out var regionId) ? _regionStates[regionId] : null;

    private EntryRunState? EntryOfPath(string path)
        => _table.EntryIdByPathKey.TryGetValue(path, out var entryId) && _entriesById.TryGetValue(entryId, out var state)
            ? state
            : null;

    private void Restore(ExecutionCheckpoint checkpoint)
    {
        if (checkpoint.FormatVersion < 2) return;   // version 1 is only accepted for PNFJ, which never reaches here

        // 旧文档没有执行记录时按 ActivationStates + Outputs 合成；节点属于哪个区域只有这里知道，用引擎图补坐标。
        // 坐标从 RegionIterations 读，所以 UpgradeToV3 内部会先迁移扁平 LoopIterations。
        ExecutionCheckpoint.UpgradeToV3(checkpoint, nodeKey =>
        {
            if (!_table.NodeIdByKey.TryGetValue(nodeKey, out var nodeId)) return (string.Empty, 0);
            var loopPath = _engine.NodeOf(nodeId).LoopPath;
            if (loopPath.Count == 0) return (string.Empty, 0);
            if (!_regionsById.TryGetValue(loopPath[loopPath.Count - 1], out var state)) return (string.Empty, 0);
            var iteration = checkpoint.RegionIterations.TryGetValue(state.PathKey, out var saved) ? saved : 0;

            // 多入口/环簇的合成记录要落到 regionPath@entryHeaderKey，否则恢复时键对不上。
            if (state.Region.Kind != LoopRegionKind.Natural)
            {
                EntryRunState? best = null;
                var bestIteration = int.MinValue;
                foreach (var entryState in state.EntryStates.Values)
                {
                    if (!entryState.BodySet.Contains(nodeId)) continue;
                    var entryIteration = checkpoint.EntryIterations.TryGetValue(entryState.PathKey, out var value)
                        ? value
                        : 0;
                    if (best is null || entryIteration > bestIteration ||
                        (entryIteration == bestIteration && entryState.Entry.Id < best.Entry.Id))
                    {
                        best = entryState;
                        bestIteration = entryIteration;
                    }
                }

                if (best is not null) return (best.PathKey, bestIteration);
            }

            return (state.PathKey, iteration);
        });

        // v3 起 PassEpoch 与 Attempt 同步；旧文档没有这个字段，保持 RuntimeEngine 铺好的 Attempt。
        if (checkpoint.PassEpoch > 0) _context.Attempt = checkpoint.PassEpoch;
        _redirectRegionPath = checkpoint.RedirectRegionPath;

        foreach (var entry in checkpoint.ActivationStates)
        {
            if (!_table.NodeIdByKey.TryGetValue(entry.Key, out var nodeId)) continue;
            _states[nodeId] = (NodeActivationState)entry.Value;
        }

        RestoreExecutions(checkpoint);

        // 执行记录先铺（权威状态），补偿记录再把「已经撤掉的 Completed」降级为重驱。
        RestoreCompensations(checkpoint);

        foreach (var arrival in checkpoint.EdgeBuffers)
        {
            if (!_table.EdgeIdByKey.TryGetValue(arrival.EdgeKey, out var edgeId)) continue;
            if ((uint)edgeId >= (uint)_buffers.Length) continue;
            var edge = _engine.EdgeOf(edgeId);
            _buffers[edgeId].Arrive(new EdgeArrival(
                arrival.Value,
                arrival.TokenId,
                arrival.RootTokenId,
                arrival.Iteration,
                arrival.PassEpoch,
                edgeId,
                ComponentOf(edge.SenderNodeId)));
        }

        if (checkpoint.NextTokenId > _nextTokenId) _nextTokenId = checkpoint.NextTokenId;

        foreach (var entry in checkpoint.RegionIterations)
        {
            if (RegionOfPath(entry.Key) is not { } state) continue;

            state.Iteration = entry.Value;
            _view.SetLoopIteration(state.Region.Id, entry.Value);

            var anyPending = false;
            foreach (var nodeId in state.Region.Body)
            {
                if (IsTerminal(_states[nodeId])) continue;
                anyPending = true;
                break;
            }

            if (anyPending)
            {
                state.Resumed = true;
                state.Prepared = true;
            }
            else
            {
                state.Finished = true;
                state.Prepared = true;
            }
        }

        // 多入口 / 环簇的 entry 迭代：entry 体内还有未终态节点 ⇒ 该 entry 继续，否则已经退出。
        foreach (var entry in checkpoint.EntryIterations)
        {
            if (EntryOfPath(entry.Key) is not { } entryState) continue;

            entryState.Iteration = entry.Value;
            var anyPending = false;
            foreach (var nodeId in entryState.Entry.Body)
            {
                if (IsTerminal(_states[nodeId])) continue;
                anyPending = true;
                break;
            }

            entryState.Exited = !anyPending;

            var state = _regionStates[entryState.RegionId];
            if (!anyPending) continue;
            state.Resumed = true;
            state.Prepared = true;
            if (entry.Value > state.Iteration) state.Iteration = entry.Value;
            _view.SetLoopIteration(state.Region.Id, state.Iteration);
        }

        // 重开过的区域（含后代）恢复成「未准备」，让正常入口投递重新铺开第 0 轮，
        // 而不是沿用检查点里半套的状态。键仍是纯拓扑路径键。
        if (checkpoint.RedirectRegionPath is { Length: > 0 } redirectPath)
        {
            foreach (var state in _regionsById.Values)
            {
                if (!IsPathOrDescendant(state.PathKey, redirectPath)) continue;
                state.Prepared = false;
            }
        }
    }

    private static bool IsPathOrDescendant(string path, string root)
    {
        if (string.Equals(path, root, StringComparison.Ordinal)) return true;
        return path.Length > root.Length &&
               path.StartsWith(root, StringComparison.Ordinal) &&
               path[root.Length] == '/';
    }

    // 执行记录的路径可能是 regionPath 或 regionPath@entryHeaderKey；区域段必须在引擎图里存在。
    private bool IsKnownExecutionPath(string path)
    {
        var at = path.IndexOf('@');
        var regionPath = at < 0 ? path : path.Substring(0, at);
        return _table.RegionIdByPathKey.ContainsKey(regionPath);
    }

    // 执行记录是恢复时的权威状态：Completed 且已投递的节点直接算完成；未投递的留待补投；
    // Pending/Failed 必须重驱，所以把可能被 ActivationStates 标成终态的节点放回 Inactive。
    private void RestoreExecutions(ExecutionCheckpoint checkpoint)
    {
        _executions.Clear();

        foreach (var entry in checkpoint.NodeExecutions)
        {
            if (!_table.NodeIdByKey.ContainsKey(entry.NodeKey)) continue;
            if (entry.RegionPath.Length > 0 && !IsKnownExecutionPath(entry.RegionPath)) continue;

            var key = NodeExecutionRecord.KeyOf(
                entry.NodeKey, entry.RegionPath, entry.Iteration, entry.PassEpoch);

            _executions[key] = new NodeExecutionRecord
            {
                NodeKey = entry.NodeKey,
                RegionPath = entry.RegionPath,
                Iteration = entry.Iteration,
                PassEpoch = entry.PassEpoch,
                State = (NodeExecutionState)entry.State,
                Output = entry.Output,
                Published = entry.Published,
                TransactionId = entry.TransactionId,
            };
        }

        foreach (var record in _executions.Values)
        {
            if (record.PassEpoch != _context.Attempt) continue;
            if (!_table.NodeIdByKey.TryGetValue(record.NodeKey, out var nodeId)) continue;

            switch (record.State)
            {
                case NodeExecutionState.Completed:
                    // 未投递的 Completed 恢复后要补投，先回到 Inactive 让调度重新看到它。
                    _states[nodeId] = record.Published
                        ? NodeActivationState.Completed
                        : NodeActivationState.Inactive;
                    break;

                case NodeExecutionState.Skipped:
                    _states[nodeId] = NodeActivationState.Skipped;
                    break;

                default:
                    if (IsTerminal(_states[nodeId])) _states[nodeId] = NodeActivationState.Inactive;
                    break;
            }
        }
    }

    private void EnrichCheckpoint(ExecutionCheckpoint checkpoint)
    {
        checkpoint.FormatVersion = ExecutionCheckpoint.CurrentFormatVersion;
        checkpoint.Mode = (int)_engine.Mode;
        checkpoint.EdgeShape = _engine.Edges.Select(edge => edge.Key).ToList();

        var activations = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < _engine.NodeCount; i++)
            activations[_table.NodeKeyOf(i)] = (int)_states[i];
        checkpoint.ActivationStates = activations;

        var arrivals = new List<EdgeArrivalCheckpoint>();
        foreach (var edge in _engine.Edges)
        {
            foreach (var arrival in _buffers[edge.Id].Snapshot())
            {
                arrivals.Add(new EdgeArrivalCheckpoint
                {
                    EdgeKey = edge.Key,
                    Value = arrival.Value,
                    TokenId = arrival.TokenId,
                    RootTokenId = arrival.RootTokenId,
                    Iteration = arrival.Iteration,
                    PassEpoch = arrival.PassEpoch,
                });
            }
        }
        checkpoint.EdgeBuffers = arrivals;

        // v3 写路径键；扁平 LoopIterations 只保留读取兼容，v3 写空。
        var iterations = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var state in _regionsById.Values)
        {
            if (state.Region.Kind != LoopRegionKind.Natural) SyncRegionIteration(state);
            if (state.Iteration < 0) continue;
            iterations[state.PathKey] = state.Iteration;
        }
        checkpoint.RegionIterations = iterations;
        checkpoint.LoopIterations = new Dictionary<string, int>(StringComparer.Ordinal);

        // 多入口 / 环簇的每 entry 迭代：regionPath@entryHeaderKey。自然区域为空。
        var entryIterations = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var state in _regionsById.Values)
        {
            if (state.Region.Kind == LoopRegionKind.Natural) continue;
            foreach (var entryState in state.EntryStates.Values)
                if (entryState.Iteration >= 0) entryIterations[entryState.PathKey] = entryState.Iteration;
        }
        checkpoint.EntryIterations = entryIterations;

        var stack = new List<string>(_regionStack.Count);
        foreach (var state in _regionStack)
            if (!state.Finished) stack.Add(state.PathKey);
        checkpoint.LoopStack = stack;

        // 只写当前趟、当前轮次的记录：恢复时 Completed/Skipped 不再重驱，Pending 继续。
        // 产物按节点键归一化，快照里不出现节点引用。
        var executions = new List<NodeExecutionCheckpoint>(_executions.Count);
        foreach (var record in _executions.Values)
        {
            if (record.PassEpoch != _context.Attempt) continue;
            executions.Add(new NodeExecutionCheckpoint
            {
                NodeKey = record.NodeKey,
                RegionPath = record.RegionPath,
                Iteration = record.Iteration,
                PassEpoch = record.PassEpoch,
                State = (int)record.State,
                Output = RuntimeContext.Normalize(record.Output, _table.NodeKeyByComponent),
                Published = record.Published,
                TransactionId = record.TransactionId,
            });
        }

        executions.Sort(static (left, right) =>
        {
            var order = string.CompareOrdinal(left.NodeKey, right.NodeKey);
            if (order != 0) return order;
            order = string.CompareOrdinal(left.RegionPath, right.RegionPath);
            if (order != 0) return order;
            order = left.Iteration.CompareTo(right.Iteration);
            return order != 0 ? order : left.PassEpoch.CompareTo(right.PassEpoch);
        });
        checkpoint.NodeExecutions = executions;

        // 未处理记录一律写（仍是立着的效果）；已处理记录只写当前趟（恢复时用来把同趟 Completed 降级为重驱）。
        var compensations = new List<CompensationCheckpoint>(_ledger.Count);
        foreach (var record in _ledger.Records)
        {
            if (record.Handled && record.PassEpoch != _context.Attempt) continue;
            compensations.Add(new CompensationCheckpoint
            {
                NodeKey = record.NodeKey,
                Order = record.Order,
                RegionPath = record.RegionPath,
                Iteration = record.Iteration,
                PassEpoch = record.PassEpoch,
                Handled = record.Handled,
                Succeeded = record.Succeeded,
                Scope = (int)record.Scope,
                Output = RuntimeContext.Normalize(record.Output, _table.NodeKeyByComponent),
                TransactionId = record.TransactionId,
            });
        }

        checkpoint.Compensations = compensations;

        checkpoint.PassEpoch = _context.Attempt;
        checkpoint.RedirectRegionPath = _redirectRegionPath;

        checkpoint.NextTokenId = _nextTokenId;

        var inFlight = 0;
        foreach (var edge in _engine.Edges) inFlight += _buffers[edge.Id].Count;
        foreach (var state in _regionsById.Values)
        {
            inFlight += state.BackArrivals.Count;
            foreach (var entryState in state.EntryStates.Values) inFlight += entryState.BackArrivals.Count;
        }
        checkpoint.TokensInFlight = inFlight;
    }

    // ── 纯链快路径 ────────────────────────────────────────────────────────

    // 只接受「一条单入单出的无环链」：区域、条件边、回边、运行期边校验、激活掩码都排除。
    // 这样每步只有一条前置边可等，驱动顺序就是 Order，完整调度器的就绪扫描没有存在的必要。
    // 宿主汇合策略与节点自由模式汇合策略会改变单输入的判定，存在时回落到完整调度器。
    private ChainPlan? BuildChainPlan()
    {
        if (_services?.JoinPolicy is not null) return null;

        var engine = _engine;
        var count = engine.NodeCount;
        if (count == 0 || engine.RegionCount != 0) return null;
        if (engine.EdgeCount != count - 1) return null;

        var start = -1;
        for (var nodeId = 0; nodeId < count; nodeId++)
        {
            var node = engine.NodeOf(nodeId);
            if (node.LoopPath.Count != 0 || node.Activation.Any) return null;
            if (node.Outgoing.Count > 1) return null;

            var component = ComponentOf(nodeId);
            if (component is not null)
            {
                try
                {
                    // 自由模式的汇合策略会改变单输入的判定；解析失败也只是不启用快路径，不能影响运行。
                    if (NodeFreeModeDispatch.FreeModeOf(component) is { } freeMode &&
                        freeMode.GetJoinPolicy() is not null)
                        return null;
                }
                catch
                {
                    return null;
                }
            }

            if (node.Incoming.Count == 0)
            {
                if (start >= 0) return null;
                start = nodeId;
            }
            else if (node.Incoming.Count != 1)
            {
                return null;
            }
        }

        if (start < 0) return null;

        foreach (var edge in engine.Edges)
        {
            if (edge.IsBackEdge || edge.IsConditional || edge.RouteKey is not null ||
                edge.RequiresRuntimeValidation)
                return null;
        }

        var order = new int[count];
        var incomingEdge = new int[count];
        var readyEdges = new int[count][];
        var visited = new bool[count];
        var current = start;
        var previousEdge = -1;

        for (var step = 0; step < count; step++)
        {
            if ((uint)current >= (uint)count || visited[current]) return null;
            visited[current] = true;

            var node = engine.NodeOf(current);
            if (node.Order != step) return null;   // 快路径只在节点已按 Order 排列时成立
            if (step == 0)
            {
                if (node.Incoming.Count != 0) return null;
            }
            else if (node.Incoming.Count != 1)
            {
                return null;
            }

            order[step] = current;
            incomingEdge[step] = previousEdge;
            readyEdges[step] = previousEdge < 0 ? Array.Empty<int>() : [previousEdge];

            if (step == count - 1)
            {
                if (node.Outgoing.Count != 0) return null;
                break;
            }

            if (node.Outgoing.Count != 1) return null;
            var edge = engine.EdgeOf(node.Outgoing[0]);
            if (edge.SenderNodeId != current) return null;
            previousEdge = edge.Id;
            current = edge.ReceiverNodeId;
        }

        return new ChainPlan(order, incomingEdge, readyEdges);
    }

    // 逐节点驱动，其余与 DriveBatchAsync 的单节点块一致：同样的检查点、观察、状态与执行记录。
    private async Task<ChainOutcome> RunChainAsync(ChainPlan chain, CancellationToken ct)
    {
        for (var step = 0; step < chain.Order.Length; step++)
        {
            ct.ThrowIfCancellationRequested();
            if (_context.EndedWithError) return ChainOutcome.Stopped;

            var nodeId = chain.Order[step];
            if (IsTerminal(_states[nodeId])) continue;

            // 恢复出来的 Completed/Skipped 不重驱；未投递的产物补投一次。
            if (IsSettledExecution(nodeId))
            {
                await ReplaySettledExecutionAsync(nodeId, inRegion: false, ct).ConfigureAwait(false);
                if (IsTerminal(_states[nodeId])) continue;
            }

            // 前驱产物必须已经在边上；不在（重定向重置、上限丢弃）就交回完整调度器，保持死锁/重驱语义一致。
            var incomingEdge = chain.IncomingEdge[step];
            if (incomingEdge >= 0 && !_buffers[incomingEdge].HasArrival) return ChainOutcome.Fallback;

            if (!CheckDriveLimits(nodeId)) return ChainOutcome.Stopped;

            var engineNode = _engine.NodeOf(nodeId);
            var driverPlan = _table.DriverPlans[nodeId];
            var drive = TakeInputs(
                engineNode, driverPlan,
                new JoinDecision(JoinOutcome.Ready, chain.ReadyEdges[step]),
                seedHeader: false);

            BeginExecution(drive);
            _states[nodeId] = NodeActivationState.Running;
            SetViewState(nodeId, NodeActivationState.Running);
            await RuntimeEngine.ObserveComponentAsync(
                _context, PipelineObservationKind.DagNodeReady, drive.Component, engineNode.Order)
                .ConfigureAwait(false);

            SetSequentialDrive(drive);
            var result = await _driver
                .DriveAsync(drive.Component, null, _context, drive.DriverPlan, ct)
                .ConfigureAwait(false);

            var applied = await ApplyAsync(drive, result, inRegion: false, ct).ConfigureAwait(false);
            FinishExecution(drive, result);

            if (!applied)
            {
                if (_context.EndedWithError) return ChainOutcome.Stopped;
                _redirectPending = false;   // 复位已生效；完整调度器按就绪重算，不再看这个批次旗标
                return ChainOutcome.Fallback;   // 接受的重定向已复位后缀
            }

            // 重定向已把后缀复位；这一步之后链序不再成立，交给完整调度器重建就绪。
            if (_redirectPending)
            {
                _redirectPending = false;
                return ChainOutcome.Fallback;
            }

            if (_services?.CheckpointStore is not null)
                await RuntimeEngine.SaveCheckpointAsync(_services, _state, _context, ct)
                    .ConfigureAwait(false);
        }

        return ChainOutcome.Completed;
    }

    // ── 顶层调度 ──────────────────────────────────────────────────────────

    private async Task RunSchedulerAsync(CancellationToken ct)
    {
        // 恢复出来的顶层记录先补投：Completed 未投递的产物重新落到出边，Skipped 节点补标死边，
        // 否则下游汇合会等一条永远不来的边。区域里的记录由各自区域帧处理。
        await ReplayRestoredTopLevelAsync(ct).ConfigureAwait(false);

        var ready = new List<ReadyItem>();
        var skips = new List<int>();
        var regionSkips = new List<RegionRunState>();

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (AllTerminal()) return;
            // 宿主契约/上限已经判运行失败：别再调度，否则等待中的节点会被误报成 DagDeadlock。
            if (_context.EndedWithError) return;

            ready.Clear();
            skips.Clear();
            regionSkips.Clear();
            var waiting = false;
            var deadlocked = -1;

            for (var nodeId = 0; nodeId < _engine.NodeCount; nodeId++)
            {
                var engineNode = _engine.NodeOf(nodeId);
                if (engineNode.LoopPath.Count > 0) continue;
                if (IsTerminal(_states[nodeId])) continue;

                var decision = EvaluateJoin(nodeId, ignoreInactiveBackEdges: false);
                switch (decision.Outcome)
                {
                    case JoinOutcome.Ready:
                        ready.Add(new ReadyItem(nodeId, engineNode.Order, _context.Attempt, ++_readySequence));
                        break;
                    case JoinOutcome.Skip:
                        skips.Add(nodeId);
                        break;
                    case JoinOutcome.Deadlock:
                        deadlocked = nodeId;
                        break;
                    default:
                        waiting = true;
                        break;
                }
            }

            var regionCandidates = new List<RegionRunState>();
            foreach (var state in _topRegions)
            {
                if (state.Finished) continue;
                if (state.Resumed)
                {
                    regionCandidates.Add(state);
                    continue;
                }

                var status = EvaluateRegionReadiness(state);
                if (status == RegionReadiness.Ready) regionCandidates.Add(state);
                else if (status == RegionReadiness.Skip) regionSkips.Add(state);
                else waiting = true;
            }

            if (deadlocked >= 0)
            {
                await FailRunAsync(
                    PlanDiagnosticCodes.DagDeadlock,
                    $"DagDeadlock: no progress is possible while '{ComponentOf(deadlocked)}' waits for an input that can never arrive.",
                    deadlocked,
                    ct).ConfigureAwait(false);
                return;
            }

            if (regionCandidates.Count > 0)
            {
                var state = regionCandidates.OrderBy(RegionOrder).First();
                var regionOrder = RegionOrder(state);
                var minReady = ready.Count == 0 ? int.MaxValue : ready.Min(item => item.Order);
                if (regionOrder <= minReady)
                {
                    var outcome = state.Region.Kind == LoopRegionKind.Natural
                        ? await RunRegionAsync(state, ct).ConfigureAwait(false)
                        : await RunMultiEntryRegionAsync(state, ct).ConfigureAwait(false);
                    if (outcome == RegionOutcome.Failed) return;
                    continue;
                }
            }

            if (ready.Count > 0)
            {
                ready.Sort(ReadyComparer);
                if (!await DriveBatchAsync(ready, ct).ConfigureAwait(false)) return;
                continue;
            }

            if (skips.Count > 0 || regionSkips.Count > 0)
            {
                foreach (var nodeId in skips.OrderBy(id => _engine.NodeOf(id).Order))
                    await SkipNodeAsync(nodeId, "inactive input", ct).ConfigureAwait(false);

                foreach (var state in regionSkips.OrderBy(RegionOrder))
                    await SkipRegionAsync(state, ct).ConfigureAwait(false);

                if (_limitFailure is { } limit)
                {
                    await FailRunAsync(LimitCode(limit), limit, null, ct).ConfigureAwait(false);
                    return;
                }
                continue;
            }

            if (waiting)
            {
                await FailRunAsync(
                    PlanDiagnosticCodes.DagDeadlock,
                    "DagDeadlock: the ready queue is empty while nodes are still waiting for inputs.",
                    null,
                    ct).ConfigureAwait(false);
                return;
            }

            return;
        }
    }

    private bool AllTerminal()
    {
        for (var nodeId = 0; nodeId < _engine.NodeCount; nodeId++)
            if (!IsTerminal(_states[nodeId])) return false;
        return true;
    }

    private static bool IsTerminal(NodeActivationState state)
        => state is NodeActivationState.Completed or NodeActivationState.Skipped or NodeActivationState.Failed;

    // ── DAG 批次执行 ──────────────────────────────────────────────────────

    private async Task<bool> DriveBatchAsync(List<ReadyItem> ready, CancellationToken ct)
    {
        // 恢复出来的 Completed/Skipped 记录不重驱；未投递的产物在这里补投。
        var filtered = new List<ReadyItem>(ready.Count);
        foreach (var item in ready)
        {
            if (!IsSettledExecution(item.NodeId))
            {
                filtered.Add(item);
                continue;
            }

            await ReplaySettledExecutionAsync(item.NodeId, inRegion: false, ct).ConfigureAwait(false);
        }

        if (filtered.Count == 0) return true;
        ready = filtered;

        var cap = RuntimeEngine.EffectiveParallelism(_runOptions, _services) ?? ready.Count;
        if (cap <= 0) return true;

        for (var start = 0; start < ready.Count; start += cap)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = ready.GetRange(start, Math.Min(cap, ready.Count - start));
            var prepared = new List<PreparedDrive>(chunk.Count);

            foreach (var item in chunk)
            {
                var engineNode = _engine.NodeOf(item.NodeId);
                var driverPlan = _table.DriverPlans[item.NodeId];
                if (!CheckDriveLimits(item.NodeId)) return false;

                var decision = EvaluateJoin(item.NodeId, ignoreInactiveBackEdges: false);
                var drive = TakeInputs(engineNode, driverPlan, decision, seedHeader: false);
                BeginExecution(drive);
                _states[item.NodeId] = NodeActivationState.Running;
                SetViewState(item.NodeId, NodeActivationState.Running);

                await RuntimeEngine.ObserveComponentAsync(
                    _context, PipelineObservationKind.DagNodeReady, drive.Component, engineNode.Order);
                if (engineNode.Incoming.Count > 1)
                    await RuntimeEngine.ObserveComponentAsync(
                        _context, PipelineObservationKind.DagJoinSatisfied, drive.Component, decision.ReadyEdgeIds);

                prepared.Add(drive);
            }

            if (prepared.Count == 1)
            {
                var drive = prepared[0];
                SetSequentialDrive(drive);
                var result = await _driver
                    .DriveAsync(drive.Component, null, _context, drive.DriverPlan, ct)
                    .ConfigureAwait(false);

                var applied = await ApplyAsync(drive, result, inRegion: false, ct).ConfigureAwait(false);
                FinishExecution(drive, result);
                if (!applied) return false;
            }
            else
            {
                var branches = new BranchRuntimeContext[prepared.Count];
                var tasks = new Task<NodeDriveResult>[prepared.Count];

                async Task<NodeDriveResult> DriveBranchAsync(int i)
                {
                    var started = Stopwatch.GetTimestamp();
                    await RuntimeEngine.ObserveAsync(
                        branches[i] as IRuntimeServices, branches[i] as IRuntimeState, branches[i],
                        ExecutionObservationKind.BranchStarted, null, $"branch {i}", TimeSpan.Zero, ct)
                        .ConfigureAwait(false);
                    try
                    {
                        return await _driver.DriveAsync(
                            prepared[i].Component, null, branches[i], prepared[i].DriverPlan, ct)
                            .ConfigureAwait(false);
                    }
                    finally
                    {
                        await RuntimeEngine.ObserveAsync(
                            branches[i] as IRuntimeServices, branches[i] as IRuntimeState, branches[i],
                            ExecutionObservationKind.BranchEnded, null, $"branch {i}",
                            TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency),
                            CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                }

                for (var i = 0; i < prepared.Count; i++)
                {
                    var initial = prepared[i].Input.Count == 1 ? prepared[i].Input.Value : null;
                    branches[i] = new BranchRuntimeContext(_context)
                    {
                        Input = prepared[i].Input,
                        Seed = initial,
                        Result = initial,
                        RedirectRequested = false,
                    };
                    SetDriveCoordinates(branches[i], prepared[i]);
                    tasks[i] = DriveBranchAsync(i);
                }

                var results = await Task.WhenAll(tasks).ConfigureAwait(false);

                var winner = -1;
                for (var i = 0; i < prepared.Count; i++)
                {
                    // 确定性应用：按启动顺序，不按完成顺序。
                    _context.RegisterOutput(prepared[i].Component, results[i].Value);
                    var applied = await ApplyAsync(prepared[i], results[i], inRegion: false, ct).ConfigureAwait(false);
                    FinishExecution(prepared[i], results[i]);
                    if (!applied) return false;
                    if (_redirectPending)
                    {
                        winner = i;
                        break;
                    }
                }

                // 同一批次里只有最先提出重定向的分支生效；把其余分支的请求写进日志，而不是静默丢弃。
                if (winner >= 0)
                {
                    for (var j = winner + 1; j < prepared.Count; j++)
                    {
                        if (results[j].Error is null && results[j].ReportedLevel is null or ExecutionReportLevel.Warning)
                            continue;
                        _context.Log(
                            $"Redirect request from branch {j} was ignored; branch {winner} already asked for a redirect.");
                    }
                }

                if (!_redirectPending && prepared.Count > 0)
                {
                    RuntimeEngine.SetResult(_context, results[prepared.Count - 1].Value);
                    _context.CurrentOrder = prepared[prepared.Count - 1].Order;
                }
            }

            if (_limitFailure is { } limit)
            {
                await FailRunAsync(LimitCode(limit), limit, null, ct).ConfigureAwait(false);
                return false;
            }

            if (_redirectPending)
            {
                _redirectPending = false;
                return true;   // the next scheduling round rebuilds readiness from the reset suffix
            }

            if (_services?.CheckpointStore is not null)
                await RuntimeEngine.SaveCheckpointAsync(_services, _state, _context, ct, force: true)
                    .ConfigureAwait(false);
        }

        return true;
    }

    private PreparedDrive TakeInputs(
        EngineNode engineNode, NodePlan driverPlan, JoinDecision decision, bool seedHeader)
    {
        // 单边到达是链式/普通 DAG 的常态：不进 List，避免每节点一次列表与数组分配。
        EdgeArrival firstArrival = default;
        var hasFirst = false;
        List<EdgeArrival>? arrivals = null;

        if (!seedHeader && decision.ReadyEdgeIds is { Count: > 0 } ids)
        {
            if (ids.Count == 1)
            {
                if ((uint)ids[0] < (uint)_buffers.Length)
                    hasFirst = _buffers[ids[0]].TryTake(out firstArrival);
            }
            else
            {
                arrivals = new List<EdgeArrival>(ids.Count);
                for (var i = 0; i < ids.Count; i++)
                {
                    var edgeId = ids[i];
                    if ((uint)edgeId >= (uint)_buffers.Length) continue;
                    if (_buffers[edgeId].TryTake(out var arrival)) arrivals.Add(arrival);
                }

                if (arrivals.Count > 0)
                {
                    firstArrival = arrivals[0];
                    hasFirst = true;
                }
            }
        }

        var arrivalCount = arrivals?.Count ?? (hasFirst ? 1 : 0);
        NodeInput input;
        if (seedHeader || engineNode.Incoming.Count == 0)
        {
            // 入口种子始终是单到达：负载可能为 null，但「入口没有输入」与「输入为空集合」是两回事，
            // 节点读 ctx.Input.Value 时前者是 null、后者会抛。
            input = NodeInput.Single(new InputArrival(value: _seed));
        }
        else if (engineNode.Incoming.Count == 1)
        {
            // 声明只有一个输入 ⇒ 单输入形状；没有到达时是空输入。
            input = arrivalCount == 0
                ? NodeInput.Empty
                : NodeInput.Single(ToArrival(firstArrival));
        }
        else
        {
            // 声明多个输入 ⇒ 汇合形状固定；即使只有 0 或 1 个到达，Many 也不折叠。
            var mapped = new List<InputArrival>(arrivalCount);
            if (arrivals is not null)
            {
                foreach (var arrival in arrivals) mapped.Add(ToArrival(arrival));
            }
            else if (hasFirst)
            {
                mapped.Add(ToArrival(firstArrival));
            }

            input = NodeInput.Many(mapped, declaredCount: engineNode.Incoming.Count);
        }

        // 条件边的编译期掩码随输入一起交给节点；运行时到达/死亡位图仍是执行器自己的状态。
        input = input with { Activation = engineNode.Activation };

        var token = hasFirst
            ? new WorkflowToken(
                firstArrival.TokenId, firstArrival.RootTokenId, firstArrival.Iteration, firstArrival.PassEpoch,
                firstArrival.EdgeId, firstArrival.SourceNode)
            : NewEntryToken();

        return new PreparedDrive(engineNode.Id, engineNode, ComponentOf(engineNode.Id), driverPlan, input, token);
    }

    // 边到达 → 节点输入到达：来源、边键、循环迭代与 token 都随到达带过去。
    private InputArrival ToArrival(EdgeArrival arrival)
    {
        var edge = _engine.EdgeOf(arrival.EdgeId);

        return new InputArrival(
            source: arrival.SourceNode,
            edgeId: arrival.EdgeId,
            edgeKey: edge.Key,
            value: arrival.Value,
            token: new WorkflowToken(
                arrival.TokenId, arrival.RootTokenId, arrival.Iteration, arrival.PassEpoch,
                arrival.EdgeId, arrival.SourceNode),
            iteration: arrival.Iteration,
            isBackEdge: edge.IsBackEdge);
    }

    private void SetSequentialDrive(PreparedDrive drive)
    {
        // 报告级别按每次驱动重置：上一个节点的 Error()/Warn() 不能影响这一个。
        _context.RedirectRequested = false;
        RuntimeEngine.SetInput(_context, drive.Input);
        SetDriveCoordinates(_context, drive);
    }

    // 驱动前把节点坐标放进会话；分支门面各存一份，顺序驱动用主会话的那一份。
    private static void SetDriveCoordinates(IRuntimeContext context, PreparedDrive drive)
    {
        if (context is IDriveTransactionCoordinatesHost host)
            host.DriveTransactionCoordinates = new DriveTransactionCoordinates(drive.NodeKey, drive.RegionPath, drive.Iteration);
    }

    // 运行必须停止时返回 false（失败或已应用重定向）。
    private async Task<bool> ApplyAsync(
        PreparedDrive drive, NodeDriveResult result, bool inRegion, CancellationToken ct)
    {
        var value = result.Value;
        var clean = result.Error is null &&
                    result.ReportedLevel is null or ExecutionReportLevel.Warning;

        // 提交决策已写、资源却没提交完：重定向会绕过这笔已经决定的效果，直接按运行失败收尾，留给恢复完成提交。
        if (!clean &&
            result.Error is TransactionCommitException { DecisionRecorded: true } or TransactionDecisionRecordedException)
        {
            _states[drive.NodeId] = NodeActivationState.Failed;
            SetViewState(drive.NodeId, NodeActivationState.Failed);
            await FailRunAsync(null, result.Error.Message, drive.NodeId, ct, ExecutionFailurePhase.Node).ConfigureAwait(false);
            return false;
        }

        if (!clean)
        {
            var outcome = await ResolveRedirectAsync(drive, result, inRegion, ct).ConfigureAwait(false);
            if (inRegion && outcome != RedirectOutcome.Accepted) outcome = RedirectOutcome.EndFlow;

            switch (outcome)
            {
                case RedirectOutcome.Accepted:
                    if (_redirectFailingSkipped)
                    {
                        // 目标在失败节点下游且不在重置范围：这次驱动到此为止，记成终态，别让整轮等它重驱。
                        _redirectFailingSkipped = false;
                        _states[drive.NodeId] = NodeActivationState.Skipped;
                        SetViewState(drive.NodeId, NodeActivationState.Skipped);
                        return true;
                    }

                    _states[drive.NodeId] = NodeActivationState.Inactive;
                    SetViewState(drive.NodeId, NodeActivationState.Inactive);
                    if (inRegion)
                    {
                        // Downward：子区域已挂上 ForceEntry，当前外层轮次继续铺开，不退出本帧。
                        if (_continueRegionAfterRedirect)
                        {
                            _continueRegionAfterRedirect = false;
                            return true;
                        }

                        return false;
                    }

                    return true;

                case RedirectOutcome.Failed:
                    // 重定向契约/路由契约自己抛了：失败已经按 Redirect/Router 档上报，这里只收敛。
                    _states[drive.NodeId] = NodeActivationState.Failed;
                    SetViewState(drive.NodeId, NodeActivationState.Failed);
                    return false;

                case RedirectOutcome.EndFlow:
                    _states[drive.NodeId] = NodeActivationState.Failed;
                    SetViewState(drive.NodeId, NodeActivationState.Failed);
                    await FailRunAsync(
                        null,
                        "Node reported an error and no redirect contract placed the run; the flow ends.",
                        drive.NodeId,
                        ct,
                        ExecutionFailurePhase.Node).ConfigureAwait(false);
                    return false;

                default:
                    // 拒绝回答或目标非法：值照常往下走，与结构化契约一致。
                    break;
            }
        }

        _states[drive.NodeId] = NodeActivationState.Completed;
        SetViewState(drive.NodeId, NodeActivationState.Completed);
        RuntimeEngine.SetResult(_context, value);
        _context.CurrentOrder = drive.Order;

        // 按应用顺序重新登记：并行批次要留下与顺序运行相同的产物顺序。
        _context.RegisterOutput(drive.Component, value);

        if (inRegion)
            await PublishRegionNodeAsync(drive.Node, drive.Component, value, drive.Token, ct).ConfigureAwait(false);
        else
            await PublishAsync(drive.Node, drive.Component, value, drive.Token, ct).ConfigureAwait(false);

        return !_redirectPending;
    }

    // ── 边投递 ────────────────────────────────────────────────────────────

    private async Task PublishAsync(
        EngineNode node, INodeComponent component, object? value, WorkflowToken token, CancellationToken ct)
    {
        if (node.Outgoing.Count == 0) return;

        var (hasRouter, routeKey, routeFailed) = await ResolveRouteKeyAsync(node, component, value, ct).ConfigureAwait(false);
        if (routeFailed) return;
        if (hasRouter) _context.BranchKey = routeKey;

        foreach (var edgeId in node.Outgoing)
        {
            var edge = _engine.EdgeOf(edgeId);
            var active = await IsEdgeActiveAsync(edge, value, hasRouter, routeKey, ct).ConfigureAwait(false);
            var buffer = _buffers[edgeId];
            if (!active)
            {
                buffer.MarkDead();
                continue;
            }

            Deliver(buffer, NewToken(token, edge, IterationForEdge(edge)), value);
            if (_limitFailure is not null) return;
        }
    }

    private async Task PublishRegionNodeAsync(
        EngineNode node, INodeComponent component, object? value, WorkflowToken token, CancellationToken ct)
    {
        var (hasRouter, routeKey, routeFailed) = await ResolveRouteKeyAsync(node, component, value, ct).ConfigureAwait(false);
        if (routeFailed) return;
        if (hasRouter) _context.BranchKey = routeKey;

        foreach (var edgeId in node.Outgoing)
        {
            var edge = _engine.EdgeOf(edgeId);
            var active = await IsEdgeActiveAsync(edge, value, hasRouter, routeKey, ct).ConfigureAwait(false);

            // 回边只喂它所属区域：自然区域是整区下一轮，多入口/环簇是该 entry 自己的下一轮。
            if (edge.IsBackEdge)
            {
                if (active)
                {
                    var owner = OwnerRegion(edge);

                    if (owner.Region.Kind != LoopRegionKind.Natural &&
                        _backEdgeEntryById.TryGetValue(edge.Id, out var entryState))
                    {
                        var entryNext = NewToken(token, edge, entryState.Iteration + 1);
                        entryState.BackArrivals.Add(new EdgeArrival(
                            value,
                            entryNext.TokenId,
                            entryNext.RootTokenId,
                            entryNext.Iteration,
                            _context.Attempt,
                            edge.Id,
                            ComponentOf(edge.SenderNodeId)));
                    }
                    else
                    {
                        var next = NewToken(token, edge, owner.Iteration + 1);
                        owner.BackArrivals.Add(new EdgeArrival(
                            value,
                            next.TokenId,
                            next.RootTokenId,
                            next.Iteration,
                            _context.Attempt,
                            edge.Id,
                            ComponentOf(edge.SenderNodeId)));
                    }
                }
                continue;
            }

            // 接收方在当前区域、任一活动祖先区域或它们的后代体里：立刻投递，祖先调度器随后消费。
            if (IsInActiveRegion(edge.ReceiverNodeId))
            {
                var buffer = _buffers[edgeId];
                if (active) Deliver(buffer, NewToken(token, edge, IterationForEdge(edge)), value);
                else buffer.MarkDead();
                continue;
            }

            // 离开所有活动区域：先存着，等最外层区域正常退出时再投递一次。
            StashExternal(edge.Id, active, value, token);
        }
    }

    private void Deliver(EdgeBuffer buffer, WorkflowToken token, object? value)
    {
        var max = _tokenOptions.MaxTokensPerEdge;
        if (max > 0 && buffer.Count >= max)
        {
            if (!_tokenOptions.StrictLimit) return;
            _limitFailure ??= $"TokenOverflow: edge token buffer exceeded {max} waiting arrivals.";
            return;
        }

        buffer.Arrive(new EdgeArrival(
            value, token.TokenId, token.RootTokenId, token.Iteration, token.PassEpoch, token.EdgeId, token.SourceNode!));
    }

    private async Task<(bool HasRouter, object? Key, bool Failed)> ResolveRouteKeyAsync(
        EngineNode node, INodeComponent component, object? value, CancellationToken ct)
    {
        var hasRouteKey = false;
        foreach (var edgeId in node.Outgoing)
        {
            if (_engine.EdgeOf(edgeId).RouteKey is null) continue;
            hasRouteKey = true;
            break;
        }
        if (!hasRouteKey || component is null) return (false, null, false);

        // 运行期路由键的载荷是会话本身（路由节点读 context.Input 决定分支），与结构化通道一致；
        // 传节点输出会让只看输入的节点退回默认值。
        var signal = new RuntimeResolveRouteKeySignal(_context);
        try
        {
            var response = await NodeFreeModeDispatch
                .ResolveRouteKeyAsync(
                    component, signal, RuntimeEngine.RuntimeSignalContext(signal, component, _context),
                    RuntimeEngine.SignalPortOf(_context), ct)
                .ConfigureAwait(false);
            return (true, response.Handled ? response.Value : null, false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 路由器契约抛了：没有可走的分支，整轮就此结束（Router 档）。
            await FailRunAsync(
                null,
                "The router contract threw: " + ex.Message,
                node.Id,
                ct,
                ExecutionFailurePhase.Router).ConfigureAwait(false);
            return (true, null, true);
        }
    }

    private async Task<bool> IsEdgeActiveAsync(
        EngineEdge edge, object? value, bool hasRouter, object? routeKey, CancellationToken ct)
    {
        if (edge.RouteKey is not null)
            return hasRouter && Equals(routeKey, edge.RouteKey);

        // 回边总要问一次：它是常规循环守卫，未处理默认继续。
        if (edge.RequiresRuntimeValidation || edge.IsBackEdge)
        {
            // -1 = 端点没有绑定槽（无头计划）：边按激活处理；绑定了槽就按引擎槽 id 走校验。
            if (edge.SenderSlotId < 0 || edge.ReceiverSlotId < 0) return true;

            var senderSlot = SlotOf(edge.SenderSlotId);
            var receiverSlot = SlotOf(edge.ReceiverSlotId);
            var component = ComponentOf(edge.SenderNodeId);
            if (component is null) return true;

            var signal = new RuntimeValidateEdgeSignal(senderSlot!, receiverSlot!, value);
            var access = new PlanAccessContext(senderSlot, receiverSlot, value);
            var engineContext = new EngineSignalContext(
                signal,
                component,
                access,
                null,
                _context,
                value,
                RuntimeEngine.RuntimeSignalContext(signal, component, _context).Publisher);

            try
            {
                var response = await NodeFreeModeDispatch
                    .ValidateEdgeAsync(
                        component, signal, engineContext, RuntimeEngine.SignalPortOf(_context), ct)
                    .ConfigureAwait(false);
                return !response.Handled || response.Value;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return true;
            }
        }

        return true;
    }

    // ── 汇合 ──────────────────────────────────────────────────────────────

    private JoinDecision EvaluateJoin(int nodeId, bool ignoreInactiveBackEdges)
    {
        var engineNode = _engine.NodeOf(nodeId);
        if (engineNode.Incoming.Count == 0)
            return new JoinDecision(JoinOutcome.Ready, NoEdges);

        var words = (engineNode.Incoming.Count + 63) / 64;
        var arrived = new ulong[words];
        var dead = new ulong[words];
        var values = new Dictionary<int, object?>();
        var token = new WorkflowToken(-1, -1, 0, _context.Attempt, -1, null);

        for (var i = 0; i < engineNode.Incoming.Count; i++)
        {
            var edgeId = engineNode.Incoming[i];
            var buffer = _buffers[edgeId];
            if (buffer.TryPeek(out var arrival))
            {
                arrived[i >> 6] |= 1UL << (i & 63);
                values[edgeId] = arrival.Value;
                if (token.TokenId < 0)
                    token = new WorkflowToken(
                        arrival.TokenId, arrival.RootTokenId, arrival.Iteration, arrival.PassEpoch,
                        arrival.EdgeId, arrival.SourceNode);
            }
            else if (buffer.IsDead || (ignoreInactiveBackEdges && _engine.EdgeOf(edgeId).IsBackEdge))
            {
                // 第一轮里还没到达的回边视为未激活：入口边先让 header 跑起来，回边只负责后续轮次。
                dead[i >> 6] |= 1UL << (i & 63);
            }
        }

        // 宿主 IJoinPolicy 优先；没有时问节点的自由模式入口，最后才用引擎图推断的策略。
        var component = ComponentOf(nodeId);
        var policy = _services?.JoinPolicy;
        if (policy is null && component is not null &&
            NodeFreeModeDispatch.FreeModeOf(component) is { } freeMode &&
            freeMode.GetJoinPolicy() is { } helperKind)
            policy = JoinPolicies.For(helperKind);
        policy ??= JoinPolicies.For(engineNode.JoinPolicy);
        return policy.Decide(new JoinContext(
            _table.JoinPlans[nodeId], token, _table.IncomingEdgeViews[nodeId], arrived, dead, values));
    }

    // ── 跳过 ──────────────────────────────────────────────────────────────

    private async Task SkipNodeAsync(int nodeId, string reason, CancellationToken ct)
    {
        _states[nodeId] = NodeActivationState.Skipped;
        SetViewState(nodeId, NodeActivationState.Skipped);
        RecordSkipped(nodeId);
        var component = ComponentOf(nodeId);
        await RuntimeEngine.ObserveComponentAsync(_context, PipelineObservationKind.DagNodeSkipped, component, message: reason);
        await RuntimeEngine.ObserveComponentAsync(_context, PipelineObservationKind.NodeSkipped, component, message: reason);

        foreach (var edgeId in _engine.NodeOf(nodeId).Outgoing)
            _buffers[edgeId].MarkDead();

        if (_services?.CheckpointStore is not null)
            await RuntimeEngine.SaveCheckpointAsync(_services, _state, _context, ct, force: true)
                .ConfigureAwait(false);
    }

    private async Task SkipRegionAsync(RegionRunState state, CancellationToken ct)
    {
        var region = state.Region;
        state.Finished = true;
        state.Prepared = true;

        foreach (var nodeId in region.Body)
        {
            _states[nodeId] = NodeActivationState.Skipped;
            SetViewState(nodeId, NodeActivationState.Skipped);
            RecordSkipped(nodeId);
            await RuntimeEngine.ObserveComponentAsync(
                _context, PipelineObservationKind.NodeSkipped, ComponentOf(nodeId), message: "inactive loop region");

            foreach (var edgeId in _engine.NodeOf(nodeId).Outgoing)
            {
                var edge = _engine.EdgeOf(edgeId);
                if (edge.IsBackEdge) continue;
                if (_table.RegionBodySets[region.Id].Contains(edge.ReceiverNodeId)) continue;
                PublishInactiveEdge(edge);
            }
        }

        foreach (var descendant in DescendantRegions(state))
        {
            descendant.Finished = true;
            descendant.Prepared = true;
        }

        _view.SetLoopIteration(region.Id, 0);
        if (_services?.CheckpointStore is not null)
            await RuntimeEngine.SaveCheckpointAsync(_services, _state, _context, ct, force: true)
                .ConfigureAwait(false);
    }

    // ── 循环区域 ──────────────────────────────────────────────────────────

    private RegionReadiness EvaluateRegionReadiness(RegionRunState state)
    {
        // 任意重定向挂上的强制进入/重开优先于入口边判断：没有入口到达也能由运行种子启动。
        if (state.RestartRequested || state.ForceEntry) return RegionReadiness.Ready;

        var region = state.Region;
        var body = _table.RegionBodySets[region.Id];

        var anyArrived = false;
        foreach (var edge in _engine.Edges)
        {
            if (!body.Contains(edge.ReceiverNodeId) || body.Contains(edge.SenderNodeId)) continue;

            var buffer = _buffers[edge.Id];
            if (buffer.HasArrival)
            {
                anyArrived = true;
                continue;
            }

            if (buffer.IsDead) continue;
            return RegionReadiness.Wait;
        }

        return anyArrived || !HasAnyEntryEdge(region) ? RegionReadiness.Ready : RegionReadiness.Skip;
    }

    private bool HasAnyEntryEdge(EngineLoopRegion region)
    {
        var body = _table.RegionBodySets[region.Id];
        foreach (var edge in _engine.Edges)
            if (body.Contains(edge.ReceiverNodeId) && !body.Contains(edge.SenderNodeId)) return true;
        return false;
    }

    private async Task<RegionOutcome> RunRegionAsync(RegionRunState state, CancellationToken ct)
    {
        _regionStack.Add(state);
        state.Aborted = false;

        try
        {
            if (!state.Prepared)
            {
                var start = state.Resumed && state.Iteration >= 0 ? state.Iteration : 0;
                await PrepareRegionIterationAsync(state, start, seed: null, ct).ConfigureAwait(false);
                if (_limitFailure is { } prepareLimit)
                {
                    await FailRunAsync(LimitCode(prepareLimit), prepareLimit, state.Region.HeaderNodeId, ct).ConfigureAwait(false);
                    return RegionOutcome.Failed;
                }

                state.Prepared = true;
                state.Resumed = false;
            }

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                _view.SetLoopIteration(state.Region.Id, state.Iteration);
                await RuntimeEngine.ObserveComponentAsync(
                    _context, PipelineObservationKind.DagLoopIterationStarted,
                    ComponentOf(state.Region.HeaderNodeId), state.Iteration);

                if (!await DriveRegionIterationAsync(state, ct).ConfigureAwait(false))
                {
                    // 循环内跳到循环外：本帧与所有活动祖先逐层退回顶层调度器。
                    if (state.Aborted)
                    {
                        state.Aborted = false;
                        return RegionOutcome.UnwindToTop;
                    }

                    if (_restartRegion is { } restart)
                    {
                        if (ReferenceEquals(restart, state))
                        {
                            // 目标就是这个区域：重置已在接受时完成，这里只把第 0 轮重新铺开。
                            _restartRegion = null;
                            state.Iteration = 0;
                            state.Prepared = false;
                            await PrepareRegionIterationAsync(state, 0, seed: null, ct).ConfigureAwait(false);
                            if (_limitFailure is { } restartLimit)
                            {
                                await FailRunAsync(LimitCode(restartLimit), restartLimit, state.Region.HeaderNodeId, ct).ConfigureAwait(false);
                                return RegionOutcome.Failed;
                            }
                            state.Prepared = true;
                            continue;
                        }

                        // 目标是祖先区域：本帧退出，让祖先帧重置子树并从头开始。
                        return RegionOutcome.RestartAncestor;
                    }

                    if (_limitFailure is { } limit)
                        await FailRunAsync(
                            limit.StartsWith("TokenOverflow", StringComparison.Ordinal)
                                ? PlanDiagnosticCodes.TokenOverflow
                                : PlanDiagnosticCodes.GraphIterationLimitExceeded,
                            limit,
                            state.Region.HeaderNodeId,
                            ct).ConfigureAwait(false);
                    return RegionOutcome.Failed;
                }

                // 强制进入只作用于进入后的第一轮；之后按常规入口/回边判断。
                state.ForceEntry = false;
                state.RestartRequested = false;

                var backActive = state.BackArrivals.Count > 0;
                var token = new WorkflowToken(
                    backActive ? state.BackArrivals[0].TokenId : -1,
                    backActive ? state.BackArrivals[0].RootTokenId : -1,
                    state.Iteration,
                    _context.Attempt,
                    -1,
                    ComponentOf(state.Region.HeaderNodeId));

                var decision = LoopPolicies.Decide(
                    _table.RegionViews[state.Region.Id], state.Iteration, backActive,
                    LoopPolicyOverrideFor(state.Region.HeaderNodeId), token);
                await RuntimeEngine.ObserveComponentAsync(
                    _context, PipelineObservationKind.DagLoopIterationCompleted,
                    ComponentOf(state.Region.HeaderNodeId), state.Iteration);

                if (decision.Kind == LoopDecisionKind.Fail)
                {
                    await FailRunAsync(
                        PlanDiagnosticCodes.GraphIterationLimitExceeded,
                        "GraphIterationLimitExceeded: " + (decision.Reason ?? "the loop iteration cap was reached."),
                        state.Region.HeaderNodeId,
                        ct).ConfigureAwait(false);
                    return RegionOutcome.Failed;
                }

                if (decision.Kind == LoopDecisionKind.Exit)
                {
                    state.BackArrivals.Clear();
                    await PublishRegionExitAsync(state, state.Iteration, ct).ConfigureAwait(false);
                    foreach (var nodeId in state.Region.Body)
                    {
                        if (IsTerminal(_states[nodeId])) continue;
                        _states[nodeId] = NodeActivationState.Completed;
                        SetViewState(nodeId, NodeActivationState.Completed);
                    }

                    state.Finished = true;
                    state.Prepared = true;
                    _view.SetLoopIteration(state.Region.Id, state.Iteration);
                    if (_services?.CheckpointStore is not null)
                        await RuntimeEngine.SaveCheckpointAsync(_services, _state, _context, ct, force: true)
                            .ConfigureAwait(false);
                    return RegionOutcome.Exited;
                }

                // 继续：先把下一轮准备好再保存，检查点才可恢复。
                var seed = new List<EdgeArrival>(state.BackArrivals);
                state.BackArrivals.Clear();
                state.Iteration++;
                await PrepareRegionIterationAsync(state, state.Iteration, seed, ct).ConfigureAwait(false);
                if (_limitFailure is { } overflow)
                {
                    await FailRunAsync(PlanDiagnosticCodes.TokenOverflow, overflow, state.Region.HeaderNodeId, ct).ConfigureAwait(false);
                    return RegionOutcome.Failed;
                }

                _view.SetLoopIteration(state.Region.Id, state.Iteration);
                if (_services?.CheckpointStore is not null)
                    await RuntimeEngine.SaveCheckpointAsync(_services, _state, _context, ct, force: true)
                        .ConfigureAwait(false);

                state.Prepared = true;
                state.Resumed = false;
            }
        }
        finally
        {
            RemoveFromStack(state);
        }
    }

    private async Task PrepareRegionIterationAsync(
        RegionRunState state,
        int iteration,
        List<EdgeArrival>? seed,
        CancellationToken ct)
    {
        var region = state.Region;
        var body = _table.RegionBodySets[region.Id];
        state.Iteration = iteration;

        // 新一轮开始：上一轮及更早的执行记录作废；后代区域会被一并重置，它们的记录全部丢掉。
        // 检查点因此只保留每个活动区域当前轮次的记录。
        PruneExecutionRecords(state, iteration);

        foreach (var nodeId in region.Body)
        {
            _states[nodeId] = NodeActivationState.Inactive;
            SetViewState(nodeId, NodeActivationState.Inactive);
        }

        // 区域体内的边全部归零：后代区域的内部边也在内，所以外层的下一轮会让每个子区域重新开始。
        foreach (var edge in _engine.Edges)
        {
            if (!body.Contains(edge.SenderNodeId) || !body.Contains(edge.ReceiverNodeId)) continue;
            _buffers[edge.Id].Reset();
        }

        foreach (var descendant in DescendantRegions(state))
        {
            descendant.Iteration = 0;
            descendant.Prepared = false;
            descendant.Finished = false;
            descendant.Resumed = false;
            descendant.BackArrivals.Clear();
            descendant.ExternalOutputs.Clear();
            RemoveFromStack(descendant);
            _view.SetLoopIteration(descendant.Region.Id, 0);
        }

        if (iteration > 0)
        {
            // 外部输入只在进入时投递一次；没有到达的入口边标死，后续轮次的 header 不再等它。
            foreach (var edge in _engine.Edges)
            {
                if (!body.Contains(edge.ReceiverNodeId) || body.Contains(edge.SenderNodeId)) continue;
                if (!_buffers[edge.Id].HasArrival) _buffers[edge.Id].MarkDead();
            }
        }

        if (seed is not null)
        {
            foreach (var arrival in seed)
            {
                if ((uint)arrival.EdgeId >= (uint)_buffers.Length) continue;
                Deliver(
                    _buffers[arrival.EdgeId],
                    new WorkflowToken(
                        arrival.TokenId, arrival.RootTokenId, arrival.Iteration, arrival.PassEpoch,
                        arrival.EdgeId, arrival.SourceNode),
                    arrival.Value);
            }
        }

        state.ExternalOutputs.Clear();
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private async Task<bool> DriveRegionIterationAsync(RegionRunState state, CancellationToken ct)
    {
        var region = state.Region;
        var direct = new List<int>();
        foreach (var nodeId in region.Body)
        {
            var path = _engine.NodeOf(nodeId).LoopPath;
            if (path.Count == 0) continue;
            if (path[path.Count - 1] != region.Id) continue;
            direct.Add(nodeId);
        }
        direct.Sort((left, right) => _engine.NodeOf(left).Order.CompareTo(_engine.NodeOf(right).Order));

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            // 恢复出来的本轮记录先落入状态：Completed 不重驱（未投递的补投），Skipped 补标死边。
            var replayed = false;
            foreach (var nodeId in direct)
            {
                if (await ReplaySettledExecutionIfChangedAsync(nodeId, inRegion: true, ct).ConfigureAwait(false))
                    replayed = true;
            }

            if (replayed) continue;

            var ready = new List<(int NodeId, bool SeedHeader)>();
            var skips = new List<int>();

            foreach (var nodeId in direct)
            {
                if (IsTerminal(_states[nodeId])) continue;

                var isHeader = nodeId == region.HeaderNodeId;
                var ignoreInactiveBackEdges = isHeader && state.Iteration == 0;
                var decision = EvaluateJoin(nodeId, ignoreInactiveBackEdges);

                // 闭合区域（header 只有回边）在第一轮由运行种子启动；嵌套区域正常情况下只由外层入口边投递启动。
                // 强制进入（Downward/Into）没有入口到达时也允许用运行种子把 header 拉起。
                var seedHeader = isHeader &&
                                 state.Iteration == 0 &&
                                 !HasArrival(nodeId) &&
                                 (state.ForceEntry || (region.ParentId < 0 && !HasNonBackIncoming(nodeId)));

                if (seedHeader && decision.Outcome is JoinOutcome.Wait or JoinOutcome.Skip)
                {
                    ready.Add((nodeId, true));
                    continue;
                }

                switch (decision.Outcome)
                {
                    case JoinOutcome.Ready:
                        ready.Add((nodeId, false));
                        break;
                    case JoinOutcome.Skip:
                        skips.Add(nodeId);
                        break;
                    case JoinOutcome.Deadlock:
                        ready.Add((nodeId, false));   // a region re-evaluates; a dead input is handled by quiescence
                        break;
                    default:
                        break;
                }
            }

            if (ready.Count > 0)
            {
                var (nodeId, seedHeader) = ready[0];
                var engineNode = _engine.NodeOf(nodeId);
                var driverPlan = _table.DriverPlans[nodeId];
                if (!CheckDriveLimits(nodeId)) return false;

                var decision = seedHeader
                    ? new JoinDecision(JoinOutcome.Ready, NoEdges)
                    : EvaluateJoin(nodeId, ignoreInactiveBackEdges: nodeId == region.HeaderNodeId && state.Iteration == 0);
                var drive = TakeInputs(engineNode, driverPlan, decision, seedHeader);
                BeginExecution(drive);

                _states[nodeId] = NodeActivationState.Running;
                SetViewState(nodeId, NodeActivationState.Running);
                await RuntimeEngine.ObserveComponentAsync(
                    _context, PipelineObservationKind.DagNodeReady, drive.Component, engineNode.Order);
                if (engineNode.Incoming.Count > 1)
                    await RuntimeEngine.ObserveComponentAsync(
                        _context, PipelineObservationKind.DagJoinSatisfied, drive.Component, decision.ReadyEdgeIds);

                SetSequentialDrive(drive);
                var result = await _driver
                    .DriveAsync(drive.Component, null, _context, drive.DriverPlan, ct)
                    .ConfigureAwait(false);

                var applied = await ApplyAsync(drive, result, inRegion: true, ct).ConfigureAwait(false);
                FinishExecution(drive, result);
                if (!applied) return false;

                // 迭代内的保存点：Completed 记录与边缓冲已一致，恢复能从这里接上。
                if (_services?.CheckpointStore is not null)
                    await RuntimeEngine.SaveCheckpointAsync(_services, _state, _context, ct)
                        .ConfigureAwait(false);
                continue;
            }

            if (skips.Count > 0)
            {
                foreach (var nodeId in skips.OrderBy(id => _engine.NodeOf(id).Order))
                    await SkipRegionBodyNodeAsync(state, nodeId, ct).ConfigureAwait(false);
                continue;
            }

            // 子区域按 RegionOrder 依次检查：能进入就递归运行到它退出，再回到本轮的直接节点。
            var progressed = false;
            if (_childRegions.TryGetValue(region.Id, out var children))
            {
                foreach (var child in children)
                {
                    if (child.Finished) continue;

                    var status = EvaluateRegionReadiness(child);
                    if (child.Resumed || status == RegionReadiness.Ready)
                    {
                        var outcome = await RunRegionAsync(child, ct).ConfigureAwait(false);
                        if (outcome == RegionOutcome.Failed) return false;
                        // 重定向目标是祖先：子帧只负责把控制权往上传，由祖先帧重置并重开。
                        if (outcome == RegionOutcome.RestartAncestor) return false;
                        // 循环内跳到循环外：子帧要求整条活动链退回顶层。
                        if (outcome == RegionOutcome.UnwindToTop) return false;
                        progressed = true;
                        break;
                    }

                    if (status == RegionReadiness.Skip)
                    {
                        await SkipRegionAsync(child, ct).ConfigureAwait(false);
                        progressed = true;
                        break;
                    }
                }
            }

            if (progressed) continue;

            // 静止：仍在等待的直接节点本轮不会到达，按未激活跳过；它们的死边可能让子区域入口全部关闭。
            var skippedAny = false;
            foreach (var node in direct)
            {
                if (IsTerminal(_states[node])) continue;
                await SkipRegionBodyNodeAsync(state, node, ct).ConfigureAwait(false);
                skippedAny = true;
            }

            if (skippedAny) continue;
            return true;
        }
    }

    // ── 多入口 / 环簇区域 ─────────────────────────────────────────────────

    // 一个 entry 的迭代只在它自己的回边到达时前进。整个区域按「一次一个节点」的数据流不动点驱动：
    // 谁的就绪代价最低就先跑谁；没有就绪节点时先重发到期 entry，再按既有规则跳过等待节点。
    private async Task<RegionOutcome> RunMultiEntryRegionAsync(RegionRunState state, CancellationToken ct)
    {
        _regionStack.Add(state);
        state.Aborted = false;

        try
        {
            if (!state.Prepared)
            {
                await PrepareClusterStartAsync(state, ct).ConfigureAwait(false);
                if (_limitFailure is { } prepareLimit)
                {
                    await FailRunAsync(LimitCode(prepareLimit), prepareLimit, state.Region.HeaderNodeId, ct).ConfigureAwait(false);
                    return RegionOutcome.Failed;
                }

                state.Prepared = true;
                state.Resumed = false;
            }

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                if (!await DriveClusterAsync(state, ct).ConfigureAwait(false))
                {
                    if (state.Aborted)
                    {
                        state.Aborted = false;
                        return RegionOutcome.UnwindToTop;
                    }

                    if (_restartRegion is { } restart)
                    {
                        if (ReferenceEquals(restart, state))
                        {
                            // 目标就是这个区域：重置已在接受时完成，这里只重新铺开 entry 的第 0 轮。
                            _restartRegion = null;
                            state.Prepared = false;
                            await PrepareClusterStartAsync(state, ct).ConfigureAwait(false);
                            if (_limitFailure is { } restartLimit)
                            {
                                await FailRunAsync(LimitCode(restartLimit), restartLimit, state.Region.HeaderNodeId, ct).ConfigureAwait(false);
                                return RegionOutcome.Failed;
                            }

                            state.Prepared = true;
                            continue;
                        }

                        return RegionOutcome.RestartAncestor;
                    }

                    if (_limitFailure is { } limit)
                    {
                        await FailRunAsync(LimitCode(limit), limit, state.Region.HeaderNodeId, ct).ConfigureAwait(false);
                        return RegionOutcome.Failed;
                    }

                    return RegionOutcome.Failed;
                }

                await PublishRegionExitAsync(state, state.Iteration, ct).ConfigureAwait(false);
                foreach (var nodeId in state.Region.Body)
                {
                    if (IsTerminal(_states[nodeId])) continue;
                    _states[nodeId] = NodeActivationState.Completed;
                    SetViewState(nodeId, NodeActivationState.Completed);
                }

                foreach (var entryState in OrderedEntries(state))
                {
                    if (entryState.Exited) continue;
                    entryState.Exited = true;
                    entryState.BackArrivals.Clear();
                    await RuntimeEngine.ObserveComponentAsync(
                        _context, PipelineObservationKind.DagLoopIterationCompleted,
                        ComponentOf(entryState.Entry.HeaderNodeId), entryState.Iteration).ConfigureAwait(false);
                }

                SyncRegionIteration(state);
                state.Finished = true;
                state.Prepared = true;
                if (_services?.CheckpointStore is not null)
                    await RuntimeEngine.SaveCheckpointAsync(_services, _state, _context, ct, force: true)
                        .ConfigureAwait(false);
                return RegionOutcome.Exited;
            }
        }
        finally
        {
            RemoveFromStack(state);
        }
    }

    // 进入多入口/环簇的第 0 轮：复位整区状态与内部缓冲，entry 迭代归零。
    // 区域入口边（外部投递）不在复位范围内，重定向时已由 ApplyRedirectAsync 重新铺好。
    private async Task PrepareClusterStartAsync(RegionRunState state, CancellationToken ct)
    {
        var region = state.Region;
        var body = _table.RegionBodySets[region.Id];

        foreach (var nodeId in region.Body)
        {
            _states[nodeId] = NodeActivationState.Inactive;
            SetViewState(nodeId, NodeActivationState.Inactive);
        }

        // 初始轮把区内边标成 dead：不可约核心没有可用的拓扑先后，外部入口先跑起来，
        // 发送方跑完的 Arrive 会清掉 dead，汇合据此逐轮推进。
        foreach (var edge in _engine.Edges)
        {
            if (!body.Contains(edge.SenderNodeId) || !body.Contains(edge.ReceiverNodeId)) continue;
            _buffers[edge.Id].Reset();
            _buffers[edge.Id].MarkDead();
        }

        foreach (var entryState in state.EntryStates.Values)
        {
            entryState.Iteration = 0;
            entryState.Exited = false;
            entryState.BackArrivals.Clear();
            _view.SetLoopIteration(region.Id, 0);
        }

        state.Iteration = 0;
        state.ExternalOutputs.Clear();
        _view.SetLoopIteration(region.Id, 0);

        foreach (var entryState in OrderedEntries(state))
            await RuntimeEngine.ObserveComponentAsync(
                _context, PipelineObservationKind.DagLoopIterationStarted,
                ComponentOf(entryState.Entry.HeaderNodeId), entryState.Iteration).ConfigureAwait(false);

        await Task.CompletedTask.ConfigureAwait(false);
    }

    // 不动点主体。true = 所有 entry 静止可退出；false = 被重定向/失败/上限打断，由调用方解释。
    private async Task<bool> DriveClusterAsync(RegionRunState state, CancellationToken ct)
    {
        var region = state.Region;
        var direct = new List<int>(region.Body.Count);
        foreach (var nodeId in region.Body) direct.Add(nodeId);
        direct.Sort((left, right) => _engine.NodeOf(left).Order.CompareTo(_engine.NodeOf(right).Order));

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            // 恢复出来的本轮记录先落入状态：Completed 不重驱（未投递的补投），Skipped 补标死边。
            var replayed = false;
            foreach (var nodeId in direct)
            {
                if (await ReplaySettledExecutionIfChangedAsync(nodeId, inRegion: true, ct).ConfigureAwait(false))
                    replayed = true;
            }

            if (replayed) continue;

            var ready = new List<(int NodeId, bool SeedHeader)>();
            var skips = new List<int>();

            foreach (var nodeId in direct)
            {
                if (IsTerminal(_states[nodeId])) continue;

                var headerEntry = HeaderEntryOf(nodeId, state);
                var isHeader = headerEntry is not null;
                var entryIteration = headerEntry?.Iteration ?? 0;
                var ignoreInactiveBackEdges = isHeader && entryIteration == 0;
                var decision = EvaluateJoin(nodeId, ignoreInactiveBackEdges);

                // 闭合 entry（header 只有回边）在它自己的第 0 轮由运行种子启动；
                // ForceEntry 只拉起区域的重入 header。
                var seedHeader = isHeader &&
                                 entryIteration == 0 &&
                                 !HasArrival(nodeId) &&
                                 ((state.ForceEntry && nodeId == region.HeaderNodeId) ||
                                  (region.ParentId < 0 && !HasNonBackIncoming(nodeId)));

                if (seedHeader && decision.Outcome is JoinOutcome.Wait or JoinOutcome.Skip)
                {
                    ready.Add((nodeId, true));
                    continue;
                }

                switch (decision.Outcome)
                {
                    case JoinOutcome.Ready:
                        ready.Add((nodeId, false));
                        break;
                    case JoinOutcome.Skip:
                        skips.Add(nodeId);
                        break;
                    case JoinOutcome.Deadlock:
                        ready.Add((nodeId, false));   // 区域会重新评估；死输入由静止规则处理
                        break;
                    default:
                        break;
                }
            }

            if (ready.Count > 0)
            {
                var (nodeId, seedHeader) = ready[0];
                var engineNode = _engine.NodeOf(nodeId);
                var driverPlan = _table.DriverPlans[nodeId];
                if (!CheckDriveLimits(nodeId)) return false;

                var headerEntry = HeaderEntryOf(nodeId, state);
                var decision = seedHeader
                    ? new JoinDecision(JoinOutcome.Ready, NoEdges)
                    : EvaluateJoin(nodeId, ignoreInactiveBackEdges:
                        headerEntry is not null && headerEntry.Iteration == 0);
                var drive = TakeInputs(engineNode, driverPlan, decision, seedHeader);
                BeginExecution(drive);

                _states[nodeId] = NodeActivationState.Running;
                SetViewState(nodeId, NodeActivationState.Running);
                await RuntimeEngine.ObserveComponentAsync(
                    _context, PipelineObservationKind.DagNodeReady, drive.Component, engineNode.Order);
                if (engineNode.Incoming.Count > 1)
                    await RuntimeEngine.ObserveComponentAsync(
                        _context, PipelineObservationKind.DagJoinSatisfied, drive.Component, decision.ReadyEdgeIds);

                SetSequentialDrive(drive);
                var result = await _driver
                    .DriveAsync(drive.Component, null, _context, drive.DriverPlan, ct)
                    .ConfigureAwait(false);

                var applied = await ApplyAsync(drive, result, inRegion: true, ct).ConfigureAwait(false);
                FinishExecution(drive, result);
                if (!applied) return false;

                if (nodeId == region.HeaderNodeId) state.ForceEntry = false;

                // 迭代内的保存点：Completed 记录与边缓冲已一致，恢复能从这里接上。
                if (_services?.CheckpointStore is not null)
                    await RuntimeEngine.SaveCheckpointAsync(_services, _state, _context, ct)
                        .ConfigureAwait(false);
                continue;
            }

            if (skips.Count > 0)
            {
                foreach (var nodeId in skips.OrderBy(id => _engine.NodeOf(id).Order))
                    await SkipRegionBodyNodeAsync(state, nodeId, ct).ConfigureAwait(false);
                continue;
            }

            // 2. 重发到期 entry：迭代序号只在这里前进，且只由该 entry 自己的回边触发。
            var refired = false;
            foreach (var entryState in OrderedEntries(state))
            {
                if (entryState.Exited) continue;
                if (entryState.BackArrivals.Count == 0) continue;

                var backActive = true;
                var token = new WorkflowToken(
                    entryState.BackArrivals[0].TokenId,
                    entryState.BackArrivals[0].RootTokenId,
                    entryState.Iteration,
                    _context.Attempt,
                    -1,
                    ComponentOf(entryState.Entry.HeaderNodeId));

                var decision = LoopPolicies.Decide(
                    entryState.LoopView, entryState.Iteration, backActive,
                    LoopPolicyOverrideFor(entryState.Entry.HeaderNodeId), token);

                await RuntimeEngine.ObserveComponentAsync(
                    _context, PipelineObservationKind.DagLoopIterationCompleted,
                    ComponentOf(entryState.Entry.HeaderNodeId), entryState.Iteration).ConfigureAwait(false);

                if (decision.Kind == LoopDecisionKind.Fail)
                {
                    await FailRunAsync(
                        PlanDiagnosticCodes.GraphIterationLimitExceeded,
                        "GraphIterationLimitExceeded: " + (decision.Reason ?? "the loop iteration cap was reached."),
                        entryState.Entry.HeaderNodeId,
                        ct).ConfigureAwait(false);
                    return false;
                }

                if (decision.Kind == LoopDecisionKind.Exit)
                {
                    entryState.BackArrivals.Clear();
                    entryState.Exited = true;
                    refired = true;
                    break;
                }

                var seed = new List<EdgeArrival>(entryState.BackArrivals);
                entryState.BackArrivals.Clear();
                entryState.Iteration++;
                ResetEntryIteration(entryState, seed);
                SyncRegionIteration(state);

                await RuntimeEngine.ObserveComponentAsync(
                    _context, PipelineObservationKind.DagLoopIterationStarted,
                    ComponentOf(entryState.Entry.HeaderNodeId), entryState.Iteration).ConfigureAwait(false);

                if (_services?.CheckpointStore is not null)
                    await RuntimeEngine.SaveCheckpointAsync(_services, _state, _context, ct, force: true)
                        .ConfigureAwait(false);

                refired = true;
                break;
            }

            if (refired) continue;

            // 3. 静止：body 已无未终态节点的 entry 收尾退出；还有节点的先记为待处理。
            var pending = false;
            foreach (var entryState in OrderedEntries(state))
            {
                if (entryState.Exited) continue;
                if (EntryHasNonTerminalNode(entryState))
                {
                    pending = true;
                    continue;
                }

                entryState.BackArrivals.Clear();
                entryState.Exited = true;
                await RuntimeEngine.ObserveComponentAsync(
                    _context, PipelineObservationKind.DagLoopIterationCompleted,
                    ComponentOf(entryState.Entry.HeaderNodeId), entryState.Iteration).ConfigureAwait(false);
            }

            if (!pending) return true;

            // 仍有 entry 挂着未终态节点，但没有任何就绪/回边：按既有规则跳过等待节点，让死分支推进。
            var skippedAny = false;
            foreach (var nodeId in direct)
            {
                if (IsTerminal(_states[nodeId])) continue;
                await SkipRegionBodyNodeAsync(state, nodeId, ct).ConfigureAwait(false);
                skippedAny = true;
            }

            if (skippedAny) continue;

            await FailRunAsync(
                PlanDiagnosticCodes.DagDeadlock,
                "DagDeadlock: a multi-entry region cannot make progress while an entry still has pending nodes.",
                state.Region.HeaderNodeId,
                ct).ConfigureAwait(false);
            return false;
        }
    }

    // entry 推进一轮：只复位它自己的 body 与两端都在 body 内的边，再投递自己的回边到达。
    private void ResetEntryIteration(EntryRunState entryState, List<EdgeArrival> seed)
    {
        foreach (var nodeId in entryState.Entry.Body)
        {
            _states[nodeId] = NodeActivationState.Inactive;
            SetViewState(nodeId, NodeActivationState.Inactive);
        }

        foreach (var edge in _engine.Edges)
        {
            if (!entryState.BodySet.Contains(edge.SenderNodeId) || !entryState.BodySet.Contains(edge.ReceiverNodeId)) continue;
            _buffers[edge.Id].Reset();
        }

        // 从 entry 体外进入的边只承载一次输入：没有到达的标死，header 靠自己的回边到达起步。
        // 之后如果体外发送方真的再投递，Arrive 会清掉 dead。
        foreach (var edge in _engine.Edges)
        {
            if (!entryState.BodySet.Contains(edge.ReceiverNodeId)) continue;
            if (entryState.BodySet.Contains(edge.SenderNodeId)) continue;
            if (!_buffers[edge.Id].HasArrival) _buffers[edge.Id].MarkDead();
        }

        PruneEntryExecutionRecords(entryState, entryState.Iteration);

        foreach (var arrival in seed)
        {
            if ((uint)arrival.EdgeId >= (uint)_buffers.Length) continue;
            Deliver(
                _buffers[arrival.EdgeId],
                new WorkflowToken(
                    arrival.TokenId, arrival.RootTokenId, arrival.Iteration, arrival.PassEpoch,
                    arrival.EdgeId, arrival.SourceNode),
                arrival.Value);
        }
    }

    // 迭代前进后只保留该 entry 当前轮的记录；自然区域的路径剪枝不碰 @ 键。
    private void PruneEntryExecutionRecords(EntryRunState entryState, int iteration)
    {
        var prefix = entryState.PathKey;
        List<string>? stale = null;

        foreach (var pair in _executions)
        {
            if (!string.Equals(pair.Value.RegionPath, prefix, StringComparison.Ordinal)) continue;
            if (pair.Value.Iteration == iteration) continue;
            (stale ??= []).Add(pair.Key);
        }

        if (stale is null) return;
        foreach (var key in stale) _executions.Remove(key);
    }

    private static List<EntryRunState> OrderedEntries(RegionRunState state)
    {
        var ordered = new List<EntryRunState>(state.EntryStates.Count);
        foreach (var entryState in state.EntryStates.Values) ordered.Add(entryState);
        ordered.Sort((left, right) => left.Entry.Id.CompareTo(right.Entry.Id));
        return ordered;
    }

    private static EntryRunState? HeaderEntryOf(int nodeId, RegionRunState state)
    {
        foreach (var entryState in state.EntryStates.Values)
            if (entryState.Entry.HeaderNodeId == nodeId) return entryState;
        return null;
    }

    private bool EntryHasNonTerminalNode(EntryRunState entryState)
    {
        foreach (var nodeId in entryState.Entry.Body)
            if (!IsTerminal(_states[nodeId])) return true;

        return false;
    }

    // 区域级迭代 = 所有 entry 迭代的最大值；恢复到只认 RegionIterations 的读者仍安全。
    private void SyncRegionIteration(RegionRunState state)
    {
        if (state.Region.Kind == LoopRegionKind.Natural) return;

        var max = -1;
        foreach (var entryState in state.EntryStates.Values)
            if (entryState.Iteration > max) max = entryState.Iteration;
        state.Iteration = max;
        _view.SetLoopIteration(state.Region.Id, max);
    }

    private async Task SkipRegionBodyNodeAsync(RegionRunState state, int nodeId, CancellationToken ct)
    {
        _states[nodeId] = NodeActivationState.Skipped;
        SetViewState(nodeId, NodeActivationState.Skipped);
        RecordSkipped(nodeId);
        await RuntimeEngine.ObserveComponentAsync(
            _context, PipelineObservationKind.NodeSkipped, ComponentOf(nodeId), message: "inactive in iteration");

        foreach (var edgeId in _engine.NodeOf(nodeId).Outgoing)
        {
            var edge = _engine.EdgeOf(edgeId);
            if (edge.IsBackEdge) continue;
            if (IsInActiveRegion(edge.ReceiverNodeId))
                _buffers[edgeId].MarkDead();
            else
                StashExternal(edgeId, false, null, default);
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private async Task PublishRegionExitAsync(RegionRunState state, int iteration, CancellationToken ct)
    {
        // 只有最外层活动区域负责把离开全部区域的产物投递出去；子区域边界上的边已经由投递规则即时送达。
        if (_regionStack.Count == 0 || !ReferenceEquals(_regionStack[0], state))
        {
            state.ExternalOutputs.Clear();
            return;
        }

        var body = _table.RegionBodySets[state.Region.Id];
        foreach (var edge in _engine.Edges)
        {
            if (!body.Contains(edge.SenderNodeId) || body.Contains(edge.ReceiverNodeId)) continue;
            if (IsInActiveRegion(edge.ReceiverNodeId)) continue;

            if (state.ExternalOutputs.TryGetValue(edge.Id, out var output) && output.Active)
                Deliver(_buffers[edge.Id], NewToken(output.Token, edge, iteration), output.Value);
            else
                _buffers[edge.Id].MarkDead();
        }

        state.ExternalOutputs.Clear();
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private bool HasArrival(int nodeId)
    {
        foreach (var edgeId in _engine.NodeOf(nodeId).Incoming)
            if (_buffers[edgeId].HasArrival) return true;
        return false;
    }

    private bool HasNonBackIncoming(int nodeId)
    {
        foreach (var edgeId in _engine.NodeOf(nodeId).Incoming)
            if (!_engine.EdgeOf(edgeId).IsBackEdge) return true;
        return false;
    }

    // 宿主 ILoopPolicy 优先；没有时用节点自由模式入口的 GetLoopPolicy 覆盖编译期推断；都没有交回区域自身策略。
    private ILoopPolicy? LoopPolicyOverrideFor(int headerNodeId)
    {
        if (_services?.LoopPolicy is { } host) return host;
        var header = ComponentOf(headerNodeId);
        if (header is not null && NodeFreeModeDispatch.FreeModeOf(header) is { } freeMode &&
            freeMode.GetLoopPolicy() is { } options)
            return LoopPolicies.For(options);
        return null;
    }

    private int RegionOrder(RegionRunState state)
        => state.Region.Id < _table.RegionMinOrder.Length
            ? _table.RegionMinOrder[state.Region.Id]
            : int.MaxValue;

    private IEnumerable<RegionRunState> DescendantRegions(RegionRunState state)
    {
        if (!_childRegions.TryGetValue(state.Region.Id, out var children)) yield break;
        foreach (var child in children)
        {
            yield return child;
            foreach (var descendant in DescendantRegions(child)) yield return descendant;
        }
    }

    private RegionRunState OwnerRegion(EngineEdge edge)
    {
        if (edge.LoopRegionId >= 0 && _regionsById.TryGetValue(edge.LoopRegionId, out var owner)) return owner;
        if (_regionStack.Count > 0) return _regionStack[_regionStack.Count - 1];

        // 归档计划没带 ownership 时按边表反查，保证回边总能找到唯一区域。
        foreach (var state in _regionsById.Values)
            foreach (var backEdgeId in state.Region.BackEdges)
                if (backEdgeId == edge.Id) return state;

        foreach (var state in _regionsById.Values) return state;
        return null!;
    }

    private int IterationForEdge(EngineEdge edge)
    {
        if ((uint)edge.SenderNodeId < (uint)_engine.NodeCount)
        {
            var path = _engine.NodeOf(edge.SenderNodeId).LoopPath;
            if (path.Count > 0)
            {
                var innermostId = path[path.Count - 1];
                if ((uint)innermostId < (uint)_regionStates.Length &&
                    _regionStates[innermostId] is { } innermost && innermost.Iteration >= 0)
                    return innermost.Iteration;
            }
        }

        return 0;
    }

    private bool IsInActiveRegion(int nodeId)
    {
        for (var i = _regionStack.Count - 1; i >= 0; i--)
            if (_table.RegionBodySets[_regionStack[i].Region.Id].Contains(nodeId)) return true;
        return false;
    }

    private void StashExternal(int edgeId, bool active, object? value, WorkflowToken token)
    {
        if (_regionStack.Count == 0)
        {
            if ((uint)edgeId < (uint)_buffers.Length) _buffers[edgeId].MarkDead();
            return;
        }

        _regionStack[0].ExternalOutputs[edgeId] = (active, value, token);
    }

    private void PublishInactiveEdge(EngineEdge edge)
    {
        if (IsInActiveRegion(edge.ReceiverNodeId)) _buffers[edge.Id].MarkDead();
        else StashExternal(edge.Id, false, null, default);
    }

    private void RemoveFromStack(RegionRunState state)
    {
        for (var i = _regionStack.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(_regionStack[i], state)) continue;
            _regionStack.RemoveAt(i);
            return;
        }
    }

    // ── 重定向 ────────────────────────────────────────────────────────────

    private enum RedirectOutcome { Continue, Accepted, EndFlow, Failed }

    private async Task<RedirectOutcome> ResolveRedirectAsync(
        PreparedDrive drive, NodeDriveResult result, bool inRegion, CancellationToken ct)
    {
        var signal = new ResolveRedirectSignal(_context);
        FreeModeResult<INodeComponent?> response;
        try
        {
            response = await NodeFreeModeDispatch
                .ResolveRedirectAsync(
                    drive.Component, signal, RuntimeEngine.RuntimeSignalContext(signal, drive.Component, _context),
                    RuntimeEngine.SignalPortOf(_context), ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 重定向契约自己抛了：没有答案可给，按 Redirect 档结束。
            await FailRunAsync(
                null,
                "The redirect contract threw: " + ex.Message,
                drive.NodeId,
                ct,
                ExecutionFailurePhase.Redirect).ConfigureAwait(false);
            return RedirectOutcome.Failed;
        }

        if (response.Handled)
        {
            var target = response.Value;
            if (target is null) return RedirectOutcome.Continue;
            return await TryAcceptRedirectAsync(drive, target, inRegion, ct).ConfigureAwait(false)
                ? RedirectOutcome.Accepted
                : RedirectOutcome.Continue;
        }

        if (_services?.HostRedirect is not { } host) return RedirectOutcome.EndFlow;

        INodeComponent? hostTarget;
        try
        {
            hostTarget = host(_context, drive.Component);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            await FailRunAsync(
                null,
                "The host redirect policy threw: " + ex.Message,
                drive.NodeId,
                ct,
                ExecutionFailurePhase.Redirect).ConfigureAwait(false);
            return RedirectOutcome.Failed;
        }

        if (hostTarget is null) return RedirectOutcome.EndFlow;
        if (!await TryAcceptRedirectAsync(drive, hostTarget, inRegion, ct).ConfigureAwait(false))
            return RedirectOutcome.EndFlow;
        return RedirectOutcome.Accepted;
    }

    // 任意计划节点都是合法目标；只有不在计划里、未编译或没有计划条目的目标才以精确诊断拒绝。
    private async Task<bool> TryAcceptRedirectAsync(
        PreparedDrive drive, INodeComponent target, bool inRegion, CancellationToken ct)
    {
        if (!_table.NodeIdByComponent.TryGetValue(target, out var targetId) || _engine.NodeOf(targetId).Order < 0)
        {
            _context.Log($"Redirect target '{target.GetType().Name}' is not part of this plan; ignored.");
            await RuntimeEngine.ObserveComponentAsync(
                _context, PipelineObservationKind.RedirectRejected, drive.Component, target,
                PlanDiagnosticCodes.RedirectUnsupported + ": the target has no compiled plan entry.").ConfigureAwait(false);
            return false;
        }

        var plan = BuildRedirectPlan(drive.NodeId, targetId);
        if (plan is null)
        {
            await RuntimeEngine.ObserveComponentAsync(
                _context, PipelineObservationKind.RedirectRejected, drive.Component, target,
                PlanDiagnosticCodes.RedirectUnsupported + ": the target has no plan entry.").ConfigureAwait(false);
            return false;
        }

        if (!await TryConsumeRedirectCapAsync(drive, plan.EntryNodeId).ConfigureAwait(false)) return false;

        await ApplyRedirectAsync(drive, plan, ct).ConfigureAwait(false);
        return true;
    }

    // ── 跨区域重定向 ──────────────────────────────────────────────────────

    // 判定表：目标区域与失败区域同层/祖先 ⇒ Upward；后代 ⇒ Downward；不可比 ⇒ Sideways（共同最内层区域，
    // 没有共同区域时 Escape 到目标区域）；目标在循环外 ⇒ Acyclic（失败也在外）或 Out（失败在内）。
    // 目标节点永远映射到它所在区域的 header。
    private RedirectPlan? BuildRedirectPlan(int failingNodeId, int targetNodeId)
    {
        if ((uint)targetNodeId >= (uint)_engine.NodeCount || _engine.NodeOf(targetNodeId).Order < 0) return null;

        var failingPath = _engine.NodeOf(failingNodeId).LoopPath;
        var targetPath = _engine.NodeOf(targetNodeId).LoopPath;
        var rf = failingPath.Count > 0 && _regionsById.TryGetValue(failingPath[failingPath.Count - 1], out var rfState)
            ? rfState
            : null;
        var rt = targetPath.Count > 0 && _regionsById.TryGetValue(targetPath[targetPath.Count - 1], out var rtState)
            ? rtState
            : null;

        var forwardCone = ForwardConeOf(targetNodeId);
        var mode = RedirectMode.Acyclic;
        var rootRegionId = -1;
        var resetRootRegionId = -1;

        if (rt is not null)
        {
            if (rf is null)
            {
                mode = RedirectMode.Into;
                rootRegionId = rt.Region.Id;
                resetRootRegionId = rt.Region.Id;
            }
            else if (ContainsRegionId(failingPath, rt.Region.Id))
            {
                // 目标区域是失败区域自身或它的祖先：从该区域 header 重开。
                mode = RedirectMode.Upward;
                rootRegionId = rt.Region.Id;
                resetRootRegionId = rt.Region.Id;
            }
            else if (ContainsRegionId(targetPath, rf.Region.Id))
            {
                // 目标区域在失败区域内部：从当前外层轮次能到达的最近后代区域强制进入。
                mode = RedirectMode.Downward;
                rootRegionId = rt.Region.Id;
                resetRootRegionId = failingPath.Count < targetPath.Count &&
                                    _regionsById.TryGetValue(targetPath[failingPath.Count], out var descendant)
                    ? descendant.Region.Id
                    : rt.Region.Id;
            }
            else
            {
                var lca = FindCommonRegion(failingPath, targetPath);
                if (lca >= 0)
                {
                    mode = RedirectMode.Sideways;
                    rootRegionId = lca;
                    resetRootRegionId = lca;
                }
                else
                {
                    // 两个互不相交的顶层区域：没有共同祖先可重开，退出当前活动链并进入目标区域。
                    mode = RedirectMode.Escape;
                    rootRegionId = rt.Region.Id;
                    resetRootRegionId = rt.Region.Id;
                }
            }
        }
        else if (rf is not null)
        {
            mode = RedirectMode.Out;
        }

        var resetNodeIds = new HashSet<int>(forwardCone);
        var resetRegionIds = new List<int>();
        var seenRegions = new HashSet<int>();

        if (resetRootRegionId >= 0)
            AddRegionSubtree(resetRootRegionId, resetRegionIds, seenRegions);

        // 跳出/横跨活动区域：所有活动帧的区域体都要归零，随后逐层退回顶层调度器。
        if (mode is RedirectMode.Out or RedirectMode.Escape)
            foreach (var frame in _regionStack)
                AddRegionSubtree(frame.Region.Id, resetRegionIds, seenRegions);

        // 前向锥跨进更内层或兄弟区域时，那些区域也得重开，否则下游循环不会重新进入。
        AddForwardEntryRegions(forwardCone, resetRegionIds, seenRegions);

        foreach (var regionId in resetRegionIds)
            resetNodeIds.UnionWith(_table.RegionBodySets[regionId]);

        var coarse = false;
        foreach (var regionId in resetRegionIds)
        {
            if (_engine.RegionOf(regionId).Kind == LoopRegionKind.Natural) continue;
            coarse = true;
            break;
        }

        return new RedirectPlan
        {
            Mode = mode,
            RootRegionId = rootRegionId,
            ResetRootRegionId = resetRootRegionId,
            ResetNodeIds = resetNodeIds,
            ResetRegionIds = resetRegionIds,
            ForwardCone = forwardCone,
            EntryNodeId = rootRegionId >= 0 ? _engine.RegionOf(rootRegionId).HeaderNodeId : targetNodeId,
            EnterAtHeader = rootRegionId >= 0,
            Coarse = coarse,
        };
    }

    // 从 target 沿非回边做 BFS；跨区域边界的前向边照常跟进（跳到上游节点会重跑它下游整片）。
    private HashSet<int> ForwardConeOf(int startNodeId)
    {
        var cone = new HashSet<int> { startNodeId };
        var queue = new Queue<int>();
        queue.Enqueue(startNodeId);

        while (queue.Count > 0)
        {
            var nodeId = queue.Dequeue();
            if ((uint)nodeId >= (uint)_engine.NodeCount) continue;
            foreach (var edgeId in _engine.NodeOf(nodeId).Outgoing)
            {
                var edge = _engine.EdgeOf(edgeId);
                if (edge.IsBackEdge) continue;
                if (cone.Add(edge.ReceiverNodeId)) queue.Enqueue(edge.ReceiverNodeId);
            }
        }

        return cone;
    }

    // RegionSubtree = 区域本身 + 所有后代区域；Body 已含后代成员，这里只需要区域 id。
    private void AddRegionSubtree(int regionId, List<int> regions, HashSet<int> seen)
    {
        if (!seen.Add(regionId)) return;
        regions.Add(regionId);

        var region = _engine.RegionOf(regionId);
        foreach (var childId in region.ChildRegions)
            AddRegionSubtree(childId, regions, seen);
    }

    // 前向锥里的边走进一个不是发送方祖先的区域 ⇒ 那个区域被重新进入，必须重开。
    private void AddForwardEntryRegions(HashSet<int> cone, List<int> regions, HashSet<int> seen)
    {
        foreach (var edge in _engine.Edges)
        {
            if (edge.IsBackEdge) continue;
            if (!cone.Contains(edge.SenderNodeId) || !cone.Contains(edge.ReceiverNodeId)) continue;
            var receiverPath = _engine.NodeOf(edge.ReceiverNodeId).LoopPath;
            if (receiverPath.Count == 0) continue;
            var senderPath = _engine.NodeOf(edge.SenderNodeId).LoopPath;

            var receiverRegionId = receiverPath[receiverPath.Count - 1];
            if (ContainsRegionId(senderPath, receiverRegionId)) continue;   // 走上自己的祖先：不重置
            if ((uint)receiverRegionId < (uint)_table.RegionCapacity)
                AddRegionSubtree(receiverRegionId, regions, seen);
        }
    }

    // 两条区域路径按外→内的公共前缀；返回最深的那个共同区域 id，没有则 -1。
    private int FindCommonRegion(IReadOnlyList<int> left, IReadOnlyList<int> right)
    {
        var found = -1;
        var count = Math.Min(left.Count, right.Count);
        for (var i = 0; i < count; i++)
        {
            if (left[i] != right[i]) break;
            if (_regionsById.ContainsKey(left[i])) found = left[i];
        }

        return found;
    }

    private static bool ContainsRegionId(IReadOnlyList<int> path, int regionId)
    {
        for (var i = 0; i < path.Count; i++)
            if (path[i] == regionId) return true;
        return false;
    }

    // 一次性应用重置：状态/记录/缓冲/区域/外部产物全部按判定结果归零，再按模式决定退栈或继续。
    private async Task ApplyRedirectAsync(
        PreparedDrive drive, RedirectPlan plan, CancellationToken ct)
    {
        // 重置之前、epoch 递增之前：产物表还在，补偿器读到的是这一趟的产物与旧 PassEpoch。
        await CompensateScopeAsync(plan.ResetNodeIds, CompensationScope.RedirectReset, ct).ConfigureAwait(false);

        _context.Attempt++;
        _context.ActiveRedirectTarget = _engine.NodeOf(plan.EntryNodeId).Order;

        // 粗粒度作用域（扁平回退或未来的多入口簇）：整簇重开，作用域内的效果按台账补偿，只警告一次。
        if (plan.Coarse && !_coarseRedirectWarned)
        {
            _coarseRedirectWarned = true;
            var message = PlanDiagnosticCodes.RedirectCoarseScope +
                ": the redirect resets a coarse region (a multi-entry or cyclic-cluster region); " +
                "the whole cluster restarts and the effects registered in the reset scope are compensated.";
            _context.Log(message);
            await RuntimeEngine.ObserveComponentAsync(
                _context, PipelineObservationKind.DiagnosticReported, ComponentOf(plan.EntryNodeId), null, message)
                .ConfigureAwait(false);
        }

        var outermost = _regionStack.Count > 0 ? _regionStack[0] : null;

        foreach (var nodeId in plan.ResetNodeIds)
        {
            _states[nodeId] = NodeActivationState.Inactive;
            SetViewState(nodeId, NodeActivationState.Inactive);
        }
        DropExecutionRecordsForNodes(plan.ResetNodeIds);

        // 作用域内的边全部清空；作用域外的发送方是入口边：保留的产物重新投递，否则标死。
        // Out 只重投前向锥里的发送方，被放弃的循环入口边不会把循环重新拉起。
        foreach (var edge in _engine.Edges)
        {
            var senderReset = plan.ResetNodeIds.Contains(edge.SenderNodeId);
            var receiverReset = plan.ResetNodeIds.Contains(edge.ReceiverNodeId);
            if (!senderReset && !receiverReset) continue;

            var buffer = _buffers[edge.Id];
            buffer.Reset();
            if (senderReset)
            {
                // 跳出循环时被放弃的区域不会再跑，离开它的边直接标死，别让循环外节点空等。
                if (plan.Mode == RedirectMode.Out && !receiverReset) buffer.MarkDead();
                continue;
            }

            // 作用域外的发送方已经被驱动过：入口边把它的产物原样重新投递，不再按路由器条件重判——
            // 上一趟已经按那个键走到了这里，目标分支正是因此才在重置范围内。
            var seed = TryGetPreserved(ComponentOf(edge.SenderNodeId), out var preserved) &&
                       (plan.Mode != RedirectMode.Out || plan.ForwardCone.Contains(edge.SenderNodeId));
            if (seed)
                Deliver(buffer, NewRedirectEntryToken(edge), preserved);
            else
                buffer.MarkDead();
        }

        // 最外层帧暂存的外部产物属于被作废的这一趟；清掉，避免区域正常退出时投递旧值。
        if (outermost is not null)
        {
            var external = outermost.ExternalOutputs;
            foreach (var edge in _engine.Edges)
                if (plan.ResetNodeIds.Contains(edge.SenderNodeId)) external.Remove(edge.Id);
        }

        // 被重置区域写回第 0 轮；检查点据此把重开范围恢复成「未准备」。
        foreach (var regionId in plan.ResetRegionIds)
        {
            var region = _regionStates[regionId];
            region.Iteration = 0;
            region.Prepared = false;
            region.Resumed = false;
            region.Finished = false;
            region.RestartRequested = false;
            region.ForceEntry = false;
            region.Aborted = false;
            region.BackArrivals.Clear();
            region.ExternalOutputs.Clear();
            foreach (var entryState in region.EntryStates.Values)
            {
                entryState.Iteration = 0;
                entryState.Exited = false;
                entryState.BackArrivals.Clear();
            }
            _view.SetLoopIteration(region.Region.Id, 0);
        }

        _redirectRegionPath = plan.ResetRootRegionId >= 0
            ? _regionStates[plan.ResetRootRegionId].PathKey
            : null;
        if (plan.Mode == RedirectMode.Out) _redirectRegionPath = outermost?.PathKey;

        switch (plan.Mode)
        {
            case RedirectMode.Upward:
            case RedirectMode.Sideways:
                if (plan.ResetRootRegionId >= 0)
                {
                    var restartRoot = _regionStates[plan.ResetRootRegionId];
                    var depth = _regionStack.IndexOf(restartRoot);
                    if (depth >= 0)
                    {
                        if (depth + 1 < _regionStack.Count)
                            _regionStack.RemoveRange(depth + 1, _regionStack.Count - depth - 1);
                        _restartRegion = restartRoot;
                        break;
                    }

                    restartRoot.ForceEntry = true;
                }
                _redirectPending = true;
                break;

            case RedirectMode.Into:
                // 目标区域当前不在活动区域里：顶层调度器按强制进入把它从 header 拉起。
                if (plan.ResetRootRegionId >= 0) _regionStates[plan.ResetRootRegionId].ForceEntry = true;
                _redirectFailingSkipped = !plan.ResetNodeIds.Contains(drive.NodeId);
                _redirectPending = true;
                break;

            case RedirectMode.Downward:
                if (plan.ResetRootRegionId >= 0)
                {
                    var child = _regionStates[plan.ResetRootRegionId];
                    child.RestartRequested = true;
                    child.ForceEntry = true;
                }
                _continueRegionAfterRedirect = true;
                // 放弃当前轮次的尾巴：失败节点指向重置作用域之外的前向边标死。
                foreach (var edgeId in _engine.NodeOf(drive.NodeId).Outgoing)
                {
                    var edge = _engine.EdgeOf(edgeId);
                    if (edge.IsBackEdge) continue;
                    if (!plan.ResetNodeIds.Contains(edge.ReceiverNodeId)) _buffers[edge.Id].MarkDead();
                }
                break;

            case RedirectMode.Out:
                // 活动帧逐层返回 UnwindToTop，由顶层调度器重新驱动循环外的目标。
                foreach (var frame in _regionStack)
                    frame.Aborted = true;
                break;

            case RedirectMode.Escape:
                // 互不相交的顶层区域：活动帧逐层退回顶层，并标死它们自己的入口边以免被重新拉起；
                // 目标区域由 ForceEntry 从 header 进入。
                foreach (var frame in _regionStack)
                {
                    frame.Aborted = true;
                    MarkRegionEntryEdgesDead(frame);
                }
                if (plan.ResetRootRegionId >= 0) _regionStates[plan.ResetRootRegionId].ForceEntry = true;
                break;

            default:
                _redirectFailingSkipped = !plan.ResetNodeIds.Contains(drive.NodeId);
                _redirectPending = true;
                break;
        }

        await RuntimeEngine.ObserveComponentAsync(
            _context, PipelineObservationKind.RedirectAccepted, drive.Component,
            ComponentOf(plan.EntryNodeId)).ConfigureAwait(false);
    }

    // 重置范围内节点的执行记录：epoch 已变，旧键本就失配；显式删除只是给检查点减负。
    private void DropExecutionRecordsForNodes(HashSet<int> nodes)
    {
        List<string>? stale = null;
        foreach (var pair in _executions)
        {
            if (!_table.NodeIdByKey.TryGetValue(pair.Value.NodeKey, out var nodeId)) continue;
            if (!nodes.Contains(nodeId)) continue;
            (stale ??= []).Add(pair.Key);
        }

        if (stale is null) return;
        foreach (var key in stale) _executions.Remove(key);
    }

    private WorkflowToken NewRedirectEntryToken(EngineEdge edge)
    {
        var id = ++_nextTokenId;
        return new WorkflowToken(id, id, 0, _context.Attempt, edge.Id, ComponentOf(edge.SenderNodeId));
    }

    private async Task<bool> TryConsumeRedirectCapAsync(PreparedDrive drive, int targetNodeId)
    {
        _redirects++;
        if (_redirects <= MaxRedirects) return true;

        _context.Log($"Redirected more than {MaxRedirects} times. Aborting.");
        await RuntimeEngine.ObserveComponentAsync(
            _context, PipelineObservationKind.RedirectLimitExceeded, drive.Component,
            ComponentOf(targetNodeId)).ConfigureAwait(false);
        _limitFailure ??= $"Redirected more than {MaxRedirects} times. Aborting.";
        return false;
    }

    // 被放弃的活动区域不会再跑：清空并标死它的外部入口边（MarkDead 不清队列，必须先 Reset），
    // 顶层调度器据此按 Skip 收尾而不是空等。
    private void MarkRegionEntryEdgesDead(RegionRunState state)
    {
        var body = _table.RegionBodySets[state.Region.Id];
        foreach (var edge in _engine.Edges)
        {
            if (!body.Contains(edge.ReceiverNodeId) || body.Contains(edge.SenderNodeId)) continue;
            var buffer = _buffers[edge.Id];
            buffer.Reset();
            buffer.MarkDead();
        }
    }

    // ── 执行记录 ──────────────────────────────────────────────────────────

    // 一次驱动的坐标：最内层区域路径与该区域当前轮次；顶层是空路径、第 0 轮。
    private (string RegionPath, int Iteration) CoordinatesOf(int nodeId)
    {
        var path = _engine.NodeOf(nodeId).LoopPath;
        if (path.Count > 0 && _regionsById.TryGetValue(path[path.Count - 1], out var region))
        {
            // 多入口/环簇：节点归属「包含它、迭代最大」的 entry（并列取最小 entry id）；
            // 没有任何 entry 覆盖的成员退回区域级路径键。
            if (region.Region.Kind != LoopRegionKind.Natural)
            {
                var entry = ActiveEntryFor(nodeId, region);
                if (entry is not null)
                    return (entry.PathKey, entry.Iteration >= 0 ? entry.Iteration : 0);
            }

            return (region.PathKey, region.Iteration >= 0 ? region.Iteration : 0);
        }

        return (string.Empty, 0);
    }

    // 覆盖该节点的活动 entry：未退出优先，其次迭代最大，最后 entry id 最小。
    private static EntryRunState? ActiveEntryFor(int nodeId, RegionRunState region)
    {
        EntryRunState? best = null;
        var bestExited = true;
        var bestIteration = int.MinValue;

        foreach (var entryState in region.EntryStates.Values)
        {
            if (!entryState.BodySet.Contains(nodeId)) continue;

            if (best is null)
            {
                best = entryState;
                bestExited = entryState.Exited;
                bestIteration = entryState.Iteration;
                continue;
            }

            if (bestExited != entryState.Exited)
            {
                if (bestExited) { best = entryState; bestExited = entryState.Exited; bestIteration = entryState.Iteration; }
                continue;
            }

            if (entryState.Iteration > bestIteration ||
                (entryState.Iteration == bestIteration && entryState.Entry.Id < best.Entry.Id))
            {
                best = entryState;
                bestExited = entryState.Exited;
                bestIteration = entryState.Iteration;
            }
        }

        return best;
    }

    private string ExecutionKeyOf(int nodeId)
    {
        var (regionPath, iteration) = CoordinatesOf(nodeId);
        var nodeKey = _table.NodeKeyOf(nodeId);
        return NodeExecutionRecord.KeyOf(nodeKey, regionPath, iteration, _context.Attempt);
    }

    // 驱动前登记 Pending：若中途进程停在这里，恢复会把它当未完成重驱（至少一次）。
    private void BeginExecution(PreparedDrive drive)
    {
        var (regionPath, iteration) = CoordinatesOf(drive.NodeId);
        var nodeKey = _table.NodeKeyOf(drive.NodeId);
        var executionKey = NodeExecutionRecord.KeyOf(nodeKey, regionPath, iteration, _context.Attempt);

        var record = new NodeExecutionRecord
        {
            NodeKey = nodeKey,
            RegionPath = regionPath,
            Iteration = iteration,
            PassEpoch = _context.Attempt,
            State = NodeExecutionState.Pending,
        };

        _executions[executionKey] = record;
        drive.ExecutionKey = executionKey;
        drive.Execution = record;
        drive.NodeKey = nodeKey;
        drive.RegionPath = regionPath;
        drive.Iteration = iteration;
    }

    // 驱动结束后按节点最终状态落记录：Completed 带产物且已投递；Failed 留待重驱；被重定向作废的驱动不保留。
    private void FinishExecution(PreparedDrive drive, NodeDriveResult result)
    {
        var record = drive.Execution;
        if (record is null) return;

        record.TransactionId = result.TransactionId ?? "";
        var state = _states[drive.NodeId];
        switch (state)
        {
            case NodeActivationState.Completed:
                record.State = NodeExecutionState.Completed;
                record.Output = result.Value;
                record.Published = true;
                RegisterCompensation(drive.NodeId, record, result.Value);
                break;

            case NodeActivationState.Failed:
                record.State = NodeExecutionState.Failed;
                record.Output = result.Value;
                record.Published = false;
                // 失败的驱动可能已经产生部分效果，同样可补偿；输出按 null 登记。
                RegisterCompensation(drive.NodeId, record, null);
                break;

            default:
                // Inactive：这次驱动被接受的重定向作废了；epoch 已变，旧键不再匹配。
                _executions.Remove(drive.ExecutionKey);
                drive.Execution = null;
                break;
        }
    }

    private void RecordSkipped(int nodeId)
    {
        var (regionPath, iteration) = CoordinatesOf(nodeId);
        var nodeKey = _table.NodeKeyOf(nodeId);
        var executionKey = NodeExecutionRecord.KeyOf(nodeKey, regionPath, iteration, _context.Attempt);

        _executions[executionKey] = new NodeExecutionRecord
        {
            NodeKey = nodeKey,
            RegionPath = regionPath,
            Iteration = iteration,
            PassEpoch = _context.Attempt,
            State = NodeExecutionState.Skipped,
            Published = true,
        };
    }

    // ── 补偿 ──────────────────────────────────────────────────────────────

    // 组件权威：组件实现 ICompensator 就用组件，否则问 helper。NodeHelper<T> 不实现它。
    internal static ICompensator? ResolveCompensator(INodeComponent node)
        => node as ICompensator ?? node.GetHelper() as ICompensator;

    // Completed/Failed 登记；重驱的新登记在台账里顶掉同一 Order 的旧记录。没有补偿器不登记。
    private void RegisterCompensation(int nodeId, NodeExecutionRecord execution, object? output)
    {
        var node = ComponentOf(nodeId);
        if (node is null || ResolveCompensator(node) is null) return;

        _ledger.Register(new CompensationRecord
        {
            NodeKey = execution.NodeKey,
            Order = _engine.NodeOf(nodeId).Order,
            RegionPath = execution.RegionPath,
            Iteration = execution.Iteration,
            PassEpoch = execution.PassEpoch,
            Output = output,
            TransactionId = execution.TransactionId,
        });
    }

    // 重定向重置：在 Attempt++ 与任何状态/缓冲复位之前，按登记逆序补偿作用域内尚未处理的记录。
    private async Task CompensateScopeAsync(
        HashSet<int> resetNodeIds, CompensationScope scope, CancellationToken ct)
    {
        if (_ledger.Count == 0 || resetNodeIds.Count == 0) return;

        var orders = new HashSet<int>();
        foreach (var nodeId in resetNodeIds)
            orders.Add(_engine.NodeOf(nodeId).Order);

        for (var i = _ledger.Records.Count - 1; i >= 0; i--)
        {
            var record = _ledger.Records[i];
            if (record.Handled || !orders.Contains(record.Order)) continue;
            await CompensateRecordAsync(record, scope, ct).ConfigureAwait(false);
        }
    }

    // 运行失败/取消：所有未处理记录按登记逆序补偿一次，用新令牌（运行令牌这时已经取消）。
    private async Task FlushCompensationAsync(CompensationScope scope, CancellationToken ct)
    {
        if (_ledger.Count == 0) return;
        for (var i = _ledger.Records.Count - 1; i >= 0; i--)
        {
            var record = _ledger.Records[i];
            if (record.Handled) continue;
            await CompensateRecordAsync(record, scope, ct).ConfigureAwait(false);
        }
    }

    // Order -> NodeIdByOrder -> 组件 -> ICompensator。
    private INodeComponent? ComponentOfOrder(int order)
    {
        if (order < 0 || order >= _table.NodeIdByOrder.Length) return null;
        var nodeId = _table.NodeIdByOrder[order];
        return nodeId >= 0 ? ComponentOf(nodeId) : null;
    }

    private async Task CompensateRecordAsync(
        CompensationRecord record, CompensationScope scope, CancellationToken ct)
    {
        var node = ComponentOfOrder(record.Order);
        if (node is null || ResolveCompensator(node) is not { } compensator)
        {
            // 登记时一定有补偿器；之后被换掉时不再重试，但把记录收尾，避免反复尝试。
            record.Handled = true;
            record.Diagnostic = "the node no longer has a compensator.";
            return;
        }

        record.Scope = scope;
        var timeout = _services?.CompensationTimeout;
        CancellationTokenSource? timeoutCts = null;
        try
        {
            var token = ct;
            if (timeout is { } bound)
            {
                timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(bound);
                token = timeoutCts.Token;
            }

            await compensator
                .CompensateAsync(new CompensationContext(record, node, _context), token)
                .ConfigureAwait(false);
            record.Succeeded = true;
        }
        catch (OperationCanceledException)
            when (timeoutCts is not null && timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            record.Diagnostic = "the compensator exceeded the compensation timeout.";
            _context.Log($"[Compensation] {node.GetType().Name} timed out after {timeout}.");
        }
        catch (OperationCanceledException)
        {
            throw;   // 外部取消：交给调用方
        }
        catch (Exception ex)
        {
            // 尽力而为：一个节点撤不回来，既不盖住最初那次失败，也不连累后面还没撤的节点。
            record.Diagnostic = ex.Message;
            _context.Log($"[Compensation] {node.GetType().Name} was not compensated: {ex.Message}");
        }
        finally
        {
            record.Handled = true;
            timeoutCts?.Dispose();
        }
    }

    // 失败/取消后的强制快照：让恢复看到「效果已撤销」，否则会把 Completed 记录当成已完成而跳过重驱。
    private async Task SavePostCompensationCheckpointAsync(CancellationToken ct)
    {
        if (_services?.CheckpointStore is null || _state is null) return;
        // 没有可补偿的节点效果时，失败/取消不覆盖上一份正常检查点：那份可能正好是完整的线性前缀。
        if (_ledger.Count == 0) return;
        await RuntimeEngine.SaveCheckpointAsync(_services, _state, _context, ct, force: true, ignoreDedupe: true)
            .ConfigureAwait(false);
    }

    private void RestoreCompensations(ExecutionCheckpoint checkpoint)
    {
        _ledger.Clear();
        foreach (var saved in checkpoint.Compensations)
        {
            if (!_table.NodeIdByKey.TryGetValue(saved.NodeKey, out var nodeId)) continue;   // 未知节点键：丢弃

            if (saved.Handled && saved.Succeeded)
            {
                // 效果已经被撤销：把同坐标的 Completed 执行记录移除，节点在新一轮重驱。
                var key = NodeExecutionRecord.KeyOf(
                    saved.NodeKey, saved.RegionPath, saved.Iteration, saved.PassEpoch);
                if (_executions.TryGetValue(key, out var execution) &&
                    execution.State == NodeExecutionState.Completed)
                {
                    _executions.Remove(key);
                    if (_states[nodeId] is NodeActivationState.Completed or NodeActivationState.Skipped)
                        _states[nodeId] = NodeActivationState.Inactive;
                }

                continue;   // 已处理且成功的记录不再保留
            }

            if (saved.Handled)
            {
                // 撤销失败：效果可能还在，保留执行记录（不重驱），也不自动重试。
                _context.Log(
                    $"[Compensation] node '{saved.NodeKey}' was not undone before the stop; the effect may still stand.");
                continue;
            }

            // 未处理：重建台账记录，未来的失败/取消仍可补偿它。
            _ledger.Restore(new CompensationRecord
            {
                NodeKey = saved.NodeKey,
                Order = _engine.NodeOf(nodeId).Order,
                RegionPath = saved.RegionPath,
                Iteration = saved.Iteration,
                PassEpoch = saved.PassEpoch,
                Output = saved.Output,
                Scope = (CompensationScope)saved.Scope,
                TransactionId = saved.TransactionId,
            });
        }
    }

    private bool IsSettledExecution(int nodeId)
        => _executions.TryGetValue(ExecutionKeyOf(nodeId), out var record) &&
           record.State is NodeExecutionState.Completed or NodeExecutionState.Skipped;

    // 恢复时顶层记录先补投；区域节点的同类工作由区域帧在进入本轮时完成。
    private async Task ReplayRestoredTopLevelAsync(CancellationToken ct)
    {
        foreach (var record in _executions.Values)
        {
            if (record.PassEpoch != _context.Attempt) continue;
            if (!_table.NodeIdByKey.TryGetValue(record.NodeKey, out var nodeId)) continue;
            if (_engine.NodeOf(nodeId).LoopPath.Count > 0) continue;

            await ReplaySettledExecutionAsync(nodeId, inRegion: false, ct).ConfigureAwait(false);
        }
    }

    // 区域帧里的版本：返回是否改动了状态或投递位，调用方据此决定是否重跑本轮评估。
    private async Task<bool> ReplaySettledExecutionIfChangedAsync(
        int nodeId, bool inRegion, CancellationToken ct)
    {
        if (!_executions.TryGetValue(ExecutionKeyOf(nodeId), out var record)) return false;
        if (record.State is not (NodeExecutionState.Completed or NodeExecutionState.Skipped)) return false;

        var beforePublished = record.Published;
        var beforeState = _states[nodeId];

        await ReplaySettledExecutionAsync(nodeId, inRegion, ct).ConfigureAwait(false);

        return beforeState != _states[nodeId] || beforePublished != record.Published;
    }

    // Completed：不重驱；未投递的产物补投一次。Skipped：不重驱；补标死边让下游照常推进。
    private async Task ReplaySettledExecutionAsync(int nodeId, bool inRegion, CancellationToken ct)
    {
        if (!_executions.TryGetValue(ExecutionKeyOf(nodeId), out var record)) return;

        if (record.State == NodeExecutionState.Completed)
        {
            if (!record.Published)
            {
                if (inRegion)
                    await RepublishRegionNodeAsync(nodeId, record, ct).ConfigureAwait(false);
                else
                    await RepublishTopLevelAsync(nodeId, record, ct).ConfigureAwait(false);
                record.Published = true;
            }

            if (_states[nodeId] == NodeActivationState.Completed) return;
            _states[nodeId] = NodeActivationState.Completed;
            SetViewState(nodeId, NodeActivationState.Completed);
            return;
        }

        if (record.State != NodeExecutionState.Skipped) return;

        if (_states[nodeId] != NodeActivationState.Skipped)
        {
            _states[nodeId] = NodeActivationState.Skipped;
            SetViewState(nodeId, NodeActivationState.Skipped);
        }

        if (inRegion)
            await ReplaySkippedRegionNodeAsync(nodeId).ConfigureAwait(false);
        else
            MarkTopLevelSkipEdges(nodeId);
    }

    private async Task RepublishTopLevelAsync(
        int nodeId, NodeExecutionRecord record, CancellationToken ct)
    {
        var component = ComponentOf(nodeId);
        var token = new WorkflowToken(
            ++_nextTokenId, _nextTokenId, record.Iteration, record.PassEpoch, -1, component);
        await PublishAsync(_engine.NodeOf(nodeId), component, record.Output, token, ct).ConfigureAwait(false);
    }

    private async Task RepublishRegionNodeAsync(
        int nodeId, NodeExecutionRecord record, CancellationToken ct)
    {
        var component = ComponentOf(nodeId);
        var token = new WorkflowToken(
            ++_nextTokenId, _nextTokenId, record.Iteration, record.PassEpoch, -1, component);
        await PublishRegionNodeAsync(_engine.NodeOf(nodeId), component, record.Output, token, ct).ConfigureAwait(false);
    }

    // 与 SkipRegionBodyNodeAsync 的边处理一致，但不发观察、不重复记录。
    private async Task ReplaySkippedRegionNodeAsync(int nodeId)
    {
        foreach (var edgeId in _engine.NodeOf(nodeId).Outgoing)
        {
            var edge = _engine.EdgeOf(edgeId);
            if (edge.IsBackEdge) continue;
            if (IsInActiveRegion(edge.ReceiverNodeId))
                _buffers[edgeId].MarkDead();
            else
                StashExternal(edgeId, false, null, default);
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private void MarkTopLevelSkipEdges(int nodeId)
    {
        foreach (var edgeId in _engine.NodeOf(nodeId).Outgoing)
            _buffers[edgeId].MarkDead();
    }

    // 新一轮开始剪掉过期轮次：本区域只留当前轮，后代区域整片作废（它们随外层重置重新开始）。
    private void PruneExecutionRecords(RegionRunState state, int iteration)
    {
        var prefix = state.PathKey;
        List<string>? stale = null;

        foreach (var pair in _executions)
        {
            var path = pair.Value.RegionPath;
            if (path.Length == 0) continue;

            var isSelf = string.Equals(path, prefix, StringComparison.Ordinal);
            var isDescendant = !isSelf &&
                               path.Length > prefix.Length &&
                               path.StartsWith(prefix, StringComparison.Ordinal) &&
                               path[prefix.Length] == '/';

            if (!isSelf && !isDescendant) continue;
            if (isSelf && pair.Value.Iteration == iteration) continue;

            (stale ??= []).Add(pair.Key);
        }

        if (stale is null) return;
        foreach (var key in stale) _executions.Remove(key);
    }

    private bool TryGetPreserved(INodeComponent node, out object? value)
    {
        if (_state is not null) return _state.TryGetRegisteredOutput(node, out value);
        value = null;
        return false;
    }

    // ── 失败与上限 ────────────────────────────────────────────────────────

    private bool CheckDriveLimits(int nodeId)
    {
        _driveCounts[nodeId]++;
        _totalSteps++;

        if (_tokenOptions.MaxIterationsPerNode > 0 &&
            _driveCounts[nodeId] > _tokenOptions.MaxIterationsPerNode)
        {
            _limitFailure ??=
                $"GraphIterationLimitExceeded: node '{ComponentOf(nodeId).GetType().Name}' was driven more than " +
                $"{_tokenOptions.MaxIterationsPerNode} times.";
            return false;
        }

        if (_tokenOptions.MaxTotalSteps > 0 && _totalSteps > _tokenOptions.MaxTotalSteps)
        {
            _limitFailure ??=
                $"GraphIterationLimitExceeded: the run exceeded {_tokenOptions.MaxTotalSteps} node drives.";
            return false;
        }

        return true;
    }

    private static string LimitCode(string message)
        => message.StartsWith("TokenOverflow", StringComparison.Ordinal)
            ? PlanDiagnosticCodes.TokenOverflow
            : PlanDiagnosticCodes.GraphIterationLimitExceeded;

    private async Task FailRunAsync(
        string? code, string message, int? nodeId, CancellationToken ct,
        ExecutionFailurePhase phase = ExecutionFailurePhase.Run)
    {
        _context.CurrentOrder = -1;
        _context.EndedWithError = true;
        _context.Status = "Stopped";

        INodeComponent? node = null;
        if (nodeId is { } id)
        {
            node = ComponentOf(id);

            // 失败驱动的权威状态必须保持 Failed：FinishExecution 据此登记补偿。
            // 折叠到共享状态数组后不能再把 Failed 覆盖成诊断用的 Deadlocked。
            if (_states[id] != NodeActivationState.Failed) SetViewState(id, NodeActivationState.Deadlocked);
            else if (_state is not null) _state.CurrentNode = node;
        }

        var text = string.IsNullOrEmpty(code) ? message : code + ": " + message;
        await RuntimeEngine.ReportErrorAsync(
            _services, _state, _context, _state?.CompileBindings,
            phase, node, text, null, CancellationToken.None)
            .ConfigureAwait(false);
    }

    // ── 小工具 ────────────────────────────────────────────────────────────

    private INodeComponent ComponentOf(int nodeId)
        => (uint)nodeId < (uint)_table.NodesByEngineId.Length ? _table.NodesByEngineId[nodeId] : null!;

    private ISlotComponent? SlotOf(int slotId)
        => (uint)slotId < (uint)_table.SlotsByEngineId.Length ? _table.SlotsByEngineId[slotId] : null;

    private WorkflowToken NewEntryToken()
    {
        var id = ++_nextTokenId;
        return new WorkflowToken(id, id, 0, _context.Attempt, -1, null);
    }

    private WorkflowToken NewToken(WorkflowToken parent, EngineEdge edge, int iteration)
    {
        var id = ++_nextTokenId;
        var root = parent.TokenId < 0 ? id : parent.RootTokenId;
        return new WorkflowToken(id, root, iteration, _context.Attempt, edge.Id, ComponentOf(edge.SenderNodeId));
    }

    private void SetViewState(int nodeId, NodeActivationState state)
    {
        _view.SetNodeState(nodeId, state);
        if (_state is not null) _state.CurrentNode = ComponentOf(nodeId);
    }

    private static int CompareReady(ReadyItem left, ReadyItem right)
    {
        var order = left.Order.CompareTo(right.Order);
        if (order != 0) return order;
        var epoch = left.Epoch.CompareTo(right.Epoch);
        if (epoch != 0) return epoch;
        return left.Sequence.CompareTo(right.Sequence);
    }

    private sealed class PreparedDrive
    {
        public PreparedDrive(
            int nodeId, EngineNode node, INodeComponent component, NodePlan driverPlan,
            NodeInput input, WorkflowToken token)
        {
            NodeId = nodeId;
            Node = node;
            Component = component;
            DriverPlan = driverPlan;
            Input = input;
            Token = token;
        }

        public int NodeId { get; }
        public EngineNode Node { get; }
        public INodeComponent Component { get; }
        public NodePlan DriverPlan { get; }
        public NodeInput Input { get; }
        public WorkflowToken Token { get; }

        public int Order => Node.Order;

        // 这次驱动的稳定检查点键与区域坐标；BeginExecution 填，驱动据此写事务记录。
        public string NodeKey { get; set; } = "";
        public string RegionPath { get; set; } = "";
        public int Iteration { get; set; }

        // 这次驱动对应的执行记录；BeginExecution 填，FinishExecution 按最终状态收尾。
        public string ExecutionKey { get; set; } = "";
        public NodeExecutionRecord? Execution { get; set; }
    }

    // 纯链的预计算表：驱动顺序、每步唯一的前置边、每步的就绪边列表（首步为空）。
    private sealed class ChainPlan
    {
        public ChainPlan(int[] order, int[] incomingEdge, int[][] readyEdges)
        {
            Order = order;
            IncomingEdge = incomingEdge;
            ReadyEdges = readyEdges;
        }

        public int[] Order { get; }
        public int[] IncomingEdge { get; }
        public int[][] ReadyEdges { get; }
    }

    private enum ChainOutcome { Completed, Fallback, Stopped }

    private enum RegionReadiness { Wait, Ready, Skip }

    private enum RegionOutcome { Exited, Failed, RestartAncestor, UnwindToTop }
}
