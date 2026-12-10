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
// 它只构造计划，不执行；运行时语义（就绪队列、token、循环体驱动）属于下一阶段。
internal static class GraphPlanEmitter
{
    public static async Task<CompiledGraph> EmitAsync(
        GraphAnalysis analysis,
        GraphMode mode,
        CompilePlanOptions options,
        IEngineSignalPort signalPort,
        CancellationToken ct)
    {
        var topology = analysis.Topology;
        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;
        var diagnostics = new List<PlanDiagnostic>(analysis.Diagnostics);

        var compOf = BuildComponentMap(analysis.Components, comparer);
        var cyclicComponents = new HashSet<int>();
        var regions = new Dictionary<int, RegionInfo>();
        var backEdges = new HashSet<TopologyEdge>();

        // 区域编号按分量内最小发现序号排序，保证同一张图每次拿到同一组 Id。
        var cyclicOrder = new List<int>();
        for (var ci = 0; ci < analysis.Components.Count; ci++)
            if (analysis.Components[ci].IsCyclic) cyclicOrder.Add(ci);
        cyclicOrder.Sort((left, right) => MinIndex(analysis, left).CompareTo(MinIndex(analysis, right)));

        var nextRegionId = 0;
        foreach (var ci in cyclicOrder)
        {
            var component = analysis.Components[ci];
            cyclicComponents.Add(ci);

            var region = BuildRegion(
                topology, ci, component, compOf, nextRegionId++);
            foreach (var edge in region.BackEdges) backEdges.Add(edge);

            var policy = await ResolveLoopPolicyAsync(
                region.Header, options, signalPort, ct).ConfigureAwait(false);
            var maxIterations = policy?.MaxIterations > 0
                ? policy.MaxIterations
                : options.DefaultMaxLoopIterations;

            var hasConditionalGuard = region.BackEdges.Any(edge => edge.IsConditional) ||
                                      InternalEdges(topology, compOf, ci).Any(edge => edge.IsConditional);

            // 有限上限本身就是守卫；既无上限又无条件边才是无界环。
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
            regions[ci] = region;
        }

        if (diagnostics.Any(d => d.Level == WorkflowDiagnosticLevel.Error))
            throw new WorkflowCompilationException(diagnostics
                .Where(d => d.Level == WorkflowDiagnosticLevel.Error)
                .Select(d => new WorkflowCompilationError(d.Code, d.Message, d.Node))
                .ToArray());

        var orderOf = ComputeNodeOrder(
            topology, analysis.Components, compOf, out var componentOrder);

        var edgeMap = BuildPlanEdges(
            topology, orderOf, compOf, regions, backEdges, out var planEdges);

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
            analysis, compOf, regions, componentOrder, incomingByNode, comparer);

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

            var ci = compOf[node];
            regions.TryGetValue(ci, out var region);
            nodePlans.Add(new NodePlan(
                node,
                orderOf[node],
                inputNodes,
                incoming,
                outgoing,
                joinPolicy,
                activation,
                region is null ? -1 : analysis.Components[ci].Id,
                region is not null && ReferenceEquals(region.Header, node),
                region is null ? 0 : 1,
                outgoing.Count == 0));
        }

        var loopRegions = regions.Values
            .OrderBy(region => region.Id)
            .Select(region => new LoopRegion(
                region.Id,
                region.Header,
                region.Body,
                region.BackEdges.Select(edge => edgeMap[edge]).ToList(),
                region.MaxIterations,
                region.Policy))
            .ToList();

        var plan = new GraphPlan(
            mode,
            CapabilitiesFor(mode, topology, loopRegions.Count > 0),
            nodePlans,
            planEdges,
            loopRegions,
            diagnostics);

        return CompiledGraph.Create(
            entries: new CompileSegment[] { new PlanSegment { Plan = plan } },
            plan: plan);
    }

    private static Dictionary<INodeComponent, int> BuildComponentMap(
        IReadOnlyList<StronglyConnectedComponent> components,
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

    private static RegionInfo BuildRegion(
        GraphTopology topology,
        int componentIndex,
        StronglyConnectedComponent component,
        IReadOnlyDictionary<INodeComponent, int> compOf,
        int regionId)
    {
        var header = component.Nodes[0];
        foreach (var node in component.Nodes)
        {
            if (topology.IncomingEdges[node].Any(edge => compOf[edge.Sender] != componentIndex))
            {
                header = node;
                break;
            }
        }

        // 从 header 做生成树；树外的分量内边（含自环）就是回边。
        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;
        var visited = new HashSet<INodeComponent>(comparer) { header };
        var treeEdges = new HashSet<TopologyEdge>();
        var queue = new Queue<INodeComponent>();
        queue.Enqueue(header);

        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            foreach (var edge in topology.OutgoingEdges[node])
            {
                if (compOf[edge.Receiver] != componentIndex) continue;
                if (!visited.Add(edge.Receiver)) continue;
                treeEdges.Add(edge);
                queue.Enqueue(edge.Receiver);
            }
        }

        var backEdges = InternalEdges(topology, compOf, componentIndex)
            .Where(edge => !treeEdges.Contains(edge))
            .ToList();

        return new RegionInfo
        {
            Id = regionId,
            ComponentIndex = componentIndex,
            Header = header,
            Body = component.Nodes,
            BackEdges = backEdges,
        };
    }

    private static List<TopologyEdge> InternalEdges(
        GraphTopology topology,
        IReadOnlyDictionary<INodeComponent, int> compOf,
        int componentIndex)
    {
        var result = new List<TopologyEdge>();
        foreach (var edge in topology.Edges)
            if (compOf[edge.Sender] == componentIndex && compOf[edge.Receiver] == componentIndex)
                result.Add(edge);

        return result;
    }

    private static async Task<LoopPolicyOptions?> ResolveLoopPolicyAsync(
        INodeComponent header,
        CompilePlanOptions options,
        IEngineSignalPort signalPort,
        CancellationToken ct)
    {
        if (options.LoopPolicyResolver is { } resolver) return resolver(header);

        var signal = new ProvideLoopPolicySignal();
        var response = await signalPort
            .SendAsync(header, signal, SignalContext(signal, header), ct)
            .ConfigureAwait(false);
        return response.Handled ? response.Value : null;
    }

    private static async Task<JoinPolicyKind> ResolveJoinPolicyAsync(
        INodeComponent node,
        IReadOnlyList<PlanEdge> incoming,
        IReadOnlyList<INodeComponent> inputNodes,
        CompilePlanOptions options,
        IEngineSignalPort signalPort,
        IReadOnlyDictionary<INodeComponent, bool> mayBeInactive,
        IReadOnlyDictionary<INodeComponent, int> compOf,
        ISet<int> cyclicComponents,
        CancellationToken ct)
    {
        // 显式编译选项优先；节点自己的回答次之；都没有才用结构推断。
        if (options.JoinPolicyResolver is { } resolver) return resolver(node, inputNodes);

        var signal = new ProvideJoinPolicySignal();
        var response = await signalPort
            .SendAsync(node, signal, SignalContext(signal, node), ct)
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
        GraphTopology topology,
        IReadOnlyList<StronglyConnectedComponent> components,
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
        GraphTopology topology,
        IReadOnlyDictionary<INodeComponent, int> orderOf,
        IReadOnlyDictionary<INodeComponent, int> compOf,
        IReadOnlyDictionary<int, RegionInfo> regions,
        ISet<TopologyEdge> backEdges,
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

            var senderComponent = compOf[edge.Sender];
            var isInternal = senderComponent == compOf[edge.Receiver];
            var loopRegionId = isInternal && regions.TryGetValue(senderComponent, out var region)
                ? region.Id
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
                backEdges.Contains(edge),
                // 非路由的条件边才需要运行期验证；普通边不额外打一趟信号。
                edge.IsConditional && edge.RouteKey is null,
                loopRegionId);

            planEdges.Add(planEdge);
            edgeMap[edge] = planEdge;
        }

        return edgeMap;
    }

    // 一个节点是否可能不产生值：入口不会；无环节点只有当所有入边都不保证到达时才可能不产生。
    private static Dictionary<INodeComponent, bool> ComputeMayBeInactive(
        GraphAnalysis analysis,
        IReadOnlyDictionary<INodeComponent, int> compOf,
        IReadOnlyDictionary<int, RegionInfo> regions,
        IReadOnlyList<int> componentOrder,
        IReadOnlyDictionary<INodeComponent, List<PlanEdge>> incomingByNode,
        IEqualityComparer<INodeComponent> comparer)
    {
        var result = new Dictionary<INodeComponent, bool>(comparer);

        foreach (var ci in componentOrder)
        {
            var component = analysis.Components[ci];
            var cyclic = component.IsCyclic;

            bool inactive;
            if (cyclic)
            {
                var header = regions[ci].Header;
                var external = incomingByNode[header]
                    .Where(edge => compOf[edge.Sender] != ci)
                    .ToList();
                inactive = external.Count > 0 &&
                           external.All(edge => edge.IsConditional ||
                                                (result.TryGetValue(edge.Sender, out var value) && value));

                foreach (var member in component.Nodes) result[member] = inactive;
                continue;
            }

            var node = component.Nodes[0];
            var incoming = incomingByNode[node];
            inactive = incoming.Count > 0 &&
                       incoming.All(edge => edge.IsConditional ||
                                            (result.TryGetValue(edge.Sender, out var value) && value));
            result[node] = inactive;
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
        GraphMode mode, GraphTopology topology, bool hasLoops)
    {
        var capabilities = mode switch
        {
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
                GraphCapabilities.Checkpoint | GraphCapabilities.LoopRegions | GraphCapabilities.Tokens,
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
        public INodeComponent Header = null!;
        public IReadOnlyList<INodeComponent> Body = [];
        public List<TopologyEdge> BackEdges = [];
        public int MaxIterations;
        public LoopPolicyKind Policy;
    }
}
