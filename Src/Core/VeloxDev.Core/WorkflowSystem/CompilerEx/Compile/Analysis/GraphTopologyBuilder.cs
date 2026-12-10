using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 把模型里的槽连接读成一张显式拓扑快照。它是分析器的唯一输入；结构化编译器仍走自己的 DFS，
// 两者对「哪些边有效」的判定必须一致，所以这里逐条复刻 CompileValidateEdge 与静态路由剪枝。
internal static class GraphTopologyBuilder
{
    public static Task<GraphTopology> BuildAsync(
        INodeComponent start,
        CancellationToken ct = default,
        IEngineSignalPort? signalPort = null,
        Func<INodeComponent, Task<object?>>? routeKeyResolver = null,
        Action<CompileContext>? configureContext = null,
        IWorkflowServiceProvider? services = null,
        ISet<INodeComponent>? restrictTo = null)
        => BuildAsync(new[] { start }, ct, signalPort, routeKeyResolver, configureContext, services, restrictTo);

    public static async Task<GraphTopology> BuildAsync(
        IReadOnlyList<INodeComponent> starts,
        CancellationToken ct = default,
        IEngineSignalPort? signalPort = null,
        Func<INodeComponent, Task<object?>>? routeKeyResolver = null,
        Action<CompileContext>? configureContext = null,
        IWorkflowServiceProvider? services = null,
        ISet<INodeComponent>? restrictTo = null)
    {
        if (starts is null) throw new ArgumentNullException(nameof(starts));

        var port = signalPort ?? DefaultEngineSignalPort.Instance;
        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;

        var nodes = new List<INodeComponent>();
        var nodeIndex = new Dictionary<INodeComponent, int>(comparer);
        var edges = new List<TopologyEdge>();
        var edgeKeys = new HashSet<(int Sender, int Receiver, object? RouteKey)>();
        var discovered = new HashSet<INodeComponent>(comparer);
        var queue = new Queue<INodeComponent>();

        void Discover(INodeComponent node)
        {
            // restrictTo 只用于反向锥：锥外的槽连接既不登记节点也不进入拓扑。
            if (node is null) return;
            if (restrictTo is not null && !restrictTo.Contains(node)) return;
            if (!discovered.Add(node)) return;
            nodeIndex[node] = nodes.Count;
            nodes.Add(node);
            queue.Enqueue(node);
        }

        foreach (var start in starts)
            Discover(start);

        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var node = queue.Dequeue();
            var outgoing = await ReadOutgoingAsync(
                node, nodeIndex, port, routeKeyResolver, configureContext, services, restrictTo, ct).ConfigureAwait(false);

            foreach (var edge in outgoing)
            {
                // 接收端可能是第一次出现：先登记再计算键，保证索引存在。
                if (!nodeIndex.ContainsKey(edge.Receiver))
                    Discover(edge.Receiver);

                var key = (nodeIndex[edge.Sender], nodeIndex[edge.Receiver], edge.RouteKey);
                if (edgeKeys.Add(key))
                    edges.Add(edge);
            }
        }

        return BuildSnapshot(nodes, edges, comparer);
    }

    private static async Task<List<TopologyEdge>> ReadOutgoingAsync(
        INodeComponent node,
        IReadOnlyDictionary<INodeComponent, int> nodeIndex,
        IEngineSignalPort port,
        Func<INodeComponent, Task<object?>>? routeKeyResolver,
        Action<CompileContext>? configureContext,
        IWorkflowServiceProvider? services,
        ISet<INodeComponent>? restrictTo,
        CancellationToken ct)
    {
        var result = new List<TopologyEdge>();

        // 路由器：路由表是条件边的权威来源；静态路由只保留编译期选中的键。
        var routerSignal = new ProvideRouterContextSignal();
        var routerResponse = await port
            .SendAsync(node, routerSignal, Context(routerSignal, node, null), ct)
            .ConfigureAwait(false);
        var table = routerResponse.Handled ? routerResponse.Value : null;

        if (table is not null)
        {
            var routeKey = await ResolveRouteKeyAsync(node, port, routeKeyResolver, ct).ConfigureAwait(false);
            var isDynamic = routeKey is null;

            foreach (var entry in table)
            {
                if (entry.Value is null) continue;
                if (!isDynamic && !Equals(entry.Key, routeKey)) continue;

                foreach (var target in entry.Value)
                {
                    if (target is null) continue;
                    if (restrictTo is not null && !restrictTo.Contains(target)) continue;
                    FindSlotPair(node, target, out var senderSlot, out var receiverSlot);
                    result.Add(new TopologyEdge(
                        node, target, senderSlot, receiverSlot, entry.Key, IsConditional: true));
                }
            }

            return result;
        }

        // 普通节点：每条槽连接先过 CompileValidateEdge；拒绝的边按未连接处理，不进入拓扑。
        // 没有 helper 的发送端在结构化编译器里同样不被读取。
        if (node.GetHelper() is null) return result;

        foreach (var sender in node.Slots)
        {
            if (sender?.Targets is null) continue;
            foreach (var receiver in sender.Targets)
            {
                ct.ThrowIfCancellationRequested();
                if (receiver is null) continue;
                var target = receiver.Parent;
                if (target is null) continue;
                if (restrictTo is not null && !restrictTo.Contains(target)) continue;

                var compile = new CompileContext
                {
                    Order = nodeIndex.TryGetValue(node, out var order) ? order : -1,
                    ChainIndex = -1,
                    Offset = 0,
                    Sender = sender,
                    Receiver = receiver,
                    Services = services,
                };
                configureContext?.Invoke(compile);

                if (!await ValidateEdgeAsync(node, sender, receiver, compile, port, ct).ConfigureAwait(false))
                    continue;

                result.Add(new TopologyEdge(
                    node, target, sender, receiver, RouteKey: null, IsConditional: false));
            }
        }

        return result;
    }

    private static async Task<object?> ResolveRouteKeyAsync(
        INodeComponent node,
        IEngineSignalPort port,
        Func<INodeComponent, Task<object?>>? routeKeyResolver,
        CancellationToken ct)
    {
        if (routeKeyResolver is not null)
            return await routeKeyResolver(node).ConfigureAwait(false);

        var signal = new CompileResolveRouteKeySignal(null);
        var response = await port
            .SendAsync(node, signal, Context(signal, node, null), ct)
            .ConfigureAwait(false);
        return response.Handled ? response.Value : null;
    }

    private static async Task<bool> ValidateEdgeAsync(
        INodeComponent node,
        ISlotComponent sender,
        ISlotComponent receiver,
        CompileContext compile,
        IEngineSignalPort port,
        CancellationToken ct)
    {
        var signal = new CompileValidateEdgeSignal(sender, receiver);
        var response = await port
            .SendAsync(node, signal, Context(signal, node, compile), ct)
            .ConfigureAwait(false);
        return response.Handled ? response.Value : true;
    }

    private static EngineSignalContext Context(
        IEngineSignal signal, INodeComponent node, CompileContext? compile)
        => new(signal, node, compile, compile, null, null, NoOpEngineSignalPublisher.Instance);

    private static void FindSlotPair(
        INodeComponent senderNode,
        INodeComponent receiverNode,
        out ISlotComponent? senderSlot,
        out ISlotComponent? receiverSlot)
    {
        senderSlot = null;
        receiverSlot = null;

        foreach (var candidate in senderNode.Slots)
        {
            if (candidate?.Targets is null) continue;
            foreach (var receiver in candidate.Targets)
            {
                if (!ReferenceEquals(receiver?.Parent, receiverNode)) continue;
                senderSlot = candidate;
                receiverSlot = receiver;
                return;
            }
        }
    }

    private static GraphTopology BuildSnapshot(
        List<INodeComponent> nodes,
        List<TopologyEdge> edges,
        IEqualityComparer<INodeComponent> comparer)
    {
        var predecessors = new Dictionary<INodeComponent, List<INodeComponent>>(comparer);
        var successors = new Dictionary<INodeComponent, List<INodeComponent>>(comparer);
        var incoming = new Dictionary<INodeComponent, List<TopologyEdge>>(comparer);
        var outgoing = new Dictionary<INodeComponent, List<TopologyEdge>>(comparer);

        foreach (var node in nodes)
        {
            predecessors[node] = [];
            successors[node] = [];
            incoming[node] = [];
            outgoing[node] = [];
        }

        foreach (var edge in edges)
        {
            AddDistinct(successors[edge.Sender], edge.Receiver, comparer);
            AddDistinct(predecessors[edge.Receiver], edge.Sender, comparer);
            outgoing[edge.Sender].Add(edge);
            incoming[edge.Receiver].Add(edge);
        }

        var entries = new List<INodeComponent>();
        var sinks = new List<INodeComponent>();
        foreach (var node in nodes)
        {
            if (predecessors[node].Count == 0) entries.Add(node);
            if (successors[node].Count == 0) sinks.Add(node);
        }

        return new GraphTopology(
            nodes,
            edges,
            entries,
            sinks,
            Freeze(predecessors),
            Freeze(successors),
            FreezeEdges(incoming),
            FreezeEdges(outgoing));
    }

    private static void AddDistinct(
        List<INodeComponent> list, INodeComponent item, IEqualityComparer<INodeComponent> comparer)
    {
        foreach (var existing in list)
            if (comparer.Equals(existing, item)) return;
        list.Add(item);
    }

    private static IReadOnlyDictionary<INodeComponent, IReadOnlyList<INodeComponent>> Freeze(
        Dictionary<INodeComponent, List<INodeComponent>> source)
    {
        var result = new Dictionary<INodeComponent, IReadOnlyList<INodeComponent>>(
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        foreach (var entry in source)
            result[entry.Key] = entry.Value;
        return result;
    }

    private static IReadOnlyDictionary<INodeComponent, IReadOnlyList<TopologyEdge>> FreezeEdges(
        Dictionary<INodeComponent, List<TopologyEdge>> source)
    {
        var result = new Dictionary<INodeComponent, IReadOnlyList<TopologyEdge>>(
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        foreach (var entry in source)
            result[entry.Key] = entry.Value;
        return result;
    }
}
