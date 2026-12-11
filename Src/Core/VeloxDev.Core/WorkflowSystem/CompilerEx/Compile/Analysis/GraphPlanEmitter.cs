using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 把分析结果发射成一份 GraphPlan：规范拓扑序、边表、汇合策略、激活掩码与循环区域。
// 循环区域来自每个环分量的自然环森林；一个分量可以产出多个嵌套区域。
internal static class GraphPlanEmitter
{
    public static async Task<CompiledGraph> EmitAsync(
        GraphAnalysis analysis,
        GraphMode mode,
        WorkflowCompileOptions options,
        IEngineSignalPort signalPort,
        CancellationToken ct)
    {
        var topology = analysis.Topology;
        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;
        var diagnostics = new List<PlanDiagnostic>(analysis.Diagnostics);

        var compOf = BuildComponentMap(analysis.Components, comparer);
        var cyclicComponents = new HashSet<int>();

        // 区域编号按分量内最小发现序号排序，保证同一张图每次拿到同一组 Id。
        var cyclicOrder = new List<int>();
        for (var ci = 0; ci < analysis.Components.Count; ci++)
            if (analysis.Components[ci].IsCyclic) cyclicOrder.Add(ci);
        cyclicOrder.Sort((left, right) => MinIndex(analysis, left).CompareTo(MinIndex(analysis, right)));

        var dominators = cyclicOrder.Count > 0 ? DominatorTree.Build(topology) : null;
        var regionInfos = new List<RegionInfo>();
        var regionsByComponent = new Dictionary<int, List<RegionInfo>>();
        var backEdgeRegion = new Dictionary<TopologyEdge, int>();

        var nextRegionId = 0;
        foreach (var ci in cyclicOrder)
        {
            var component = analysis.Components[ci];
            cyclicComponents.Add(ci);

            var forest = dominators is null
                ? Array.Empty<LoopForestRegion>()
                : LoopForestBuilder.Build(topology, ci, component, compOf, dominators, nextRegionId, diagnostics)
                    .ToArray();
            nextRegionId += forest.Length;

            var componentRegions = new List<RegionInfo>(forest.Length);
            foreach (var raw in forest)
            {
                var info = new RegionInfo
                {
                    Id = raw.Id,
                    ComponentIndex = ci,
                    ParentId = raw.ParentId,
                    Depth = raw.Depth,
                    Kind = raw.Kind,
                    Header = raw.Header,
                    Body = raw.Body,
                    BackEdges = raw.BackEdges,
                };

                foreach (var rawEntry in raw.Entries)
                {
                    info.Entries.Add(new EntryInfo
                    {
                        Header = rawEntry.Header,
                        Body = rawEntry.Body,
                        BodySet = rawEntry.BodySet,
                        BackEdges = rawEntry.BackEdges,
                        ParentIndex = rawEntry.ParentIndex,
                    });
                }

                componentRegions.Add(info);
                regionInfos.Add(info);
                foreach (var edge in info.BackEdges) backEdgeRegion[edge] = info.Id;
            }

            regionsByComponent[ci] = componentRegions;

            // 多入口/环簇是粗粒度表示：同一分量的多个 loop 合用一个区域，重定向会整簇重开。
            if (componentRegions.Count == 1 && componentRegions[0].Kind != LoopRegionKind.Natural)
            {
                var region = componentRegions[0];
                var why = region.Kind == LoopRegionKind.CyclicCluster
                    ? "has no dominance back edge"
                    : "has loops that share or do not cover the component";
                diagnostics.Add(new PlanDiagnostic(
                    WorkflowDiagnosticLevel.Warning,
                    PlanDiagnosticCodes.LoopForestMultiEntry,
                    "The cyclic component at '" + GraphDiagnosticText.Describe(region.Header) + "' " + why +
                    "; it is driven as one " +
                    (region.Kind == LoopRegionKind.CyclicCluster ? "cyclic-cluster" : "multi-entry") +
                    " region with per-entry iterations. Restructure it into properly nested loops to give each loop " +
                    "its own region.",
                    region.Header,
                    LoopRegionId: region.Id));
            }
        }

        var loopPathOf = BuildLoopPaths(regionInfos, comparer);
        var internalEdgesByComponent = BuildInternalEdges(topology, compOf);

        foreach (var region in regionInfos)
        {
            // 自然区域按 header 解析一次；多入口/环簇每个 entry 各自解析策略、上限与无界检查。
            if (region.Kind == LoopRegionKind.Natural)
            {
                var policy = await ResolveLoopPolicyAsync(
                    region.Header, options, signalPort, ct).ConfigureAwait(false);
                var maxIterations = policy?.MaxIterations > 0
                    ? policy.MaxIterations
                    : options.MaxLoopIterations;

                var hasConditionalGuard = HasConditionalGuard(
                    region, internalEdgesByComponent, backEdgeRegion, loopPathOf);

                // 有限上限本身就是守卫；既无上限又无条件边才是无界环。子区域的守卫不传给父区域。
                if (maxIterations <= 0)
                {
                    if (!hasConditionalGuard && !options.AllowUnboundedCycles)
                    {
                        diagnostics.Add(new PlanDiagnostic(
                            WorkflowDiagnosticLevel.Error,
                            PlanDiagnosticCodes.UnboundedCycle,
                            "The loop region at '" + GraphDiagnosticText.Describe(region.Header) +
                            "' has no conditional edge and no finite iteration bound; supply a finite MaxIterations.",
                            region.Header,
                            LoopRegionId: region.Id));
                    }
                    else
                    {
                        // 允许无界或只靠条件边守卫时仍带上有限 token 上限。
                        maxIterations = 1000;
                    }
                }

                region.MaxIterations = maxIterations;
                region.Policy = policy?.Kind ?? LoopPolicyKind.While;
                continue;
            }

            var entryCap = 0;
            foreach (var entry in region.Entries)
            {
                var policy = await ResolveLoopPolicyAsync(
                    entry.Header, options, signalPort, ct).ConfigureAwait(false);
                var maxIterations = policy?.MaxIterations > 0
                    ? policy.MaxIterations
                    : options.MaxLoopIterations;

                if (maxIterations <= 0)
                {
                    if (!HasConditionalGuard(entry, internalEdgesByComponent, compOf) && !options.AllowUnboundedCycles)
                    {
                        diagnostics.Add(new PlanDiagnostic(
                            WorkflowDiagnosticLevel.Error,
                            PlanDiagnosticCodes.UnboundedCycle,
                            "The loop entry at '" + GraphDiagnosticText.Describe(entry.Header) +
                            "' has no conditional edge and no finite iteration bound; supply a finite MaxIterations.",
                            entry.Header,
                            LoopRegionId: region.Id));
                    }
                    else
                    {
                        maxIterations = 1000;
                    }
                }

                entry.MaxIterations = maxIterations;
                entry.Policy = policy?.Kind ?? LoopPolicyKind.While;
                if (maxIterations > entryCap) entryCap = maxIterations;
            }

            // 区域级值取 entry 的最大值，让只认 RegionIterations 的读者仍能安全恢复。
            region.MaxIterations = entryCap > 0 ? entryCap : options.MaxLoopIterations;
            region.Policy = region.Entries.Count > 0 ? region.Entries[0].Policy : LoopPolicyKind.While;
        }

        if (diagnostics.Any(d => d.Level == WorkflowDiagnosticLevel.Error))
            throw new WorkflowCompilationException(diagnostics
                .Where(d => d.Level == WorkflowDiagnosticLevel.Error)
                .Select(d => new WorkflowCompilationError(d.Code, d.Message, d.Node))
                .ToArray());

        // entry id 全计划唯一；父 entry 用同一区域内的下标解析成 id。
        var nextEntryId = 0;
        foreach (var region in regionInfos.OrderBy(r => r.Id))
        {
            foreach (var entry in region.Entries) entry.Id = nextEntryId++;

            foreach (var entry in region.Entries)
            {
                entry.ParentEntryIds = entry.ParentIndex >= 0 && entry.ParentIndex < region.Entries.Count
                    ? [region.Entries[entry.ParentIndex].Id]
                    : [];
            }
        }

        // 节点 ⇒ 包含它的 entry id（多入口/环簇才填写）。
        var loopEntryIdsOf = new Dictionary<INodeComponent, List<int>>(comparer);
        foreach (var region in regionInfos)
        {
            if (region.Kind == LoopRegionKind.Natural) continue;
            foreach (var entry in region.Entries)
            {
                foreach (var node in entry.Body)
                {
                    if (!loopEntryIdsOf.TryGetValue(node, out var ids))
                    {
                        ids = [];
                        loopEntryIdsOf[node] = ids;
                    }
                    if (!ids.Contains(entry.Id)) ids.Add(entry.Id);
                }
            }
        }

        foreach (var ids in loopEntryIdsOf.Values) ids.Sort();

        var orderOf = ComputeNodeOrder(
            topology, analysis.Components, compOf, out var componentOrder);

        var edgeMap = BuildPlanEdges(
            topology, orderOf, compOf, backEdgeRegion, loopPathOf,
            out var planEdges);

        var incomingByNode = new Dictionary<INodeComponent, List<PlanEdge>>(comparer);
        var outgoingByNode = new Dictionary<INodeComponent, List<PlanEdge>>(comparer);
        foreach (var node in topology.Nodes)
        {
            incomingByNode[node] = [];
            outgoingByNode[node] = [];
        }
        foreach (var edge in planEdges)
        {
            incomingByNode[edge.Receiver].Add(edge);
            outgoingByNode[edge.Sender].Add(edge);
        }

        var mayBeInactive = ComputeMayBeInactive(
            analysis, compOf, regionsByComponent, componentOrder, incomingByNode, comparer);

        var headerRegionOf = new Dictionary<INodeComponent, int>(comparer);
        foreach (var region in regionInfos)
            if (!headerRegionOf.ContainsKey(region.Header)) headerRegionOf[region.Header] = region.Id;

        var nodePlans = new List<NodePlan>(topology.Nodes.Count);
        foreach (var node in topology.Nodes.OrderBy(n => orderOf[n]))
        {
            var incoming = incomingByNode[node];
            var outgoing = outgoingByNode[node];
            var inputNodes = DistinctSenders(incoming, comparer);

            var joinPolicy = incoming.Count <= 1
                ? JoinPolicyKind.Single
                : await ResolveJoinPolicyAsync(
                    node, incoming, inputNodes, options, signalPort, mayBeInactive,
                    compOf, cyclicComponents, ct).ConfigureAwait(false);

            var activation = new ActivationMask(incoming.Count);
            for (var i = 0; i < incoming.Count; i++)
                if (incoming[i].IsConditional) activation.Set(i);

            var path = loopPathOf.TryGetValue(node, out var pathInfos)
                ? pathInfos.Select(info => info.Id).ToArray()
                : Array.Empty<int>();
            var ci = compOf[node];
            var sccId = regionsByComponent.ContainsKey(ci) ? analysis.Components[ci].Id : -1;
            var headerRegion = headerRegionOf.TryGetValue(node, out var foundHeader) ? foundHeader : -1;

            nodePlans.Add(new NodePlan(
                node,
                orderOf[node],
                inputNodes,
                incoming,
                outgoing,
                joinPolicy,
                activation,
                sccId,
                headerRegion != -1,
                path.Length,
                outgoing.Count == 0,
                path,
                path.Length == 0 ? -1 : path[path.Length - 1],
                headerRegion,
                loopEntryIdsOf.TryGetValue(node, out var entryIds) ? entryIds : null));
        }

        var loopRegions = regionInfos
            .OrderBy(region => region.Id)
            .Select(region => new LoopRegion(
                region.Id,
                region.Header,
                region.Body,
                region.BackEdges.Select(edge => edgeMap[edge]).ToList(),
                region.MaxIterations,
                region.Policy,
                region.ParentId,
                region.Depth,
                region.Kind,
                region.Entries.Select(entry => new LoopEntry(
                    entry.Id,
                    entry.Header,
                    entry.Body,
                    entry.BackEdges.Select(edge => edgeMap[edge]).ToList(),
                    entry.MaxIterations,
                    entry.Policy,
                    entry.ParentEntryIds)).ToList()))
            .ToList();

        var plan = new GraphPlan(
            mode,
            CapabilitiesFor(mode, topology, loopRegions.Count > 0),
            nodePlans,
            planEdges,
            loopRegions,
            diagnostics);

        // 发射完即挂上引擎图；归档不写它，读回时由 GraphPlan.OnDeserialized 重建。
        EngineGraphCompiler.Build(plan);

        return CompiledGraph.Create(plan: plan);
    }

    private static Dictionary<INodeComponent, int> BuildComponentMap(
        IReadOnlyList<IGraphComponent> components,
        IEqualityComparer<INodeComponent> comparer)
    {
        var map = new Dictionary<INodeComponent, int>(comparer);
        for (var ci = 0; ci < components.Count; ci++)
            foreach (var node in components[ci].Nodes) map[node] = ci;

        return map;
    }

    private static int MinIndex(GraphAnalysis analysis, int componentIndex)
    {
        var min = int.MaxValue;
        foreach (var node in analysis.Components[componentIndex].Nodes)
            min = Math.Min(min, analysis.Topology.IndexOf(node));
        return min;
    }

    // 每个节点属于哪些区域，外层在前。区域体包含后代，所以一个节点可以出现在多条路径上。
    private static Dictionary<INodeComponent, List<RegionInfo>> BuildLoopPaths(
        List<RegionInfo> regions,
        IEqualityComparer<INodeComponent> comparer)
    {
        var result = new Dictionary<INodeComponent, List<RegionInfo>>(comparer);
        foreach (var region in regions.OrderBy(r => r.Depth).ThenBy(r => r.Id))
        {
            foreach (var node in region.Body)
            {
                if (!result.TryGetValue(node, out var path))
                {
                    path = [];
                    result[node] = path;
                }
                path.Add(region);
            }
        }

        return result;
    }

    private static Dictionary<int, List<TopologyEdge>> BuildInternalEdges(
        IGraphTopology topology,
        IReadOnlyDictionary<INodeComponent, int> compOf)
    {
        var result = new Dictionary<int, List<TopologyEdge>>();
        foreach (var edge in topology.Edges)
        {
            var component = compOf[edge.Sender];
            if (component != compOf[edge.Receiver]) continue;
            if (!result.TryGetValue(component, out var list))
            {
                list = [];
                result[component] = list;
            }
            list.Add(edge);
        }

        return result;
    }

    private static bool HasConditionalGuard(
        RegionInfo region,
        Dictionary<int, List<TopologyEdge>> internalEdgesByComponent,
        Dictionary<TopologyEdge, int> backEdgeRegion,
        Dictionary<INodeComponent, List<RegionInfo>> loopPathOf)
    {
        foreach (var edge in region.BackEdges)
            if (edge.IsConditional) return true;

        if (!internalEdgesByComponent.TryGetValue(region.ComponentIndex, out var internalEdges))
            return false;

        foreach (var edge in internalEdges)
        {
            if (!edge.IsConditional) continue;
            if (OwnerOf(edge, backEdgeRegion, loopPathOf) == region.Id) return true;
        }

        return false;
    }

    // 多入口 entry 的守卫：自己的回边是条件边，或 entry 体内有任一条件边。
    private static bool HasConditionalGuard(
        EntryInfo entry,
        Dictionary<int, List<TopologyEdge>> internalEdgesByComponent,
        IReadOnlyDictionary<INodeComponent, int> compOf)
    {
        foreach (var edge in entry.BackEdges)
            if (edge.IsConditional) return true;

        if (!compOf.TryGetValue(entry.Header, out var componentIndex)) return false;
        if (!internalEdgesByComponent.TryGetValue(componentIndex, out var internalEdges)) return false;

        foreach (var edge in internalEdges)
        {
            if (!edge.IsConditional) continue;
            if (entry.BodySet.Contains(edge.Sender) && entry.BodySet.Contains(edge.Receiver)) return true;
        }

        return false;
    }

    // 回边属于它的 header 区域；其余内部边属于两端共同的最内层区域；跨分量/跨兄弟为 -1。
    private static int OwnerOf(
        TopologyEdge edge,
        Dictionary<TopologyEdge, int> backEdgeRegion,
        Dictionary<INodeComponent, List<RegionInfo>> loopPathOf)
    {
        if (backEdgeRegion.TryGetValue(edge, out var owner)) return owner;
        return CommonInnermost(edge.Sender, edge.Receiver, loopPathOf);
    }

    private static int CommonInnermost(
        INodeComponent sender,
        INodeComponent receiver,
        Dictionary<INodeComponent, List<RegionInfo>> loopPathOf)
    {
        if (!loopPathOf.TryGetValue(sender, out var senderPath)) return -1;
        if (!loopPathOf.TryGetValue(receiver, out var receiverPath)) return -1;

        var best = -1;
        var depth = -1;
        foreach (var candidate in senderPath)
        {
            if (candidate.Depth <= depth) continue;
            if (!ContainsRegion(receiverPath, candidate.Id)) continue;
            best = candidate.Id;
            depth = candidate.Depth;
        }

        return best;
    }

    private static bool ContainsRegion(List<RegionInfo> path, int regionId)
    {
        foreach (var region in path)
            if (region.Id == regionId) return true;
        return false;
    }

    private static async Task<LoopPolicyOptions?> ResolveLoopPolicyAsync(
        INodeComponent header,
        WorkflowCompileOptions options,
        IEngineSignalPort signalPort,
        CancellationToken ct)
    {
        if (options.LoopPolicyResolver is { } resolver) return resolver(header);

        // 节点的自由模式入口（组件 handler 优先，helper 次之）在推断之前回答问题。
        var signal = new ProvideLoopPolicySignal();
        var response = await NodeFreeModeDispatch
            .GetLoopPolicyAsync(header, signal, SignalContext(signal, header), signalPort, ct)
            .ConfigureAwait(false);
        return response.Handled ? response.Value : null;
    }

    private static async Task<JoinPolicyKind> ResolveJoinPolicyAsync(
        INodeComponent node,
        IReadOnlyList<PlanEdge> incoming,
        IReadOnlyList<INodeComponent> inputNodes,
        WorkflowCompileOptions options,
        IEngineSignalPort signalPort,
        IReadOnlyDictionary<INodeComponent, bool> mayBeInactive,
        IReadOnlyDictionary<INodeComponent, int> compOf,
        ISet<int> cyclicComponents,
        CancellationToken ct)
    {
        // 显式编译选项优先；节点自己的回答次之；都没有才用结构推断。
        if (options.JoinPolicyResolver is { } resolver) return resolver(node, inputNodes);

        var signal = new ProvideJoinPolicySignal();
        var response = await NodeFreeModeDispatch
            .GetJoinPolicyAsync(node, signal, SignalContext(signal, node), signalPort, ct)
            .ConfigureAwait(false);
        if (response.Handled && response.Value is { } supplied) return supplied;

        foreach (var edge in incoming)
        {
            if (edge.IsConditional || edge.IsBackEdge) return JoinPolicyKind.WaitAllActive;
            if (mayBeInactive.TryGetValue(edge.Sender, out var inactive) && inactive)
                return JoinPolicyKind.WaitAllActive;
            if (cyclicComponents.Contains(compOf[edge.Sender]))
                return JoinPolicyKind.WaitAllActive;
        }

        // WaitAny 从不推断：它改变数据合并语义，只能由调用方显式要求。
        return JoinPolicyKind.WaitAll;
    }

    // 规范拓扑序：Kahn 按分量推进，同层按发现序号取小；环内成员按发现序号依次输出。
    private static Dictionary<INodeComponent, int> ComputeNodeOrder(
        IGraphTopology topology,
        IReadOnlyList<IGraphComponent> components,
        IReadOnlyDictionary<INodeComponent, int> compOf,
        out List<int> componentOrder)
    {
        var count = components.Count;
        var minIndex = new int[count];
        for (var ci = 0; ci < count; ci++)
        {
            minIndex[ci] = int.MaxValue;
            foreach (var node in components[ci].Nodes)
                minIndex[ci] = Math.Min(minIndex[ci], topology.IndexOf(node));
        }

        var successors = new HashSet<int>[count];
        var predecessors = new HashSet<int>[count];
        for (var ci = 0; ci < count; ci++)
        {
            successors[ci] = [];
            predecessors[ci] = [];
        }

        foreach (var edge in topology.Edges)
        {
            var sender = compOf[edge.Sender];
            var receiver = compOf[edge.Receiver];
            if (sender == receiver) continue;
            successors[sender].Add(receiver);
            predecessors[receiver].Add(sender);
        }

        var indegree = new int[count];
        for (var ci = 0; ci < count; ci++) indegree[ci] = predecessors[ci].Count;

        var ready = new SortedSet<(int MinIndex, int Component)>();
        for (var ci = 0; ci < count; ci++)
            if (indegree[ci] == 0) ready.Add((minIndex[ci], ci));

        componentOrder = new List<int>(count);
        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;
        var orderOf = new Dictionary<INodeComponent, int>(comparer);
        var next = 0;

        while (ready.Count > 0)
        {
            var item = ready.Min;
            ready.Remove(item);
            var ci = item.Component;
            componentOrder.Add(ci);

            foreach (var node in components[ci].Nodes)
                orderOf[node] = next++;

            foreach (var successor in successors[ci].OrderBy(x => minIndex[x]))
                if (--indegree[successor] == 0)
                    ready.Add((minIndex[successor], successor));
        }

        // 缩合图必然无环；兜底只为防御，保证每个节点都有规范序号。
        if (next < topology.Nodes.Count)
        {
            foreach (var node in topology.Nodes)
                if (!orderOf.ContainsKey(node)) orderOf[node] = next++;
        }

        return orderOf;
    }

    private static Dictionary<TopologyEdge, PlanEdge> BuildPlanEdges(
        IGraphTopology topology,
        IReadOnlyDictionary<INodeComponent, int> orderOf,
        IReadOnlyDictionary<INodeComponent, int> compOf,
        Dictionary<TopologyEdge, int> backEdgeRegion,
        Dictionary<INodeComponent, List<RegionInfo>> loopPathOf,
        out List<PlanEdge> planEdges)
    {
        planEdges = new List<PlanEdge>(topology.Edges.Count);
        var edgeMap = new Dictionary<TopologyEdge, PlanEdge>();
        var ordinals = new Dictionary<(string Sender, string Receiver), int>();

        foreach (var edge in topology.Edges)
        {
            var senderKey = NodeKey(edge.Sender, orderOf);
            var receiverKey = NodeKey(edge.Receiver, orderOf);
            var pair = (senderKey, receiverKey);
            ordinals.TryGetValue(pair, out var ordinal);
            ordinals[pair] = ordinal + 1;

            var isBackEdge = backEdgeRegion.ContainsKey(edge);
            var loopRegionId = isBackEdge
                ? backEdgeRegion[edge]
                : compOf[edge.Sender] == compOf[edge.Receiver]
                    ? CommonInnermost(edge.Sender, edge.Receiver, loopPathOf)
                    : -1;

            var planEdge = new PlanEdge(
                planEdges.Count,
                senderKey + "->" + receiverKey + "#" + ordinal.ToString(CultureInfo.InvariantCulture),
                edge.Sender,
                edge.Receiver,
                edge.SenderSlot,
                edge.ReceiverSlot,
                edge.RouteKey,
                edge.IsConditional,
                isBackEdge,
                // 非路由的条件边才需要运行期验证；普通边不额外打一趟信号。
                edge.IsConditional && edge.RouteKey is null,
                loopRegionId)
            {
                // 枚举键要记住类型名：反序列化后数字才能变回枚举，动态路由器才匹配得到边。
                RouteKeyTypeName = CompileKeyNormalizer.TypeNameOf(edge.RouteKey),
            };

            planEdges.Add(planEdge);
            edgeMap[edge] = planEdge;
        }

        return edgeMap;
    }

    // 一个节点是否可能不产生值：入口不会；无环节点只有当所有入边都不保证到达时才可能不产生。
    private static Dictionary<INodeComponent, bool> ComputeMayBeInactive(
        GraphAnalysis analysis,
        IReadOnlyDictionary<INodeComponent, int> compOf,
        IReadOnlyDictionary<int, List<RegionInfo>> regionsByComponent,
        IReadOnlyList<int> componentOrder,
        IReadOnlyDictionary<INodeComponent, List<PlanEdge>> incomingByNode,
        IEqualityComparer<INodeComponent> comparer)
    {
        var result = new Dictionary<INodeComponent, bool>(comparer);

        foreach (var ci in componentOrder)
        {
            var component = analysis.Components[ci];

            if (component.IsCyclic)
            {
                if (!regionsByComponent.TryGetValue(ci, out var regions) || regions.Count == 0) continue;

                var header = regions[0].Header;
                foreach (var region in regions)
                {
                    if (region.Depth != 0) continue;
                    header = region.Header;
                    break;
                }

                var external = incomingByNode[header]
                    .Where(edge => compOf[edge.Sender] != ci)
                    .ToList();
                var inactive = external.Count > 0 &&
                               external.All(edge => edge.IsConditional ||
                                                    (result.TryGetValue(edge.Sender, out var value) && value));

                foreach (var member in component.Nodes) result[member] = inactive;
                continue;
            }

            var node = component.Nodes[0];
            var incoming = incomingByNode[node];
            var nodeInactive = incoming.Count > 0 &&
                               incoming.All(edge => edge.IsConditional ||
                                                    (result.TryGetValue(edge.Sender, out var value) && value));
            result[node] = nodeInactive;
        }

        return result;
    }

    private static List<INodeComponent> DistinctSenders(
        IReadOnlyList<PlanEdge> incoming,
        IEqualityComparer<INodeComponent> comparer)
    {
        var seen = new HashSet<INodeComponent>(comparer);
        var result = new List<INodeComponent>(incoming.Count);
        foreach (var edge in incoming)
            if (seen.Add(edge.Sender)) result.Add(edge.Sender);

        return result;
    }

    private static string NodeKey(
        INodeComponent node,
        IReadOnlyDictionary<INodeComponent, int> orderOf)
    {
        if (node is IRuntimeIdentifiable identifiable && !string.IsNullOrEmpty(identifiable.RuntimeId))
            return identifiable.RuntimeId;

        return node.GetType().Name + "#" + orderOf[node].ToString(CultureInfo.InvariantCulture);
    }

    private static GraphCapabilities CapabilitiesFor(
        GraphMode mode, IGraphTopology topology, bool hasLoops)
    {
        var capabilities = mode switch
        {
            // PNFJ 计划只承诺旧快路径的四种能力；边/汇合/循环标志由下方拓扑补充。
            GraphMode.Pnfj =>
                GraphCapabilities.ForkJoin | GraphCapabilities.Checkpoint |
                GraphCapabilities.Redirect | GraphCapabilities.ParallelBranches,
            GraphMode.SeriesParallel =>
                GraphCapabilities.ForkJoin | GraphCapabilities.ConditionalEdges |
                GraphCapabilities.JoinPolicies | GraphCapabilities.Checkpoint | GraphCapabilities.Redirect,
            GraphMode.Dag =>
                GraphCapabilities.ForkJoin | GraphCapabilities.ConditionalEdges |
                GraphCapabilities.MultiEntry | GraphCapabilities.JoinPolicies |
                GraphCapabilities.Checkpoint | GraphCapabilities.Redirect,
            GraphMode.Cyclic =>
                GraphCapabilities.ForkJoin | GraphCapabilities.ConditionalEdges |
                GraphCapabilities.MultiEntry | GraphCapabilities.JoinPolicies |
                GraphCapabilities.Checkpoint | GraphCapabilities.Redirect |
                GraphCapabilities.LoopRegions | GraphCapabilities.Tokens,
            _ => GraphCapabilities.None,
        };

        if (topology.Entries.Count > 1) capabilities |= GraphCapabilities.MultiEntry;
        if (hasLoops) capabilities |= GraphCapabilities.LoopRegions | GraphCapabilities.Tokens;

        return capabilities;
    }

    private static EngineSignalContext SignalContext(IEngineSignal signal, INodeComponent node)
        => new(signal, node, null, null, null, null, NoOpEngineSignalPublisher.Instance);

    private sealed class RegionInfo
    {
        public int Id;
        public int ComponentIndex;
        public int ParentId = -1;
        public int Depth;
        public LoopRegionKind Kind = LoopRegionKind.Natural;
        public INodeComponent Header = null!;
        public IReadOnlyList<INodeComponent> Body = [];
        public List<TopologyEdge> BackEdges = [];
        public List<EntryInfo> Entries = [];
        public int MaxIterations;
        public LoopPolicyKind Policy;
    }

    private sealed class EntryInfo
    {
        public int Id;
        public INodeComponent Header = null!;
        public IReadOnlyList<INodeComponent> Body = [];
        public HashSet<INodeComponent> BodySet = null!;
        public List<TopologyEdge> BackEdges = [];
        public int ParentIndex = -1;
        public IReadOnlyList<int> ParentEntryIds = [];
        public int MaxIterations;
        public LoopPolicyKind Policy;
    }
}
