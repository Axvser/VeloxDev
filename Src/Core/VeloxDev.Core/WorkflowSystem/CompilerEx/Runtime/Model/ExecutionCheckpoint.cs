using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>
/// A run's place: what it has already driven, what those nodes produced, and enough of the run's own state to
/// carry on from there. Written by <see cref="RuntimeEngine.RunAsync"/> after each node succeeds when a
/// <see cref="IExecutionCheckpointStore"/> is configured, and handed back to it to resume.
/// </summary>
/// <remarks>
/// <para>
/// <b>It is a snapshot, not a log.</b> <see cref="Outputs"/> holds every node that counts as done — the current
/// pass's, plus the prefix a redirect preserved — and each save replaces the last.
/// </para>
/// <para>
/// <b>What makes it usable is <see cref="Shape"/>.</b> A checkpoint belongs to one graph, and the shape is how the
/// engine knows which: resuming onto a graph whose shape differs is refused rather than guessed at, because the
/// alternative is driving the wrong nodes with someone else's payloads.
/// </para>
/// </remarks>
/// <seealso cref="IExecutionCheckpointStore"/>
[Archivable]
public sealed class ExecutionCheckpoint
{
    /// <summary>The checkpoint format this build reads and writes.</summary>
    /// <remarks>
    /// Version 2 adds <see cref="Mode"/>, <see cref="EdgeShape"/>, activation and edge-buffer state, loop iterations
    /// and token counters. Version 3 replaces the flat <see cref="LoopIterations"/> header keys with the nested
    /// <see cref="RegionIterations"/> path keys, adds <see cref="LoopStack"/>, <see cref="PassEpoch"/> and
    /// <see cref="RedirectRegionPath"/>, and records every completed drive in <see cref="NodeExecutions"/>. A
    /// version 2 document (or a version 3 document written before execution records existed) is still read: missing
    /// records are synthesized from <see cref="ActivationStates"/> and <see cref="Outputs"/>. <see cref="EntryIterations"/>
    /// and <see cref="Compensations"/> are additive inside version 3: a document without them simply has no multi-entry
    /// progress or compensation state to restore. A version 1 document
    /// has none of those members and is accepted only for a PNFJ graph, where it is normalized to
    /// <see cref="GraphMode.Pnfj"/>.
    /// </remarks>
    public const int CurrentFormatVersion = 3;

    /// <summary>
    /// The on-disk format this checkpoint was written with. A document written before versioning existed has no
    /// member and deserializes to <c>0</c>; that is accepted as the legacy format and normalized on load.
    /// </summary>
    public int FormatVersion { get; set; } = CurrentFormatVersion;

    /// <summary>The run this checkpoint belongs to, so two runs cannot overwrite each other's place.</summary>
    public string? RunId { get; set; }

    /// <summary>The pass the run was on when this was taken — <see cref="ITaskContext.Attempt"/>.</summary>
    public int Attempt { get; set; }

    /// <summary>The redirect target that pass was working with, if any — <see cref="IRedirectState.ActiveRedirectTarget"/>.</summary>
    public int? ActiveRedirectTarget { get; set; }

    /// <summary>
    /// The serialized session result at the moment of the snapshot — the run's chained payload, <b>not</b> node
    /// input. A <see cref="NodeInput"/> is stored as a topology-free snapshot keyed by node key, since a node
    /// reference cannot be written down (and would drag the tree in).
    /// </summary>
    public object? Data { get; set; }

    /// <summary>What each completed node produced, keyed by the node's stable checkpoint key.</summary>
    public Dictionary<string, object?> Outputs { get; set; } = [];

    /// <summary>The graph's nodes in drive order — the fingerprint a resume checks itself against.</summary>
    public List<string> Shape { get; set; } = [];

    /// <summary>
    /// The node <b>types</b> behind <see cref="Shape"/>, in the same order. Written so a re-key has something to
    /// check structure by when the old graph object is gone; empty on a checkpoint written before this member
    /// existed, which makes a re-key fall back to counting nodes only.
    /// </summary>
    public List<string> Types { get; set; } = [];

    /// <summary>The execution mode the checkpoint was written for; <c>0</c> is <see cref="GraphMode.Pnfj"/>.</summary>
    public int Mode { get; set; }

    /// <summary>The plan's edge keys in canonical order — the edge-aware half of the resume fingerprint.</summary>
    public List<string> EdgeShape { get; set; } = [];

    /// <summary>The state each plan node was in, keyed by <see cref="NodeKeyOf"/>.</summary>
    public Dictionary<string, int> ActivationStates { get; set; } = [];

    /// <summary>The arrivals still waiting on plan edges, keyed by <see cref="PlanEdge.Key"/>.</summary>
    public List<EdgeArrivalCheckpoint> EdgeBuffers { get; set; } = [];

    /// <summary>
    /// The current iteration of each top-level loop region, keyed by the header node's key. Written by version 2
    /// and read by version 3 as a top-level path key; the version 3 writer leaves it empty.
    /// </summary>
    public Dictionary<string, int> LoopIterations { get; set; } = [];

    /// <summary>
    /// The current iteration of each loop region, keyed by its path key — the header node keys joined with
    /// <c>/</c>, outermost to innermost. Stable across recompiles because it never names a region id.
    /// </summary>
    public Dictionary<string, int> RegionIterations { get; set; } = [];

    /// <summary>
    /// The current iteration of each entry of a multi-entry or cyclic-cluster region, keyed by
    /// <c>regionPath@entryHeaderKey</c>. Absent on documents written before entries existed; natural region path keys
    /// never contain <c>@</c>, so those documents stay unambiguous.
    /// </summary>
    public Dictionary<string, int> EntryIterations { get; set; } = [];

    /// <summary>The path keys of the regions active at the snapshot, outermost to innermost.</summary>
    public List<string> LoopStack { get; set; } = [];

    /// <summary>
    /// The node drives the run has already performed in the current pass and active iterations, keyed by stable
    /// node and region identity. A restored <c>Completed</c> or <c>Skipped</c> entry is never driven again.
    /// </summary>
    public List<NodeExecutionCheckpoint> NodeExecutions { get; set; } = [];

    /// <summary>
    /// The node effects the run still holds, so a resume can undo them or recognise one already undone. Additive inside
    /// version 3: a document written before it existed simply has no compensation state to restore.
    /// </summary>
    public List<CompensationCheckpoint> Compensations { get; set; } = [];

    /// <summary>
    /// The pass/epoch the run was on when the snapshot was taken. A redirect increments the epoch, so a resume
    /// written after one carries the new pass even when <see cref="Attempt"/> was written by an older build.
    /// </summary>
    public int PassEpoch { get; set; }

    /// <summary>
    /// The path key of the region a redirect restarted, when the snapshot was taken after one. Resume treats that
    /// region and its descendants as starting at iteration zero; <see langword="null"/> when no region was reset.
    /// </summary>
    public string? RedirectRegionPath { get; set; }

    /// <summary>The next token id the executor would issue.</summary>
    public long NextTokenId { get; set; }

    /// <summary>How many tokens were in flight when the snapshot was taken.</summary>
    public int TokensInFlight { get; set; }

    // 图的节点，按引擎驱动的顺序，各自带上检查点给它归档的键。
    // 顺序即遍历顺序：链按次序、分支先路由器再依次下钻每个选项的子图、扇出按分支序。
    internal static IReadOnlyList<(INodeComponent Node, string Key)> NodesOf(CompiledGraph graph)
    {
        var nodes = new List<(INodeComponent, string)>();
        if (graph is null) return nodes;

        Walk(graph, nodes);
        return nodes;
    }

    // 图的形状 —— NodesOf 去掉节点，只留键。
    internal static List<string> ShapeOf(CompiledGraph graph)
    {
        var shape = new List<string>();
        foreach (var (_, key) in NodesOf(graph)) shape.Add(key);
        return shape;
    }

    // 节点在检查点里的身份：`RuntimeId`（同一棵树重新编译也不变，因为编译不重建节点），
    // 或者对没有身份的节点用「类型名#序号」。
    // 后果要记住：序列化往返过的图 RuntimeId 全是新的 ⇒ 它的指纹对不上、恢复会被拒 —— 这正是想要的，
    // 那些确实是不同的节点对象，把旧产物喂过去就是猜。
    internal static string NodeKeyOf(INodeComponent node, int index)
        => node is IRuntimeIdentifiable identifiable && !string.IsNullOrEmpty(identifiable.RuntimeId)
            ? identifiable.RuntimeId
            : $"{node.GetType().Name}#{index}";

    // 把 v2（或引入执行记录之前的 v3）文档补成当前形状。
    // 扁平 LoopIterations 迁到路径键；NodeExecutions 为空时按 ActivationStates + Outputs 合成：
    // Completed 且产物在 ⇒ Completed；Completed 但没有产物 ⇒ 降级为 Pending（不能安全地跳过）；其余 ⇒ Pending。
    // 节点属于哪个区域只有执行器知道，coordinates 由调用方按计划提供；没有提供时当作顶层（空路径、第 0 轮）。
    internal static void UpgradeToV3(
        ExecutionCheckpoint checkpoint,
        Func<string, (string RegionPath, int Iteration)>? coordinates = null)
    {
        if (checkpoint is null) return;

        // 先迁 RegionIterations：coordinates 读的是迁移后的表。
        if (checkpoint.RegionIterations.Count == 0)
        {
            foreach (var entry in checkpoint.LoopIterations)
                checkpoint.RegionIterations[entry.Key] = entry.Value;
        }

        if (checkpoint.PassEpoch == 0) checkpoint.PassEpoch = checkpoint.Attempt;

        // 有记录就是已经升级过（或本来就是当前格式），只补齐字段，不再合成。
        if (checkpoint.NodeExecutions.Count > 0)
        {
            checkpoint.FormatVersion = CurrentFormatVersion;
            return;
        }

        var records = new List<NodeExecutionCheckpoint>(checkpoint.ActivationStates.Count);
        foreach (var entry in checkpoint.ActivationStates)
        {
            var activation = (NodeActivationState)entry.Value;
            var record = new NodeExecutionCheckpoint
            {
                NodeKey = entry.Key,
                PassEpoch = checkpoint.PassEpoch,
            };

            if (coordinates is not null)
            {
                var (regionPath, iteration) = coordinates(entry.Key);
                record.RegionPath = regionPath;
                record.Iteration = iteration;
            }

            if (activation == NodeActivationState.Skipped)
            {
                record.State = (int)NodeExecutionState.Skipped;
                record.Published = true;
            }
            else if (activation == NodeActivationState.Completed)
            {
                if (checkpoint.Outputs.TryGetValue(entry.Key, out var output))
                {
                    record.State = (int)NodeExecutionState.Completed;
                    record.Output = output;
                    record.Published = true;
                }
                else
                {
                    // 没有产物的 Completed 不能喂给下游，恢复时重驱一次。
                    record.State = (int)NodeExecutionState.Pending;
                }
            }
            else
            {
                record.State = (int)NodeExecutionState.Pending;
            }

            records.Add(record);
        }

        checkpoint.NodeExecutions = records;
        checkpoint.FormatVersion = CurrentFormatVersion;
    }

    // 一般计划的规范序：GraphPlan.Nodes 已经按 Order 排好，循环体不重复展开。
    internal static IReadOnlyList<(INodeComponent Node, string Key)> NodesOf(IExecutionPlan plan)
    {
        var nodes = new List<(INodeComponent, string)>();
        if (plan is null) return nodes;

        var index = 0;
        foreach (var node in plan.Nodes)
            if (node is not null) nodes.Add((node, NodeKeyOf(node, index++)));

        return nodes;
    }

    /// <summary>
    /// Re-keys a checkpoint so it fits <paramref name="target"/> — the same graph structure with different node
    /// identities, which is what a round trip through serialization produces.
    /// </summary>
    /// <param name="checkpoint">The place, as it was written.</param>
    /// <param name="target">The graph to fit it to.</param>
    /// <returns>A new checkpoint, filed under <paramref name="target"/>'s identities. The input is untouched.</returns>
    /// <exception cref="InvalidOperationException">
    /// The two graphs are not the same structure — refused rather than guessed at, because the alternative is
    /// driving this graph's nodes with that graph's outputs.
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>Why it exists.</b> A checkpoint is filed by <see cref="IRuntimeIdentifiable.RuntimeId"/>, and a graph
    /// that came back from serialization has fresh ones — so resuming onto it is refused by
    /// <see cref="RuntimeEngine.RunAsync"/>. That refusal is right: those really are different node objects. This
    /// is the host's opt-in that says <i>I know they are, and here is the mapping</i> — positional, because the
    /// traversal order is the one thing the same structure always shares.
    /// </para>
    /// <para>
    /// <b>What it checks is structure, not identity:</b> the same node count, and the same node types in the same
    /// drive order. That catches a different graph; it cannot catch a same-shaped graph whose parts were renamed
    /// into other types that happen to line up. A migration between two <i>versions</i> of a graph is the host's
    /// to write — its own store, its own rules for what may change.
    /// </para>
    /// </remarks>
    public static ExecutionCheckpoint Rekey(ExecutionCheckpoint checkpoint, CompiledGraph target)
    {
        if (checkpoint is null) throw new ArgumentNullException(nameof(checkpoint));

        var nodes = NodesOf(target);
        if (nodes.Count != checkpoint.Shape.Count)
        {
            throw new InvalidOperationException(
                $"The checkpoint covers {checkpoint.Shape.Count} nodes and this graph has {nodes.Count}: there is no positional mapping between them.");
        }

        if (checkpoint.Types.Count == nodes.Count)
        {
            for (var i = 0; i < nodes.Count; i++)
            {
                var type = nodes[i].Node.GetType().Name;
                if (string.Equals(checkpoint.Types[i], type, StringComparison.Ordinal)) continue;
                throw new InvalidOperationException(
                    $"The checkpoint's node {i} is a '{checkpoint.Types[i]}' and this graph's is a '{type}': these are not the same structure.");
            }
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < nodes.Count; i++) map[checkpoint.Shape[i]] = nodes[i].Key;

        var outputs = new Dictionary<string, object?>();
        foreach (var entry in checkpoint.Outputs)
            if (map.TryGetValue(entry.Key, out var key)) outputs[key] = Rekey(entry.Value, map);

        var activationStates = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in checkpoint.ActivationStates)
            if (map.TryGetValue(entry.Key, out var key)) activationStates[key] = entry.Value;

        var loopIterations = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in checkpoint.LoopIterations)
            if (map.TryGetValue(entry.Key, out var key)) loopIterations[key] = entry.Value;

        var regionIterations = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in checkpoint.RegionIterations)
        {
            if (RekeyPath(entry.Key, map) is not { } path) continue;
            regionIterations[path] = entry.Value;
        }

        var entryIterations = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in checkpoint.EntryIterations)
        {
            if (RekeyPath(entry.Key, map) is not { } path) continue;
            entryIterations[path] = entry.Value;
        }

        var loopStack = new List<string>(checkpoint.LoopStack.Count);
        foreach (var path in checkpoint.LoopStack)
            if (RekeyPath(path, map) is { } rekeyed) loopStack.Add(rekeyed);

        // 执行记录逐条换键：节点键不在映射或路径任一段未知就丢弃这一条（与扁平键的规则一致）。
        var nodeExecutions = new List<NodeExecutionCheckpoint>(checkpoint.NodeExecutions.Count);
        foreach (var record in checkpoint.NodeExecutions)
        {
            if (!map.TryGetValue(record.NodeKey, out var nodeKey)) continue;
            var regionPath = record.RegionPath.Length == 0
                ? record.RegionPath
                : RekeyPath(record.RegionPath, map);
            if (regionPath is null) continue;

            nodeExecutions.Add(new NodeExecutionCheckpoint
            {
                NodeKey = nodeKey,
                RegionPath = regionPath,
                Iteration = record.Iteration,
                PassEpoch = record.PassEpoch,
                State = record.State,
                Output = Rekey(record.Output, map),
                Published = record.Published,
            });
        }

        // 补偿记录同样按节点键与路径键换键：未知键或未知路径段的记录丢弃，产物按节点键重归一。
        var compensations = new List<CompensationCheckpoint>(checkpoint.Compensations.Count);
        foreach (var record in checkpoint.Compensations)
        {
            if (!map.TryGetValue(record.NodeKey, out var nodeKey)) continue;
            var regionPath = record.RegionPath.Length == 0
                ? record.RegionPath
                : RekeyPath(record.RegionPath, map);
            if (regionPath is null) continue;

            compensations.Add(new CompensationCheckpoint
            {
                NodeKey = nodeKey,
                Order = record.Order,
                RegionPath = regionPath,
                Iteration = record.Iteration,
                PassEpoch = record.PassEpoch,
                Handled = record.Handled,
                Succeeded = record.Succeeded,
                Scope = record.Scope,
                Output = Rekey(record.Output, map),
            });
        }

        return new ExecutionCheckpoint
        {
            FormatVersion = checkpoint.FormatVersion,
            RunId = checkpoint.RunId,
            Attempt = checkpoint.Attempt,
            ActiveRedirectTarget = checkpoint.ActiveRedirectTarget,
            Data = Rekey(checkpoint.Data, map),
            Outputs = outputs,
            Shape = [.. nodes.Select(entry => entry.Key)],
            Types = [.. nodes.Select(entry => entry.Node.GetType().Name)],
            Mode = checkpoint.Mode,
            EdgeShape = checkpoint.EdgeShape,
            ActivationStates = activationStates,
            EdgeBuffers = checkpoint.EdgeBuffers,
            LoopIterations = loopIterations,
            RegionIterations = regionIterations,
            EntryIterations = entryIterations,
            LoopStack = loopStack,
            NodeExecutions = nodeExecutions,
            Compensations = compensations,
            PassEpoch = checkpoint.PassEpoch,
            RedirectRegionPath = checkpoint.RedirectRegionPath is { } redirect
                ? RekeyPath(redirect, map)
                : null,
            NextTokenId = checkpoint.NextTokenId,
            TokensInFlight = checkpoint.TokensInFlight,
        };
    }

    // 路径键按 / 与 @ 拆开逐段换键；任何一段未知就丢掉整条（与扁平键的规则一致）。
    // @ 只出现在多入口 entry 路径里：regionPath@entryHeaderKey，两段都是节点键。
    private static string? RekeyPath(string path, IReadOnlyDictionary<string, string> map)
    {
        if (path.Length == 0) return path;

        var builder = new System.Text.StringBuilder(path.Length);
        var start = 0;
        for (var i = 0; i <= path.Length; i++)
        {
            if (i < path.Length && path[i] != '/' && path[i] != '@') continue;

            var segment = path.Substring(start, i - start);
            if (segment.Length > 0)
            {
                if (!map.TryGetValue(segment, out var key)) return null;
                builder.Append(key);
            }

            if (i < path.Length) builder.Append(path[i]);
            start = i + 1;
        }

        return builder.ToString();
    }

    // 载荷里的汇合字典与节点输入快照都是按**节点键**归档的（见 RuntimeContext.Snapshot 里的 Normalize），
    // 换了图那些键也要换。只认「每个键都能在映射表里找到」的普通字典，以及带 arrivals 的输入快照；
    // 别的字典原样留着。
    private static object? Rekey(object? value, IReadOnlyDictionary<string, string> map)
    {
        if (value is not Dictionary<string, object?> dictionary || dictionary.Count == 0) return value;

        if (dictionary.TryGetValue("arrivals", out var rawArrivals) &&
            dictionary.ContainsKey("declaredCount"))
        {
            if (rawArrivals is not List<object?> arrivals) return value;

            var rekeyedArrivals = new List<object?>(arrivals.Count);
            foreach (var item in arrivals)
                rekeyedArrivals.Add(item is Dictionary<string, object?> arrival
                    ? RekeyArrival(arrival, map)
                    : item);

            var snapshot = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var entry in dictionary)
                snapshot[entry.Key] = entry.Key == "arrivals" ? rekeyedArrivals : entry.Value;
            return snapshot;
        }

        foreach (var key in dictionary.Keys)
            if (!map.ContainsKey(key)) return value;

        var rekeyed = new Dictionary<string, object?>();
        foreach (var entry in dictionary) rekeyed[map[entry.Key]] = Rekey(entry.Value, map);
        return rekeyed;
    }

    private static Dictionary<string, object?> RekeyArrival(
        Dictionary<string, object?> arrival, IReadOnlyDictionary<string, string> map)
    {
        var rekeyed = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var entry in arrival)
        {
            rekeyed[entry.Key] = entry.Key switch
            {
                "source" when entry.Value is string source && map.TryGetValue(source, out var key) => key,
                "value" => Rekey(entry.Value, map),
                _ => entry.Value,
            };
        }

        return rekeyed;
    }

    // 深度优先：分支先记路由器、再按选项顺序下钻子图；扇出按分支序。
    private static void Walk(CompiledGraph graph, List<(INodeComponent, string)> nodes)
    {
        foreach (var entry in graph.Entries)
        {
            switch (entry)
            {
                case ChainSegment chain:
                    foreach (var node in chain.Nodes)
                        if (node is not null) nodes.Add((node, NodeKeyOf(node, nodes.Count)));
                    break;

                case BranchSegment branch:
                    if (branch.Router is { } router) nodes.Add((router, NodeKeyOf(router, nodes.Count)));
                    foreach (var option in branch.Options)
                        if (option?.Graph is { } subgraph) Walk(subgraph, nodes);
                    break;

                case ParallelSegment parallel:
                    foreach (var sub in parallel.Branches)
                        if (sub is not null) Walk(sub, nodes);
                    break;

                case PlanSegment plan:
                    // 计划节点已经是规范拓扑序；循环体不再重复展开（环的迭代是运行期状态，不是形状）。
                    var graphPlan = plan.Plan
                        ?? throw new NotSupportedException("PlanSegment has no plan.");
                    foreach (var node in graphPlan.Nodes)
                        if (node is not null) nodes.Add((node, NodeKeyOf(node, nodes.Count)));
                    break;

                default:
                    throw new NotSupportedException(
                        $"Unsupported compiled segment '{entry.GetType().Name}'.");
            }
        }
    }
}
