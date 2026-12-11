using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// Drives a general <see cref="IExecutionPlan"/>: deterministic parallel DAG scheduling, per-edge token buffers,
/// joins, nested loop regions, redirect and checkpoint v3.
/// </summary>
/// <remarks>
/// <para>
/// <b>Sequential scheduler, parallel batch.</b> Readiness is evaluated in one scheduling round; ready nodes are
/// ordered by <c>(Order, Epoch, Sequence)</c> and driven in batches capped by
/// <see cref="IRuntimeServices.MaxParallelBranches"/>. Branches are interleaved async operations on the host's
/// synchronization context, never thread-pool work: no <c>Task.Run</c>. Results are applied in launch order, so the
/// final output registry and the session's <see cref="ITaskContext.Input"/> / <c>Result</c> are reproducible.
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
public sealed class GeneralGraphExecutor : IPlanExecutor
{
    private const int MaxRedirects = 50;

    private static readonly IReadOnlyList<int> NoEdges = Array.Empty<int>();
    private static readonly IComparer<ReadyItem> ReadyComparer = Comparer<ReadyItem>.Create(CompareReady);

    private readonly INodeDriver? _explicitDriver;

    private IExecutionPlan _plan = null!;
    private IRuntimeContext _context = null!;
    private RuntimeContext? _runtime;
    private IRuntimeServices? _services;
    private IRuntimeState? _state;
    private INodeDriver _driver = DefaultNodeDriver.Instance;

    private IReadOnlyList<INodeComponent> _nodes = [];
    private Dictionary<INodeComponent, NodePlan> _nodePlans = null!;
    private Dictionary<string, EdgeBuffer> _buffers = null!;
    private Dictionary<int, string> _edgeKeyById = null!;
    private Dictionary<string, PlanEdge> _edgeByKey = null!;
    private Dictionary<int, LoopRegion> _regionById = null!;
    private Dictionary<int, RegionRunState> _regions = null!;
    private Dictionary<string, RegionRunState> _regionByPathKey = null!;
    private Dictionary<int, HashSet<INodeComponent>> _regionBodySets = null!;
    private Dictionary<int, List<RegionRunState>> _childRegions = null!;
    private List<RegionRunState> _topRegions = null!;
    private Dictionary<INodeComponent, int[]> _loopPath = null!;
    private Dictionary<INodeComponent, NodeActivationState> _states = null!;
    private Dictionary<INodeComponent, int> _driveCounts = null!;
    private Dictionary<INodeComponent, string> _nodeKeys = null!;
    private Dictionary<string, INodeComponent> _nodeByKey = null!;

    // 按节点执行记录：键是 (NodeKey, RegionPath, Iteration, PassEpoch)。恢复时 Completed/Skipped 不再重驱，
    // Pending/Failed 照常重驱；每轮循环开始与区域重开时把过期轮次的记录剪掉，检查点只留当前轮。
    private Dictionary<string, NodeExecutionRecord> _executions = null!;
    private Dictionary<INodeComponent, HashSet<INodeComponent>>? _dominators;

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

    // 活动区域框架：外层在前，当前帧在末尾。离开所有活动区域的产物先落在第 0 帧的 ExternalOutputs。
    private readonly List<RegionRunState> _regionStack = [];
    private Dictionary<int, List<string>> _regionEntryEdges = null!;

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
            await RunSchedulerAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;   // the facade distinguishes cancellation from timeout
        }

        return _context.EndedWithError ? RunOutcome.Failed : RunOutcome.Completed;
    }

    // ── 初始化 / 恢复 ──────────────────────────────────────────────────────

    private void Setup(IExecutionPlan plan, IRuntimeContext context)
    {
        _plan = plan;
        _context = context;
        _runtime = context as RuntimeContext;
        _services = context as IRuntimeServices;
        _state = context as IRuntimeState;
        _driver = _explicitDriver ?? _runtime?.NodeDriver ?? DefaultNodeDriver.Instance;
        _tokenOptions = _runtime?.TokenOptions ?? new TokenGraphOptions();

        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;
        _nodes = plan.Nodes;
        _nodePlans = new Dictionary<INodeComponent, NodePlan>(comparer);
        _buffers = new Dictionary<string, EdgeBuffer>(StringComparer.Ordinal);
        _edgeKeyById = new Dictionary<int, string>();
        _edgeByKey = new Dictionary<string, PlanEdge>(StringComparer.Ordinal);
        _regionById = new Dictionary<int, LoopRegion>();
        _states = new Dictionary<INodeComponent, NodeActivationState>(comparer);
        _driveCounts = new Dictionary<INodeComponent, int>(comparer);
        _executions = new Dictionary<string, NodeExecutionRecord>(StringComparer.Ordinal);

        foreach (var edge in plan.Edges)
        {
            _buffers[edge.Key] = new EdgeBuffer();
            _edgeKeyById[edge.Id] = edge.Key;
            _edgeByKey[edge.Key] = edge;
        }

        for (var i = 0; i < _nodes.Count; i++)
        {
            var node = _nodes[i];
            if (!plan.TryGetNodePlan(node, out var existing) || existing is null)
            {
                var incoming = plan.Edges.Where(edge => ReferenceEquals(edge.Receiver, node)).ToList();
                var outgoing = plan.Edges.Where(edge => ReferenceEquals(edge.Sender, node)).ToList();
                var mask = new ActivationMask(incoming.Count);
                for (var index = 0; index < incoming.Count; index++)
                    if (incoming[index].IsConditional) mask.Set(index);

                _nodePlans[node] = new NodePlan(
                    node,
                    i,
                    incoming: incoming,
                    outgoing: outgoing,
                    joinPolicy: incoming.Count > 1 ? JoinPolicyKind.WaitAll : JoinPolicyKind.Single,
                    activation: mask,
                    isSink: outgoing.Count == 0);
            }
            else
            {
                _nodePlans[node] = existing;
            }

            _states[node] = NodeActivationState.Inactive;
            _driveCounts[node] = 0;
        }

        var nodeKeys = ExecutionCheckpoint.NodesOf(plan);
        _nodeKeys = new Dictionary<INodeComponent, string>(comparer);
        _nodeByKey = new Dictionary<string, INodeComponent>(StringComparer.Ordinal);
        foreach (var (node, key) in nodeKeys)
        {
            _nodeKeys[node] = key;
            _nodeByKey[key] = node;
        }

        BuildRegionStates();
        BuildLoopPaths(comparer);

        _view = new PlanRuntimeStateView(plan);
        _seed = RuntimeEngine.SeedOf(context);

        _regionEntryEdges = [];
        _regionStack.Clear();

        if (_runtime is not null)
        {
            _runtime.PlanState = _view;
            _runtime.PlanCheckpointEnricher = EnrichCheckpoint;
            _runtime.SuppressNodeCheckpoint = true;
        }

        // 循环计划也要有前向骨架支配集：回边不参与，两个都在循环外的节点仍按 acyclic 规则重开。
        _dominators = ComputeDominators();
    }

    private void BuildRegionStates()
    {
        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;
        _regions = new Dictionary<int, RegionRunState>();
        _regionByPathKey = new Dictionary<string, RegionRunState>(StringComparer.Ordinal);
        _regionBodySets = new Dictionary<int, HashSet<INodeComponent>>();
        _childRegions = new Dictionary<int, List<RegionRunState>>();

        foreach (var region in _plan.Loops)
        {
            _regionById[region.Id] = region;
            _regionBodySets[region.Id] = new HashSet<INodeComponent>(region.Body, comparer);
        }

        // 先按 Depth 建外层的路径键，内层才能拼出 outer/inner。
        foreach (var region in _plan.Loops.OrderBy(r => r.Depth).ThenBy(r => r.Id))
        {
            var headerKey = _nodeKeys.TryGetValue(region.Header, out var key)
                ? key
                : region.Header.GetType().Name;
            string pathKey;
            if (region.ParentId >= 0 &&
                _regions.TryGetValue(region.ParentId, out var parent) &&
                parent.PathKey.Length > 0)
            {
                pathKey = parent.PathKey + "/" + headerKey;
            }
            else
            {
                pathKey = headerKey;
            }

            var state = new RegionRunState(region, pathKey);
            _regions[region.Id] = state;
            if (!_regionByPathKey.ContainsKey(pathKey)) _regionByPathKey[pathKey] = state;

            if (region.ParentId >= 0 && _regions.TryGetValue(region.ParentId, out var owner))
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
        foreach (var state in _regions.Values)
        {
            if (state.Region.ParentId < 0) _topRegions.Add(state);
        }
        _topRegions.Sort((left, right) => RegionOrder(left).CompareTo(RegionOrder(right)));

        foreach (var children in _childRegions.Values)
            children.Sort((left, right) => RegionOrder(left).CompareTo(RegionOrder(right)));
    }

    // 节点的区域路径以计划为准；归档计划若没带路径，就按区域体重新算一份。
    private void BuildLoopPaths(IEqualityComparer<INodeComponent> comparer)
    {
        _loopPath = new Dictionary<INodeComponent, int[]>(comparer);

        foreach (var node in _nodes)
        {
            if (_nodePlans.TryGetValue(node, out var plan) && plan.LoopPath.Count > 0)
            {
                _loopPath[node] = plan.LoopPath.ToArray();
                continue;
            }

            var path = new List<RegionRunState>();
            foreach (var region in _regions.Values)
                if (_regionBodySets[region.Region.Id].Contains(node)) path.Add(region);
            path.Sort((left, right) => left.Region.Depth.CompareTo(right.Region.Depth));
            if (path.Count == 0) continue;

            var ids = new int[path.Count];
            for (var i = 0; i < path.Count; i++) ids[i] = path[i].Region.Id;
            _loopPath[node] = ids;
        }
    }

    private void Restore(ExecutionCheckpoint checkpoint)
    {
        if (checkpoint.FormatVersion < 2) return;   // version 1 is only accepted for PNFJ, which never reaches here

        // 旧文档没有执行记录时按 ActivationStates + Outputs 合成；节点属于哪个区域只有这里知道，用计划补坐标。
        // 坐标从 RegionIterations 读，所以 UpgradeToV3 内部会先迁移扁平 LoopIterations。
        ExecutionCheckpoint.UpgradeToV3(checkpoint, nodeKey =>
        {
            if (!_nodeByKey.TryGetValue(nodeKey, out var node)) return (string.Empty, 0);
            if (!_loopPath.TryGetValue(node, out var path) || path.Length == 0) return (string.Empty, 0);
            if (!_regions.TryGetValue(path[path.Length - 1], out var state)) return (string.Empty, 0);
            var iteration = checkpoint.RegionIterations.TryGetValue(state.PathKey, out var saved) ? saved : 0;
            return (state.PathKey, iteration);
        });

        // v3 起 PassEpoch 与 Attempt 同步；旧文档没有这个字段，保持 RuntimeEngine 铺好的 Attempt。
        if (checkpoint.PassEpoch > 0) _context.Attempt = checkpoint.PassEpoch;
        _redirectRegionPath = checkpoint.RedirectRegionPath;

        foreach (var entry in checkpoint.ActivationStates)
        {
            if (!_nodeByKey.TryGetValue(entry.Key, out var node)) continue;
            if (_states.ContainsKey(node)) _states[node] = (NodeActivationState)entry.Value;
        }

        RestoreExecutions(checkpoint);

        foreach (var arrival in checkpoint.EdgeBuffers)
        {
            if (!_buffers.TryGetValue(arrival.EdgeKey, out var buffer)) continue;
            if (!_edgeByKey.TryGetValue(arrival.EdgeKey, out var edge)) continue;
            buffer.Arrive(new EdgeArrival(
                arrival.Value,
                arrival.TokenId,
                arrival.RootTokenId,
                arrival.Iteration,
                arrival.PassEpoch,
                edge.Id,
                edge.Sender));
        }

        if (checkpoint.NextTokenId > _nextTokenId) _nextTokenId = checkpoint.NextTokenId;

        foreach (var entry in checkpoint.RegionIterations)
        {
            if (!_regionByPathKey.TryGetValue(entry.Key, out var state)) continue;

            state.Iteration = entry.Value;
            _view.SetLoopIteration(state.Region.Id, entry.Value);

            var anyPending = false;
            foreach (var node in state.Region.Body)
            {
                if (!_states.TryGetValue(node, out var activation) || IsTerminal(activation)) continue;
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
    }

    // 执行记录是恢复时的权威状态：Completed 且已投递的节点直接算完成；未投递的留待补投；
    // Pending/Failed 必须重驱，所以把可能被 ActivationStates 标成终态的节点放回 Inactive。
    private void RestoreExecutions(ExecutionCheckpoint checkpoint)
    {
        _executions.Clear();

        foreach (var entry in checkpoint.NodeExecutions)
        {
            if (!_nodeByKey.ContainsKey(entry.NodeKey)) continue;
            if (entry.RegionPath.Length > 0 && !_regionByPathKey.ContainsKey(entry.RegionPath)) continue;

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
            };
        }

        foreach (var record in _executions.Values)
        {
            if (record.PassEpoch != _context.Attempt) continue;
            if (!_nodeByKey.TryGetValue(record.NodeKey, out var node)) continue;

            switch (record.State)
            {
                case NodeExecutionState.Completed:
                    // 未投递的 Completed 恢复后要补投，先回到 Inactive 让调度重新看到它。
                    _states[node] = record.Published
                        ? NodeActivationState.Completed
                        : NodeActivationState.Inactive;
                    break;

                case NodeExecutionState.Skipped:
                    _states[node] = NodeActivationState.Skipped;
                    break;

                default:
                    if (IsTerminal(_states[node])) _states[node] = NodeActivationState.Inactive;
                    break;
            }
        }
    }

    private void EnrichCheckpoint(ExecutionCheckpoint checkpoint)
    {
        checkpoint.FormatVersion = ExecutionCheckpoint.CurrentFormatVersion;
        checkpoint.Mode = (int)_plan.Mode;
        checkpoint.EdgeShape = _plan.Edges.Select(edge => edge.Key).ToList();

        var activations = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var node in _nodes)
            if (_nodeKeys.TryGetValue(node, out var key))
                activations[key] = (int)_states[node];
        checkpoint.ActivationStates = activations;

        var arrivals = new List<EdgeArrivalCheckpoint>();
        foreach (var pair in _buffers)
        {
            foreach (var arrival in pair.Value.Snapshot())
            {
                arrivals.Add(new EdgeArrivalCheckpoint
                {
                    EdgeKey = pair.Key,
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
        foreach (var state in _regions.Values)
        {
            if (state.Iteration < 0) continue;
            iterations[state.PathKey] = state.Iteration;
        }
        checkpoint.RegionIterations = iterations;
        checkpoint.LoopIterations = new Dictionary<string, int>(StringComparer.Ordinal);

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
                Output = RuntimeContext.Normalize(record.Output, _nodeKeys),
                Published = record.Published,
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

        checkpoint.PassEpoch = _context.Attempt;
        checkpoint.RedirectRegionPath = _redirectRegionPath;

        checkpoint.NextTokenId = _nextTokenId;

        var inFlight = 0;
        foreach (var buffer in _buffers.Values) inFlight += buffer.Count;
        foreach (var state in _regions.Values) inFlight += state.BackArrivals.Count;
        checkpoint.TokensInFlight = inFlight;
    }

    // ── 顶层调度 ──────────────────────────────────────────────────────────

    private async Task RunSchedulerAsync(CancellationToken ct)
    {
        // 恢复出来的顶层记录先补投：Completed 未投递的产物重新落到出边，Skipped 节点补标死边，
        // 否则下游汇合会等一条永远不来的边。区域里的记录由各自区域帧处理。
        await ReplayRestoredTopLevelAsync(ct).ConfigureAwait(false);

        var ready = new List<ReadyItem>();
        var skips = new List<INodeComponent>();
        var regionSkips = new List<RegionRunState>();

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (AllTerminal()) return;

            ready.Clear();
            skips.Clear();
            regionSkips.Clear();
            var waiting = false;
            INodeComponent? deadlocked = null;

            foreach (var node in _nodes)
            {
                if (_loopPath.TryGetValue(node, out var path) && path.Length > 0) continue;
                var state = _states[node];
                if (IsTerminal(state)) continue;

                var decision = EvaluateJoin(_nodePlans[node], ignoreInactiveBackEdges: false);
                switch (decision.Outcome)
                {
                    case JoinOutcome.Ready:
                        ready.Add(new ReadyItem(node, _nodePlans[node].Order, _context.Attempt, ++_readySequence));
                        break;
                    case JoinOutcome.Skip:
                        skips.Add(node);
                        break;
                    case JoinOutcome.Deadlock:
                        deadlocked = node;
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

                var status = EvaluateRegionReadiness(state.Region);
                if (status == RegionReadiness.Ready) regionCandidates.Add(state);
                else if (status == RegionReadiness.Skip) regionSkips.Add(state);
                else waiting = true;
            }

            if (deadlocked is not null)
            {
                await FailRunAsync(
                    PlanDiagnosticCodes.DagDeadlock,
                    $"DagDeadlock: no progress is possible while '{deadlocked}' waits for an input that can never arrive.",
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
                    if (await RunRegionAsync(state, ct).ConfigureAwait(false) == RegionOutcome.Failed) return;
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
                foreach (var node in skips.OrderBy(node => _nodePlans[node].Order))
                    await SkipNodeAsync(node, "inactive input", ct).ConfigureAwait(false);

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
        foreach (var node in _nodes)
            if (!IsTerminal(_states[node])) return false;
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
            if (!IsSettledExecution(item.Node))
            {
                filtered.Add(item);
                continue;
            }

            await ReplaySettledExecutionAsync(item.Node, inRegion: false, ct).ConfigureAwait(false);
        }

        if (filtered.Count == 0) return true;
        ready = filtered;

        var cap = _runtime?.MaxParallelBranches ?? 0;
        if (cap <= 0) cap = ready.Count;
        if (cap <= 0) return true;

        for (var start = 0; start < ready.Count; start += cap)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = ready.GetRange(start, Math.Min(cap, ready.Count - start));
            var prepared = new List<PreparedDrive>(chunk.Count);

            foreach (var item in chunk)
            {
                var plan = _nodePlans[item.Node];
                if (!CheckDriveLimits(item.Node)) return false;

                var decision = EvaluateJoin(plan, ignoreInactiveBackEdges: false);
                var drive = TakeInputs(plan, decision, seedHeader: false);
                BeginExecution(drive);
                _states[item.Node] = NodeActivationState.Running;
                SetViewState(item.Node, NodeActivationState.Running);

                await RuntimeEngine.ObserveComponentAsync(_context, PipelineObservationKind.DagNodeReady, item.Node, plan.Order);
                if (plan.Incoming.Count > 1)
                    await RuntimeEngine.ObserveComponentAsync(
                        _context, PipelineObservationKind.DagJoinSatisfied, item.Node, decision.ReadyEdgeIds);

                prepared.Add(drive);
            }

            if (prepared.Count == 1)
            {
                var drive = prepared[0];
                SetSequentialDrive(drive);
                var result = await _driver
                    .DriveAsync(drive.Node, null, _context, DriverPlan(drive.Plan), ct)
                    .ConfigureAwait(false);

                var applied = await ApplyAsync(drive, result, inRegion: false, ct).ConfigureAwait(false);
                FinishExecution(drive, result.Value);
                if (!applied) return false;
            }
            else
            {
                var branches = new BranchRuntimeContext[prepared.Count];
                var tasks = new Task<NodeDriveResult>[prepared.Count];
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
                    tasks[i] = _driver.DriveAsync(
                        prepared[i].Node, null, branches[i], DriverPlan(prepared[i].Plan), ct);
                }

                var results = await Task.WhenAll(tasks).ConfigureAwait(false);

                for (var i = 0; i < prepared.Count; i++)
                {
                    // 确定性应用：按启动顺序，不按完成顺序。
                    _context.RegisterOutput(prepared[i].Node, results[i].Value);
                    var applied = await ApplyAsync(prepared[i], results[i], inRegion: false, ct).ConfigureAwait(false);
                    FinishExecution(prepared[i], results[i].Value);
                    if (!applied) return false;
                    if (_redirectPending) break;
                }

                if (!_redirectPending && prepared.Count > 0)
                {
                    RuntimeEngine.SetResult(_context, results[prepared.Count - 1].Value);
                    _context.CurrentOrder = prepared[prepared.Count - 1].Plan.Order;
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

    private PreparedDrive TakeInputs(NodePlan plan, JoinDecision decision, bool seedHeader)
    {
        var arrivals = new List<EdgeArrival>();
        if (!seedHeader && decision.ReadyEdgeIds is { Count: > 0 } ids)
        {
            foreach (var id in ids)
            {
                if (!_edgeKeyById.TryGetValue(id, out var key)) continue;
                if (_buffers[key].TryTake(out var arrival)) arrivals.Add(arrival);
            }
        }

        NodeInput input;
        if (seedHeader || plan.Incoming.Count == 0)
        {
            // 入口种子：有 seed 时是一个单到达，没有时是空输入。
            input = _seed is null
                ? NodeInput.Empty
                : NodeInput.Single(new InputArrival(value: _seed));
        }
        else if (plan.Incoming.Count == 1)
        {
            // 声明只有一个输入 ⇒ 单输入形状；没有到达时是空输入。
            input = arrivals.Count == 0
                ? NodeInput.Empty
                : NodeInput.Single(ToArrival(arrivals[0]));
        }
        else
        {
            // 声明多个输入 ⇒ 汇合形状固定；即使只有 0 或 1 个到达，Many 也不折叠。
            var mapped = new List<InputArrival>(arrivals.Count);
            foreach (var arrival in arrivals) mapped.Add(ToArrival(arrival));
            input = NodeInput.Many(mapped, declaredCount: plan.Incoming.Count);
        }

        // 条件边的编译期掩码随输入一起交给节点；运行时到达/死亡位图仍是执行器自己的状态。
        input = input with { Activation = plan.Activation };

        var token = arrivals.Count > 0
            ? new WorkflowToken(
                arrivals[0].TokenId, arrivals[0].RootTokenId, arrivals[0].Iteration, arrivals[0].PassEpoch,
                arrivals[0].EdgeId, arrivals[0].SourceNode)
            : NewEntryToken();

        return new PreparedDrive(plan.Node, plan, input, token);
    }

    // 边到达 → 节点输入到达：来源、边键、循环迭代与 token 都随到达带过去。
    private InputArrival ToArrival(EdgeArrival arrival)
    {
        var edgeKey = _edgeKeyById.TryGetValue(arrival.EdgeId, out var key) ? key : string.Empty;
        var isBackEdge = _edgeByKey.TryGetValue(edgeKey, out var edge) && edge.IsBackEdge;

        return new InputArrival(
            source: arrival.SourceNode,
            edgeId: arrival.EdgeId,
            edgeKey: edgeKey,
            value: arrival.Value,
            token: new WorkflowToken(
                arrival.TokenId, arrival.RootTokenId, arrival.Iteration, arrival.PassEpoch,
                arrival.EdgeId, arrival.SourceNode),
            iteration: arrival.Iteration,
            isBackEdge: isBackEdge);
    }

    private void SetSequentialDrive(PreparedDrive drive)
    {
        // 报告级别按每次驱动重置：上一个节点的 Error()/Warn() 不能影响这一个。
        _context.RedirectRequested = false;
        RuntimeEngine.SetInput(_context, drive.Input);
    }

    // 运行必须停止时返回 false（失败或已应用重定向）。
    private async Task<bool> ApplyAsync(
        PreparedDrive drive, NodeDriveResult result, bool inRegion, CancellationToken ct)
    {
        var value = result.Value;
        var clean = result.Error is null &&
                    result.ReportedLevel is null or ExecutionReportLevel.Warning;

        if (!clean)
        {
            var outcome = await ResolveRedirectAsync(drive, result, inRegion, ct).ConfigureAwait(false);
            if (inRegion && outcome != RedirectOutcome.Accepted) outcome = RedirectOutcome.EndFlow;

            switch (outcome)
            {
                case RedirectOutcome.Accepted:
                    _states[drive.Node] = NodeActivationState.Inactive;
                    SetViewState(drive.Node, NodeActivationState.Inactive);
                    // 区域里的接受是「重开该区域」：当前帧归零后由 RunRegionAsync 重来。
                    return !inRegion;

                case RedirectOutcome.EndFlow:
                    _states[drive.Node] = NodeActivationState.Failed;
                    SetViewState(drive.Node, NodeActivationState.Failed);
                    await FailRunAsync(
                        null,
                        "Node reported an error and no redirect contract placed the run; the flow ends.",
                        drive.Node,
                        ct).ConfigureAwait(false);
                    return false;

                default:
                    // 拒绝回答或目标非法：值照常往下走，与结构化契约一致。
                    break;
            }
        }

        _states[drive.Node] = NodeActivationState.Completed;
        SetViewState(drive.Node, NodeActivationState.Completed);
        RuntimeEngine.SetResult(_context, value);
        _context.CurrentOrder = drive.Plan.Order;

        // 按应用顺序重新登记：并行批次要留下与顺序运行相同的产物顺序。
        _context.RegisterOutput(drive.Node, value);

        if (inRegion)
            await PublishRegionNodeAsync(drive.Plan, value, drive.Token, ct).ConfigureAwait(false);
        else
            await PublishAsync(drive.Plan, value, drive.Token, ct).ConfigureAwait(false);

        return !_redirectPending;
    }

    // ── 边投递 ────────────────────────────────────────────────────────────

    private async Task PublishAsync(NodePlan plan, object? value, WorkflowToken token, CancellationToken ct)
    {
        if (plan.Outgoing.Count == 0) return;

        var (hasRouter, routeKey) = await ResolveRouteKeyAsync(plan, value, ct).ConfigureAwait(false);

        foreach (var edge in plan.Outgoing)
        {
            var active = await IsEdgeActiveAsync(edge, value, hasRouter, routeKey, ct).ConfigureAwait(false);
            var buffer = _buffers[edge.Key];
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
        NodePlan plan, object? value, WorkflowToken token, CancellationToken ct)
    {
        var (hasRouter, routeKey) = await ResolveRouteKeyAsync(plan, value, ct).ConfigureAwait(false);

        foreach (var edge in plan.Outgoing)
        {
            var active = await IsEdgeActiveAsync(edge, value, hasRouter, routeKey, ct).ConfigureAwait(false);

            // 回边只喂它所属区域：同一 header 的多条回边合并成同一区域，迭代号取该区域的下一轮。
            if (edge.IsBackEdge)
            {
                if (active)
                {
                    var owner = OwnerRegion(edge);
                    var next = NewToken(token, edge, owner.Iteration + 1);
                    owner.BackArrivals.Add(new EdgeArrival(
                        value,
                        next.TokenId,
                        next.RootTokenId,
                        next.Iteration,
                        _context.Attempt,
                        edge.Id,
                        edge.Sender));
                }
                continue;
            }

            // 接收方在当前区域、任一活动祖先区域或它们的后代体里：立刻投递，祖先调度器随后消费。
            if (IsInActiveRegion(edge.Receiver))
            {
                var buffer = _buffers[edge.Key];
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

    private async Task<(bool HasRouter, object? Key)> ResolveRouteKeyAsync(
        NodePlan plan, object? value, CancellationToken ct)
    {
        if (!plan.Outgoing.Any(edge => edge.RouteKey is not null)) return (false, null);

        var signal = new RuntimeResolveRouteKeySignal(value);
        try
        {
            var response = await RuntimeEngine.SignalPortOf(_context)
                .SendAsync(plan.Node, signal, RuntimeEngine.RuntimeSignalContext(signal, plan.Node, _context), ct)
                .ConfigureAwait(false);
            return (true, response.Handled ? response.Value : null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return (true, null);
        }
    }

    private async Task<bool> IsEdgeActiveAsync(
        PlanEdge edge, object? value, bool hasRouter, object? routeKey, CancellationToken ct)
    {
        if (edge.RouteKey is not null)
            return hasRouter && Equals(routeKey, edge.RouteKey);

        // 回边总要问一次：它是常规循环守卫，未处理默认继续。
        if (edge.RequiresRuntimeValidation || edge.IsBackEdge)
        {
            if (edge.SenderSlot is null || edge.ReceiverSlot is null) return true;

            var signal = new RuntimeValidateEdgeSignal(edge.SenderSlot, edge.ReceiverSlot, value);
            var access = new PlanAccessContext(edge.SenderSlot, edge.ReceiverSlot, value);
            var engineContext = new EngineSignalContext(
                signal,
                edge.Sender,
                access,
                null,
                _context,
                value,
                RuntimeEngine.RuntimeSignalContext(signal, edge.Sender, _context).Publisher);

            try
            {
                var response = await RuntimeEngine.SignalPortOf(_context)
                    .SendAsync(edge.Sender, signal, engineContext, ct)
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

    private JoinDecision EvaluateJoin(NodePlan plan, bool ignoreInactiveBackEdges)
    {
        if (plan.Incoming.Count == 0)
            return new JoinDecision(JoinOutcome.Ready, NoEdges);

        var words = (plan.Incoming.Count + 63) / 64;
        var arrived = new ulong[words];
        var dead = new ulong[words];
        var values = new Dictionary<int, object?>();
        var token = new WorkflowToken(-1, -1, 0, _context.Attempt, -1, null);

        for (var i = 0; i < plan.Incoming.Count; i++)
        {
            var edge = plan.Incoming[i];
            var buffer = _buffers[edge.Key];
            if (buffer.TryPeek(out var arrival))
            {
                arrived[i >> 6] |= 1UL << (i & 63);
                values[edge.Id] = arrival.Value;
                if (token.TokenId < 0)
                    token = new WorkflowToken(
                        arrival.TokenId, arrival.RootTokenId, arrival.Iteration, arrival.PassEpoch,
                        arrival.EdgeId, arrival.SourceNode);
            }
            else if (buffer.IsDead || (ignoreInactiveBackEdges && edge.IsBackEdge))
            {
                // 第一轮里还没到达的回边视为未激活：入口边先让 header 跑起来，回边只负责后续轮次。
                dead[i >> 6] |= 1UL << (i & 63);
            }
        }

        var policy = _runtime?.JoinPolicy ?? JoinPolicies.For(plan.JoinPolicy);
        return policy.Decide(new JoinContext(plan, token, plan.Incoming, arrived, dead, values));
    }

    // ── 跳过 ──────────────────────────────────────────────────────────────

    private async Task SkipNodeAsync(INodeComponent node, string reason, CancellationToken ct)
    {
        _states[node] = NodeActivationState.Skipped;
        SetViewState(node, NodeActivationState.Skipped);
        RecordSkipped(node);
        await RuntimeEngine.ObserveComponentAsync(_context, PipelineObservationKind.DagNodeSkipped, node, message: reason);
        await RuntimeEngine.ObserveComponentAsync(_context, PipelineObservationKind.NodeSkipped, node, message: reason);

        foreach (var edge in _nodePlans[node].Outgoing)
            _buffers[edge.Key].MarkDead();

        if (_services?.CheckpointStore is not null)
            await RuntimeEngine.SaveCheckpointAsync(_services, _state, _context, ct, force: true)
                .ConfigureAwait(false);
    }

    private async Task SkipRegionAsync(RegionRunState state, CancellationToken ct)
    {
        var region = state.Region;
        state.Finished = true;
        state.Prepared = true;

        foreach (var node in region.Body)
        {
            _states[node] = NodeActivationState.Skipped;
            SetViewState(node, NodeActivationState.Skipped);
            RecordSkipped(node);
            await RuntimeEngine.ObserveComponentAsync(_context, PipelineObservationKind.NodeSkipped, node, message: "inactive loop region");

            foreach (var edge in _nodePlans[node].Outgoing)
            {
                if (edge.IsBackEdge) continue;
                if (_regionBodySets[region.Id].Contains(edge.Receiver)) continue;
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

    private RegionReadiness EvaluateRegionReadiness(LoopRegion region)
    {
        var body = _regionBodySets[region.Id];

        var anyArrived = false;
        foreach (var edge in _plan.Edges)
        {
            if (!body.Contains(edge.Receiver) || body.Contains(edge.Sender)) continue;

            var buffer = _buffers[edge.Key];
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

    private bool HasAnyEntryEdge(LoopRegion region)
    {
        var body = _regionBodySets[region.Id];
        foreach (var edge in _plan.Edges)
            if (body.Contains(edge.Receiver) && !body.Contains(edge.Sender)) return true;
        return false;
    }

    private async Task<RegionOutcome> RunRegionAsync(RegionRunState state, CancellationToken ct)
    {
        _regionStack.Add(state);
        if (!_regionEntryEdges.ContainsKey(state.Region.Id))
            _regionEntryEdges[state.Region.Id] = CaptureRegionEntryEdges(state.Region);

        try
        {
            if (!state.Prepared)
            {
                var start = state.Resumed && state.Iteration >= 0 ? state.Iteration : 0;
                await PrepareRegionIterationAsync(state, start, seed: null, ct).ConfigureAwait(false);
                if (_limitFailure is { } prepareLimit)
                {
                    await FailRunAsync(LimitCode(prepareLimit), prepareLimit, state.Region.Header, ct).ConfigureAwait(false);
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
                    _context, PipelineObservationKind.DagLoopIterationStarted, state.Region.Header, state.Iteration);

                if (!await DriveRegionIterationAsync(state, ct).ConfigureAwait(false))
                {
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
                                await FailRunAsync(LimitCode(restartLimit), restartLimit, state.Region.Header, ct).ConfigureAwait(false);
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
                            state.Region.Header,
                            ct).ConfigureAwait(false);
                    return RegionOutcome.Failed;
                }

                var backActive = state.BackArrivals.Count > 0;
                var token = new WorkflowToken(
                    backActive ? state.BackArrivals[0].TokenId : -1,
                    backActive ? state.BackArrivals[0].RootTokenId : -1,
                    state.Iteration,
                    _context.Attempt,
                    -1,
                    state.Region.Header);

                var decision = LoopPolicies.Decide(
                    state.Region, state.Iteration, backActive, _runtime?.LoopPolicy, token);
                await RuntimeEngine.ObserveComponentAsync(
                    _context, PipelineObservationKind.DagLoopIterationCompleted, state.Region.Header, state.Iteration);

                if (decision.Kind == LoopDecisionKind.Fail)
                {
                    await FailRunAsync(
                        PlanDiagnosticCodes.GraphIterationLimitExceeded,
                        "GraphIterationLimitExceeded: " + (decision.Reason ?? "the loop iteration cap was reached."),
                        state.Region.Header,
                        ct).ConfigureAwait(false);
                    return RegionOutcome.Failed;
                }

                if (decision.Kind == LoopDecisionKind.Exit)
                {
                    state.BackArrivals.Clear();
                    await PublishRegionExitAsync(state, state.Iteration, ct).ConfigureAwait(false);
                    foreach (var node in state.Region.Body)
                    {
                        if (IsTerminal(_states[node])) continue;
                        _states[node] = NodeActivationState.Completed;
                        SetViewState(node, NodeActivationState.Completed);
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
                    await FailRunAsync(PlanDiagnosticCodes.TokenOverflow, overflow, state.Region.Header, ct).ConfigureAwait(false);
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
        var body = _regionBodySets[region.Id];
        state.Iteration = iteration;

        // 新一轮开始：上一轮及更早的执行记录作废；后代区域会被一并重置，它们的记录全部丢掉。
        // 检查点因此只保留每个活动区域当前轮次的记录。
        PruneExecutionRecords(state, iteration);

        foreach (var node in region.Body)
        {
            _states[node] = NodeActivationState.Inactive;
            SetViewState(node, NodeActivationState.Inactive);
        }

        // 区域体内的边全部归零：后代区域的内部边也在内，所以外层的下一轮会让每个子区域重新开始。
        foreach (var edge in _plan.Edges)
        {
            if (!body.Contains(edge.Sender) || !body.Contains(edge.Receiver)) continue;
            _buffers[edge.Key].Reset();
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
            foreach (var edge in _plan.Edges)
            {
                if (!body.Contains(edge.Receiver) || body.Contains(edge.Sender)) continue;
                if (!_buffers[edge.Key].HasArrival) _buffers[edge.Key].MarkDead();
            }
        }

        if (seed is not null)
        {
            foreach (var arrival in seed)
            {
                if (!_edgeKeyById.TryGetValue(arrival.EdgeId, out var key)) continue;
                Deliver(
                    _buffers[key],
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
        var direct = new List<INodeComponent>();
        foreach (var node in region.Body)
        {
            if (!_loopPath.TryGetValue(node, out var path) || path.Length == 0) continue;
            if (path[path.Length - 1] != region.Id) continue;
            direct.Add(node);
        }
        direct.Sort((left, right) => _nodePlans[left].Order.CompareTo(_nodePlans[right].Order));

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            // 恢复出来的本轮记录先落入状态：Completed 不重驱（未投递的补投），Skipped 补标死边。
            var replayed = false;
            foreach (var node in direct)
            {
                if (await ReplaySettledExecutionIfChangedAsync(node, inRegion: true, ct).ConfigureAwait(false))
                    replayed = true;
            }

            if (replayed) continue;

            var ready = new List<(INodeComponent Node, bool SeedHeader)>();
            var skips = new List<INodeComponent>();

            foreach (var node in direct)
            {
                if (IsTerminal(_states[node])) continue;

                var plan = _nodePlans[node];
                var isHeader = ReferenceEquals(node, region.Header);
                var ignoreInactiveBackEdges = isHeader && state.Iteration == 0;
                var decision = EvaluateJoin(plan, ignoreInactiveBackEdges);

                // 闭合区域（header 只有回边）在第一轮由运行种子启动；嵌套区域只由外层入口边投递启动。
                var seedHeader = isHeader &&
                                 state.Iteration == 0 &&
                                 region.ParentId < 0 &&
                                 !HasNonBackIncoming(plan) &&
                                 !HasArrival(plan);

                if (seedHeader && decision.Outcome is JoinOutcome.Wait or JoinOutcome.Skip)
                {
                    ready.Add((node, true));
                    continue;
                }

                switch (decision.Outcome)
                {
                    case JoinOutcome.Ready:
                        ready.Add((node, false));
                        break;
                    case JoinOutcome.Skip:
                        skips.Add(node);
                        break;
                    case JoinOutcome.Deadlock:
                        ready.Add((node, false));   // a region re-evaluates; a dead input is handled by quiescence
                        break;
                    default:
                        break;
                }
            }

            if (ready.Count > 0)
            {
                var (node, seedHeader) = ready[0];
                var plan = _nodePlans[node];
                if (!CheckDriveLimits(node)) return false;

                var decision = seedHeader
                    ? new JoinDecision(JoinOutcome.Ready, NoEdges)
                    : EvaluateJoin(plan, ignoreInactiveBackEdges: ReferenceEquals(node, region.Header) && state.Iteration == 0);
                var drive = TakeInputs(plan, decision, seedHeader);
                BeginExecution(drive);

                _states[node] = NodeActivationState.Running;
                SetViewState(node, NodeActivationState.Running);
                await RuntimeEngine.ObserveComponentAsync(_context, PipelineObservationKind.DagNodeReady, node, plan.Order);
                if (plan.Incoming.Count > 1)
                    await RuntimeEngine.ObserveComponentAsync(
                        _context, PipelineObservationKind.DagJoinSatisfied, node, decision.ReadyEdgeIds);

                SetSequentialDrive(drive);
                var result = await _driver
                    .DriveAsync(node, null, _context, DriverPlan(plan), ct)
                    .ConfigureAwait(false);

                var applied = await ApplyAsync(drive, result, inRegion: true, ct).ConfigureAwait(false);
                FinishExecution(drive, result.Value);
                if (!applied) return false;

                // 迭代内的保存点：Completed 记录与边缓冲已一致，恢复能从这里接上。
                if (_services?.CheckpointStore is not null)
                    await RuntimeEngine.SaveCheckpointAsync(_services, _state, _context, ct)
                        .ConfigureAwait(false);
                continue;
            }

            if (skips.Count > 0)
            {
                foreach (var node in skips.OrderBy(node => _nodePlans[node].Order))
                    await SkipRegionBodyNodeAsync(state, node, ct).ConfigureAwait(false);
                continue;
            }

            // 子区域按 RegionOrder 依次检查：能进入就递归运行到它退出，再回到本轮的直接节点。
            var progressed = false;
            if (_childRegions.TryGetValue(region.Id, out var children))
            {
                foreach (var child in children)
                {
                    if (child.Finished) continue;

                    var status = EvaluateRegionReadiness(child.Region);
                    if (child.Resumed || status == RegionReadiness.Ready)
                    {
                        var outcome = await RunRegionAsync(child, ct).ConfigureAwait(false);
                        if (outcome == RegionOutcome.Failed) return false;
                        // 重定向目标是祖先：子帧只负责把控制权往上传，由祖先帧重置并重开。
                        if (outcome == RegionOutcome.RestartAncestor) return false;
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

    private async Task SkipRegionBodyNodeAsync(RegionRunState state, INodeComponent node, CancellationToken ct)
    {
        _states[node] = NodeActivationState.Skipped;
        SetViewState(node, NodeActivationState.Skipped);
        RecordSkipped(node);
        await RuntimeEngine.ObserveComponentAsync(_context, PipelineObservationKind.NodeSkipped, node, message: "inactive in iteration");

        foreach (var edge in _nodePlans[node].Outgoing)
        {
            if (edge.IsBackEdge) continue;
            if (IsInActiveRegion(edge.Receiver))
                _buffers[edge.Key].MarkDead();
            else
                StashExternal(edge.Id, false, null, default);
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

        var body = _regionBodySets[state.Region.Id];
        foreach (var edge in _plan.Edges)
        {
            if (!body.Contains(edge.Sender) || body.Contains(edge.Receiver)) continue;
            if (IsInActiveRegion(edge.Receiver)) continue;

            if (state.ExternalOutputs.TryGetValue(edge.Id, out var output) && output.Active)
                Deliver(_buffers[edge.Key], NewToken(output.Token, edge, iteration), output.Value);
            else
                _buffers[edge.Key].MarkDead();
        }

        state.ExternalOutputs.Clear();
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private bool HasArrival(NodePlan plan)
    {
        foreach (var edge in plan.Incoming)
            if (_buffers[edge.Key].HasArrival) return true;
        return false;
    }

    private static bool HasNonBackIncoming(NodePlan plan)
    {
        foreach (var edge in plan.Incoming)
            if (!edge.IsBackEdge) return true;
        return false;
    }

    private int RegionOrder(RegionRunState state)
    {
        var min = int.MaxValue;
        foreach (var node in state.Region.Body)
            if (_nodePlans.TryGetValue(node, out var plan))
                min = Math.Min(min, plan.Order);
        return min;
    }

    private IEnumerable<RegionRunState> DescendantRegions(RegionRunState state)
    {
        if (!_childRegions.TryGetValue(state.Region.Id, out var children)) yield break;
        foreach (var child in children)
        {
            yield return child;
            foreach (var descendant in DescendantRegions(child)) yield return descendant;
        }
    }

    private RegionRunState OwnerRegion(PlanEdge edge)
    {
        if (edge.LoopRegionId >= 0 && _regions.TryGetValue(edge.LoopRegionId, out var owner)) return owner;
        if (_regionStack.Count > 0) return _regionStack[_regionStack.Count - 1];

        // 归档计划没带 ownership 时按边表反查，保证回边总能找到唯一区域。
        foreach (var state in _regions.Values)
            foreach (var backEdge in state.Region.BackEdges)
                if (backEdge.Id == edge.Id) return state;

        return _regions.Values.First();
    }

    private int IterationForEdge(PlanEdge edge)
    {
        if (_loopPath.TryGetValue(edge.Sender, out var path) && path.Length > 0 &&
            _regions.TryGetValue(path[path.Length - 1], out var innermost) && innermost.Iteration >= 0)
            return innermost.Iteration;
        return 0;
    }

    private bool IsInActiveRegion(INodeComponent node)
    {
        for (var i = _regionStack.Count - 1; i >= 0; i--)
            if (_regionBodySets[_regionStack[i].Region.Id].Contains(node)) return true;
        return false;
    }

    private void StashExternal(int edgeId, bool active, object? value, WorkflowToken token)
    {
        if (_regionStack.Count == 0)
        {
            if (_edgeKeyById.TryGetValue(edgeId, out var key)) _buffers[key].MarkDead();
            return;
        }

        _regionStack[0].ExternalOutputs[edgeId] = (active, value, token);
    }

    private void PublishInactiveEdge(PlanEdge edge)
    {
        if (IsInActiveRegion(edge.Receiver)) _buffers[edge.Key].MarkDead();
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

    private enum RedirectOutcome { Continue, Accepted, EndFlow }

    private async Task<RedirectOutcome> ResolveRedirectAsync(
        PreparedDrive drive, NodeDriveResult result, bool inRegion, CancellationToken ct)
    {
        var signal = new ResolveRedirectSignal(_context);
        EngineSignalResponse<INodeComponent?> response;
        try
        {
            response = await RuntimeEngine.SignalPortOf(_context)
                .SendAsync(drive.Node, signal, RuntimeEngine.RuntimeSignalContext(signal, drive.Node, _context), ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return RedirectOutcome.EndFlow;
        }

        if (response.Handled)
        {
            var target = response.Value;
            if (target is null) return RedirectOutcome.Continue;
            return await TryAcceptRedirectAsync(drive, target, inRegion, ct).ConfigureAwait(false)
                ? RedirectOutcome.Accepted
                : RedirectOutcome.Continue;
        }

        if (_runtime?.HostRedirect is not { } host) return RedirectOutcome.EndFlow;

        INodeComponent? hostTarget;
        try
        {
            hostTarget = host(_context, drive.Node);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return RedirectOutcome.EndFlow;
        }

        if (hostTarget is null) return RedirectOutcome.EndFlow;
        if (!await TryAcceptRedirectAsync(drive, hostTarget, inRegion, ct).ConfigureAwait(false))
            return RedirectOutcome.EndFlow;
        return RedirectOutcome.Accepted;
    }

    // 目标先按「所在区域」过滤：只有失败节点所在的最内层区域或它的祖先可以重开。
    // 目标与失败节点都在循环外时，退回 acyclic 的支配点规则（支配集建在前向骨架上，回边不参与）。
    private async Task<bool> TryAcceptRedirectAsync(
        PreparedDrive drive, INodeComponent target, bool inRegion, CancellationToken ct)
    {
        if (!_nodePlans.TryGetValue(target, out var targetPlan) || targetPlan.Order < 0)
        {
            _context.Log($"Redirect target '{target.GetType().Name}' is not part of this plan; ignored.");
            await RuntimeEngine.ObserveComponentAsync(
                _context, PipelineObservationKind.RedirectRejected, drive.Node, target).ConfigureAwait(false);
            return false;
        }

        var targetPath = _loopPath.TryGetValue(target, out var foundTarget) ? foundTarget : Array.Empty<int>();
        var failingPath = _loopPath.TryGetValue(drive.Node, out var foundFailing) ? foundFailing : Array.Empty<int>();

        if (targetPath.Length > 0)
            return await TryAcceptRegionRedirectAsync(drive, target, targetPath, failingPath, inRegion, ct)
                .ConfigureAwait(false);

        if (failingPath.Length > 0)
        {
            await RejectCyclicRedirectAsync(
                drive, target,
                $"[failing-region={RegionPathText(failingPath)}] " +
                "the target is not inside a loop region, so it has no header to restart; " +
                "a cyclic plan cannot jump out of an active region.").ConfigureAwait(false);
            return false;
        }

        return await TryAcceptAcyclicRedirectAsync(drive, target, targetPlan, ct).ConfigureAwait(false);
    }

    // 被接受的循环目标是目标区域自身，或其祖先；映射到该区域的 header，从第 0 轮重开。
    private async Task<bool> TryAcceptRegionRedirectAsync(
        PreparedDrive drive, INodeComponent target, int[] targetPath, int[] failingPath,
        bool inRegion, CancellationToken ct)
    {
        var targetRegionId = targetPath[targetPath.Length - 1];
        if (!_regions.TryGetValue(targetRegionId, out var state))
        {
            await RejectCyclicRedirectAsync(
                drive, target, "the target region has no runtime state.").ConfigureAwait(false);
            return false;
        }

        if (Array.IndexOf(failingPath, targetRegionId) < 0)
        {
            await RejectCyclicRedirectAsync(
                drive, target,
                $"[target-region={state.PathKey}] [failing-region={RegionPathText(failingPath)}] " +
                "the target region is not the failing node's region or an ancestor of it.").ConfigureAwait(false);
            return false;
        }

        var header = state.Region.Header;
        if (!_nodePlans.TryGetValue(header, out var headerPlan) || headerPlan.Order < 0)
        {
            await RejectCyclicRedirectAsync(
                drive, target,
                "the target region has no usable header.").ConfigureAwait(false);
            return false;
        }

        if (!await TryConsumeRedirectCapAsync(drive, header).ConfigureAwait(false)) return false;

        _context.Attempt++;
        _context.ActiveRedirectTarget = headerPlan.Order;
        await RuntimeEngine.ObserveComponentAsync(
            _context, PipelineObservationKind.RedirectAccepted, drive.Node, header).ConfigureAwait(false);

        _redirectRegionPath = state.PathKey;
        await ResetRegionSubtreeAsync(state, ct).ConfigureAwait(false);

        if (inRegion) _restartRegion = state;
        else _redirectPending = true;

        return true;
    }

    private async Task<bool> TryAcceptAcyclicRedirectAsync(
        PreparedDrive drive, INodeComponent target, NodePlan targetPlan, CancellationToken ct)
    {
        if (targetPlan.Order >= drive.Plan.Order ||
            _dominators is null ||
            !_dominators.TryGetValue(drive.Node, out var dominators) ||
            !dominators.Contains(target))
        {
            _context.Log($"Redirect target '{target.GetType().Name}' is not a dominator of the failing node; ignored.");
            await RuntimeEngine.ObserveComponentAsync(
                _context, PipelineObservationKind.RedirectRejected, drive.Node, target).ConfigureAwait(false);
            return false;
        }

        if (!await TryConsumeRedirectCapAsync(drive, target).ConfigureAwait(false)) return false;

        _context.Attempt++;
        _context.ActiveRedirectTarget = targetPlan.Order;
        await RuntimeEngine.ObserveComponentAsync(
            _context, PipelineObservationKind.RedirectAccepted, drive.Node, target).ConfigureAwait(false);

        await ResetDominatedSuffixAsync(target, targetPlan.Order, ct).ConfigureAwait(false);
        _redirectPending = true;
        return true;
    }

    // 诊断里点名最内层区域的路径键；区域外的节点没有路径，用固定文本表示。
    private string RegionPathText(IReadOnlyList<int> path)
    {
        if (path.Count == 0) return "(outside every loop)";
        var id = path[path.Count - 1];
        return _regions.TryGetValue(id, out var state) ? state.PathKey : "#" + id;
    }

    private async Task RejectCyclicRedirectAsync(
        PreparedDrive drive, INodeComponent target, string reason)
    {
        var message = PlanDiagnosticCodes.RedirectUnsupported + ": " + reason;
        _context.Log($"Redirect to '{target.GetType().Name}' was rejected: {reason}");
        await RuntimeEngine.ObserveComponentAsync(
            _context, PipelineObservationKind.RedirectRejected, drive.Node, target, message).ConfigureAwait(false);
    }

    private async Task<bool> TryConsumeRedirectCapAsync(PreparedDrive drive, INodeComponent target)
    {
        _redirects++;
        if (_redirects <= MaxRedirects) return true;

        _context.Log($"Redirected more than {MaxRedirects} times. Aborting.");
        await RuntimeEngine.ObserveComponentAsync(
            _context, PipelineObservationKind.RedirectLimitExceeded, drive.Node, target).ConfigureAwait(false);
        _limitFailure ??= $"Redirected more than {MaxRedirects} times. Aborting.";
        return false;
    }

    // 第一次进入区域时哪些入口边带着到达值；重开时按这份记录重投，条件未选中的入口不会复活。
    private List<string> CaptureRegionEntryEdges(LoopRegion region)
    {
        var body = _regionBodySets[region.Id];
        var keys = new List<string>();

        foreach (var edge in _plan.Edges)
        {
            if (!body.Contains(edge.Receiver) || body.Contains(edge.Sender)) continue;
            if (_buffers[edge.Key].HasArrival) keys.Add(edge.Key);
        }

        return keys;
    }

    // 区域重开：区域外上游的产物保留并重新投递到入口边；区域内（含后代）的状态与缓冲全部归零。
    // 区域栈回卷到目标区域本身；更深的帧由 RunRegionAsync 从内向外用 RestartAncestor 退出。
    private async Task ResetRegionSubtreeAsync(RegionRunState state, CancellationToken ct)
    {
        var region = state.Region;
        var body = _regionBodySets[region.Id];

        foreach (var node in region.Body)
        {
            _states[node] = NodeActivationState.Inactive;
            SetViewState(node, NodeActivationState.Inactive);
        }

        foreach (var edge in _plan.Edges)
        {
            if (!body.Contains(edge.Sender) || !body.Contains(edge.Receiver)) continue;
            _buffers[edge.Key].Reset();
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

        DropExecutionRecords(region);

        // 子树节点暂存在最外层区域的外部产物属于被作废的这一趟；不删的话区域退出时会投递旧值。
        if (_regionStack.Count > 0)
        {
            var external = _regionStack[0].ExternalOutputs;
            foreach (var edge in _plan.Edges)
                if (body.Contains(edge.Sender) && !IsInActiveRegion(edge.Receiver))
                    external.Remove(edge.Id);
        }

        var depth = _regionStack.IndexOf(state);
        if (depth >= 0 && depth + 1 < _regionStack.Count)
            _regionStack.RemoveRange(depth + 1, _regionStack.Count - depth - 1);

        // 入口边：第一次进入区域时记下的活跃外部边。被跳过或条件未选中的边重开后仍不投递。
        var entryEdges = _regionEntryEdges.TryGetValue(region.Id, out var recorded)
            ? new HashSet<string>(recorded, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

        foreach (var edge in _plan.Edges)
        {
            if (!body.Contains(edge.Receiver) || body.Contains(edge.Sender)) continue;

            var buffer = _buffers[edge.Key];
            buffer.Reset();

            if (!entryEdges.Contains(edge.Key) || !TryGetPreserved(edge.Sender, out var value))
            {
                buffer.MarkDead();
                continue;
            }

            var token = new WorkflowToken(
                ++_nextTokenId, _nextTokenId, 0, _context.Attempt, edge.Id, edge.Sender);
            Deliver(buffer, token, value);
        }

        state.BackArrivals.Clear();
        state.ExternalOutputs.Clear();
        state.Finished = false;
        state.Resumed = false;
        state.Prepared = false;
        state.Iteration = 0;
        _view.SetLoopIteration(region.Id, 0);
        await Task.CompletedTask.ConfigureAwait(false);
    }

    // 区域重开：目标子树（含后代）的旧执行记录全部作废。epoch 已经加一，旧键本来就匹配不上；
    // 这里显式删掉是给检查点减负，也避免同一趟里残留旧记录。
    private void DropExecutionRecords(LoopRegion region)
    {
        if (!_regionBodySets.TryGetValue(region.Id, out var body)) return;

        List<string>? stale = null;
        foreach (var pair in _executions)
        {
            if (_nodeByKey.TryGetValue(pair.Value.NodeKey, out var node) && body.Contains(node))
                (stale ??= []).Add(pair.Key);
        }

        // 区域体重叠时按节点集合已覆盖；再按路径前缀兜底，保证后代路径一定被清掉。
        if (_regions.TryGetValue(region.Id, out var state))
        {
            var prefix = state.PathKey;
            foreach (var pair in _executions)
            {
                var path = pair.Value.RegionPath;
                if (path.Length == 0) continue;
                if (!path.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (path.Length > prefix.Length && path[prefix.Length] != '/') continue;
                (stale ??= []).Add(pair.Key);
            }
        }

        if (stale is null) return;
        foreach (var key in stale) _executions.Remove(key);
    }

    // ── 执行记录 ──────────────────────────────────────────────────────────

    // 一次驱动的坐标：最内层区域路径与该区域当前轮次；顶层是空路径、第 0 轮。
    private (string RegionPath, int Iteration) CoordinatesOf(INodeComponent node)
    {
        if (_loopPath.TryGetValue(node, out var path) && path.Length > 0 &&
            _regions.TryGetValue(path[path.Length - 1], out var region))
        {
            return (region.PathKey, region.Iteration >= 0 ? region.Iteration : 0);
        }

        return (string.Empty, 0);
    }

    private string ExecutionKeyOf(INodeComponent node)
    {
        var (regionPath, iteration) = CoordinatesOf(node);
        var nodeKey = _nodeKeys.TryGetValue(node, out var key) ? key : node.GetType().Name;
        return NodeExecutionRecord.KeyOf(nodeKey, regionPath, iteration, _context.Attempt);
    }

    // 驱动前登记 Pending：若中途进程停在这里，恢复会把它当未完成重驱（至少一次）。
    private void BeginExecution(PreparedDrive drive)
    {
        var (regionPath, iteration) = CoordinatesOf(drive.Node);
        var nodeKey = _nodeKeys.TryGetValue(drive.Node, out var key) ? key : drive.Node.GetType().Name;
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
    }

    // 驱动结束后按节点最终状态落记录：Completed 带产物且已投递；Failed 留待重驱；被重定向作废的驱动不保留。
    private void FinishExecution(PreparedDrive drive, object? value)
    {
        var record = drive.Execution;
        if (record is null) return;

        var state = _states.TryGetValue(drive.Node, out var current) ? current : NodeActivationState.Inactive;
        switch (state)
        {
            case NodeActivationState.Completed:
                record.State = NodeExecutionState.Completed;
                record.Output = value;
                record.Published = true;
                break;

            case NodeActivationState.Failed:
                record.State = NodeExecutionState.Failed;
                record.Output = value;
                record.Published = false;
                break;

            default:
                // Inactive：这次驱动被接受的重定向作废了；epoch 已变，旧键不再匹配。
                _executions.Remove(drive.ExecutionKey);
                drive.Execution = null;
                break;
        }
    }

    private void RecordSkipped(INodeComponent node)
    {
        var (regionPath, iteration) = CoordinatesOf(node);
        var nodeKey = _nodeKeys.TryGetValue(node, out var key) ? key : node.GetType().Name;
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

    private bool IsSettledExecution(INodeComponent node)
        => _executions.TryGetValue(ExecutionKeyOf(node), out var record) &&
           record.State is NodeExecutionState.Completed or NodeExecutionState.Skipped;

    // 恢复时顶层记录先补投；区域节点的同类工作由区域帧在进入本轮时完成。
    private async Task ReplayRestoredTopLevelAsync(CancellationToken ct)
    {
        foreach (var record in _executions.Values)
        {
            if (record.PassEpoch != _context.Attempt) continue;
            if (!_nodeByKey.TryGetValue(record.NodeKey, out var node)) continue;
            if (_loopPath.TryGetValue(node, out var path) && path.Length > 0) continue;

            await ReplaySettledExecutionAsync(node, inRegion: false, ct).ConfigureAwait(false);
        }
    }

    // 区域帧里的版本：返回是否改动了状态或投递位，调用方据此决定是否重跑本轮评估。
    private async Task<bool> ReplaySettledExecutionIfChangedAsync(
        INodeComponent node, bool inRegion, CancellationToken ct)
    {
        if (!_executions.TryGetValue(ExecutionKeyOf(node), out var record)) return false;
        if (record.State is not (NodeExecutionState.Completed or NodeExecutionState.Skipped)) return false;

        var beforePublished = record.Published;
        var beforeState = _states.TryGetValue(node, out var current) ? current : NodeActivationState.Inactive;

        await ReplaySettledExecutionAsync(node, inRegion, ct).ConfigureAwait(false);

        var afterState = _states.TryGetValue(node, out var updated) ? updated : NodeActivationState.Inactive;
        return beforeState != afterState || beforePublished != record.Published;
    }

    // Completed：不重驱；未投递的产物补投一次。Skipped：不重驱；补标死边让下游照常推进。
    private async Task ReplaySettledExecutionAsync(INodeComponent node, bool inRegion, CancellationToken ct)
    {
        if (!_executions.TryGetValue(ExecutionKeyOf(node), out var record)) return;

        if (record.State == NodeExecutionState.Completed)
        {
            if (!record.Published)
            {
                if (inRegion)
                    await RepublishRegionNodeAsync(node, record, ct).ConfigureAwait(false);
                else
                    await RepublishTopLevelAsync(node, record, ct).ConfigureAwait(false);
                record.Published = true;
            }

            if (_states.TryGetValue(node, out var state) && state == NodeActivationState.Completed) return;
            _states[node] = NodeActivationState.Completed;
            SetViewState(node, NodeActivationState.Completed);
            return;
        }

        if (record.State != NodeExecutionState.Skipped) return;

        if (!_states.TryGetValue(node, out var skipped) || skipped != NodeActivationState.Skipped)
        {
            _states[node] = NodeActivationState.Skipped;
            SetViewState(node, NodeActivationState.Skipped);
        }

        if (inRegion)
            await ReplaySkippedRegionNodeAsync(node).ConfigureAwait(false);
        else
            MarkTopLevelSkipEdges(node);
    }

    private async Task RepublishTopLevelAsync(
        INodeComponent node, NodeExecutionRecord record, CancellationToken ct)
    {
        var token = new WorkflowToken(
            ++_nextTokenId, _nextTokenId, record.Iteration, record.PassEpoch, -1, node);
        await PublishAsync(_nodePlans[node], record.Output, token, ct).ConfigureAwait(false);
    }

    private async Task RepublishRegionNodeAsync(
        INodeComponent node, NodeExecutionRecord record, CancellationToken ct)
    {
        var token = new WorkflowToken(
            ++_nextTokenId, _nextTokenId, record.Iteration, record.PassEpoch, -1, node);
        await PublishRegionNodeAsync(_nodePlans[node], record.Output, token, ct).ConfigureAwait(false);
    }

    // 与 SkipRegionBodyNodeAsync 的边处理一致，但不发观察、不重复记录。
    private async Task ReplaySkippedRegionNodeAsync(INodeComponent node)
    {
        foreach (var edge in _nodePlans[node].Outgoing)
        {
            if (edge.IsBackEdge) continue;
            if (IsInActiveRegion(edge.Receiver))
                _buffers[edge.Key].MarkDead();
            else
                StashExternal(edge.Id, false, null, default);
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private void MarkTopLevelSkipEdges(INodeComponent node)
    {
        foreach (var edge in _nodePlans[node].Outgoing)
            _buffers[edge.Key].MarkDead();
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

    private async Task ResetDominatedSuffixAsync(
        INodeComponent target, int targetOrder, CancellationToken ct)
    {
        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;
        var suffix = new HashSet<INodeComponent>(comparer);
        foreach (var node in _nodes)
        {
            if (!_dominators!.TryGetValue(node, out var dominators) || !dominators.Contains(target)) continue;
            if (_nodePlans[node].Order >= targetOrder) suffix.Add(node);
        }

        foreach (var node in suffix)
        {
            _states[node] = NodeActivationState.Inactive;
            SetViewState(node, NodeActivationState.Inactive);
        }

        foreach (var edge in _plan.Edges)
        {
            if (!suffix.Contains(edge.Receiver)) continue;

            var buffer = _buffers[edge.Key];
            buffer.Reset();

            if (suffix.Contains(edge.Sender)) continue;
            if (!TryGetPreserved(edge.Sender, out var value))
            {
                buffer.MarkDead();
                continue;
            }

            var active = await IsEdgeActiveAsync(edge, value, false, null, ct).ConfigureAwait(false);
            if (active)
            {
                var token = new WorkflowToken(
                    ++_nextTokenId, _nextTokenId, 0, _context.Attempt, edge.Id, edge.Sender);
                Deliver(buffer, token, value);
            }
            else
            {
                buffer.MarkDead();
            }
        }
    }

    private bool TryGetPreserved(INodeComponent node, out object? value)
    {
        if (_state is not null) return _state.TryGetRegisteredOutput(node, out value);
        value = null;
        return false;
    }

    // ── 失败与上限 ────────────────────────────────────────────────────────

    private bool CheckDriveLimits(INodeComponent node)
    {
        _driveCounts[node]++;
        _totalSteps++;

        if (_tokenOptions.MaxIterationsPerNode > 0 &&
            _driveCounts[node] > _tokenOptions.MaxIterationsPerNode)
        {
            _limitFailure ??=
                $"GraphIterationLimitExceeded: node '{node.GetType().Name}' was driven more than " +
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

    private async Task FailRunAsync(string? code, string message, INodeComponent? node, CancellationToken ct)
    {
        _context.CurrentOrder = -1;
        _context.EndedWithError = true;
        _context.Status = "Stopped";
        if (node is not null) SetViewState(node, NodeActivationState.Deadlocked);

        var text = string.IsNullOrEmpty(code) ? message : code + ": " + message;
        await RuntimeEngine.ReportErrorAsync(
            _services, _state, _context, _state?.CompileBindings,
            ExecutionFailurePhase.Run, node, text, null, CancellationToken.None)
            .ConfigureAwait(false);
    }

    // ── 小工具 ────────────────────────────────────────────────────────────

    private WorkflowToken NewEntryToken()
    {
        var id = ++_nextTokenId;
        return new WorkflowToken(id, id, 0, _context.Attempt, -1, null);
    }

    private WorkflowToken NewToken(WorkflowToken parent, PlanEdge edge, int iteration)
    {
        var id = ++_nextTokenId;
        var root = parent.TokenId < 0 ? id : parent.RootTokenId;
        return new WorkflowToken(id, root, iteration, _context.Attempt, edge.Id, edge.Sender);
    }

    private void SetViewState(INodeComponent node, NodeActivationState state)
    {
        _view.States[node] = state;
        if (_state is not null) _state.CurrentNode = node;
    }

    private static NodePlan DriverPlan(NodePlan plan) => new(plan.Node, plan.Order);

    private static int CompareReady(ReadyItem left, ReadyItem right)
    {
        var order = left.Order.CompareTo(right.Order);
        if (order != 0) return order;
        var epoch = left.Epoch.CompareTo(right.Epoch);
        if (epoch != 0) return epoch;
        return left.Sequence.CompareTo(right.Sequence);
    }

    private Dictionary<INodeComponent, HashSet<INodeComponent>> ComputeDominators()
    {
        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;
        var dominators = new Dictionary<INodeComponent, HashSet<INodeComponent>>(comparer);
        foreach (var node in _nodes) dominators[node] = new HashSet<INodeComponent>(comparer) { node };

        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var node in _nodes)
            {
                var predecessors = _nodePlans[node].Incoming
                    .Where(edge => !edge.IsBackEdge)
                    .Select(edge => edge.Sender)
                    .Distinct(comparer)
                    .ToList();

                HashSet<INodeComponent> next;
                if (predecessors.Count == 0)
                {
                    next = new HashSet<INodeComponent>(comparer) { node };
                }
                else
                {
                    next = null!;
                    foreach (var predecessor in predecessors)
                    {
                        if (!dominators.TryGetValue(predecessor, out var candidate)) continue;
                        if (next is null)
                        {
                            next = new HashSet<INodeComponent>(candidate, comparer);
                        }
                        else
                        {
                            next.IntersectWith(candidate);
                        }
                    }

                    next ??= new HashSet<INodeComponent>(comparer);
                    next.Add(node);
                }

                if (dominators[node].SetEquals(next)) continue;
                dominators[node] = next;
                changed = true;
            }
        }

        return dominators;
    }

    private sealed class PreparedDrive
    {
        public PreparedDrive(INodeComponent node, NodePlan plan, NodeInput input, WorkflowToken token)
        {
            Node = node;
            Plan = plan;
            Input = input;
            Token = token;
        }

        public INodeComponent Node { get; }
        public NodePlan Plan { get; }
        public NodeInput Input { get; }
        public WorkflowToken Token { get; }

        // 这次驱动对应的执行记录；BeginExecution 填，FinishExecution 按最终状态收尾。
        public string ExecutionKey { get; set; } = "";
        public NodeExecutionRecord? Execution { get; set; }
    }

    private enum RegionReadiness { Wait, Ready, Skip }

    private enum RegionOutcome { Exited, Failed, RestartAncestor }
}
