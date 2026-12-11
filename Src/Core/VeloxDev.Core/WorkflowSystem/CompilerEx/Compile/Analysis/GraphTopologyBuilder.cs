using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 把模型里的槽连接读成一张显式拓扑快照。它是分析器的唯一输入；结构化编译器仍走自己的 DFS，
// 两者对「哪些边有效」的判定必须一致，所以这里逐条复刻 CompileValidateEdge 与静态路由剪枝。
/// <summary>
/// The built-in <see cref="IGraphTopologyBuilder"/>: reads slot connections and router tables into an immutable
/// topology snapshot.
/// </summary>
/// <remarks>
/// The builder only reads public component contracts (<see cref="INodeComponent.Slots"/>, the router signals and
/// <see cref="CompileContext"/>); it mirrors the structured compiler's edge validation so both channels agree on which
/// edges exist. It is stateless: every build allocates its own lists, and concurrent builds are independent.
/// </remarks>
public sealed class GraphTopologyBuilder : IGraphTopologyBuilder
{
    /// <summary>The shared stateless instance.</summary>
    public static GraphTopologyBuilder Instance { get; } = new();

    private GraphTopologyBuilder()
    {
    }

    /// <inheritdoc />
    public Task<IGraphTopology> BuildAsync(GraphTopologyRequest request, CancellationToken ct = default)
        => BuildCoreAsync(request, ct);

    /// <summary>Builds a topology that starts at one node.</summary>
    /// <param name="start">The discovery root.</param>
    /// <param name="ct">Cancels the walk between nodes.</param>
    /// <param name="signalPort">The signal port; <see langword="null"/> uses the default.</param>
    /// <param name="routeKeyResolver">Overrides the compile-time route key query.</param>
    /// <param name="configureContext">Called on every <see cref="CompileContext"/> before edge validation.</param>
    /// <param name="services">The compile-scoped services.</param>
    /// <param name="restrictTo">When set, nodes outside the set are neither discovered nor traversed.</param>
    /// <returns>The immutable topology snapshot.</returns>
    public Task<IGraphTopology> BuildAsync(
        INodeComponent start,
        CancellationToken ct = default,
        IEngineSignalPort? signalPort = null,
        Func<INodeComponent, Task<object?>>? routeKeyResolver = null,
        Action<CompileContext>? configureContext = null,
        IWorkflowServiceProvider? services = null,
        ISet<INodeComponent>? restrictTo = null)
        => BuildAsync(
            new GraphTopologyRequest(
                new[] { start },
                new GraphTopologyOptions(),
                restrictTo,
                routeKeyResolver,
                configureContext,
                signalPort,
                services),
            ct);

    /// <summary>Builds a topology that starts at every node in <paramref name="starts"/>.</summary>
    /// <param name="starts">The discovery roots.</param>
    /// <param name="ct">Cancels the walk between nodes.</param>
    /// <param name="signalPort">The signal port; <see langword="null"/> uses the default.</param>
    /// <param name="routeKeyResolver">Overrides the compile-time route key query.</param>
    /// <param name="configureContext">Called on every <see cref="CompileContext"/> before edge validation.</param>
    /// <param name="services">The compile-scoped services.</param>
    /// <param name="restrictTo">When set, nodes outside the set are neither discovered nor traversed.</param>
    /// <returns>The immutable topology snapshot.</returns>
    public Task<IGraphTopology> BuildAsync(
        IReadOnlyList<INodeComponent> starts,
        CancellationToken ct = default,
        IEngineSignalPort? signalPort = null,
        Func<INodeComponent, Task<object?>>? routeKeyResolver = null,
        Action<CompileContext>? configureContext = null,
        IWorkflowServiceProvider? services = null,
        ISet<INodeComponent>? restrictTo = null)
        => BuildAsync(
            new GraphTopologyRequest(
                starts,
                new GraphTopologyOptions(),
                restrictTo,
                routeKeyResolver,
                configureContext,
                signalPort,
                services),
            ct);

    private static async Task<IGraphTopology> BuildCoreAsync(GraphTopologyRequest request, CancellationToken ct)
    {
        var starts = request.Starts ?? throw new ArgumentNullException(nameof(request.Starts));
        var options = request.Options ?? new GraphTopologyOptions();
        if (options.MaxNodes < 0)
            throw new ArgumentOutOfRangeException(nameof(request), options.MaxNodes, "MaxNodes must not be negative.");

        var restrictTo = request.RestrictTo;
        var routeKeyResolver = request.RouteKeyResolver;
        var configureContext = request.ConfigureContext;
        var services = request.Services;
        var port = request.SignalPort ?? DefaultEngineSignalPort.Instance;

        if (options.ThrowOnUnreachableStart)
        {
            foreach (var start in starts)
            {
                if (start is null)
                    throw new InvalidOperationException("A topology start is null.");
                if (restrictTo is not null && !restrictTo.Contains(start))
                    throw new InvalidOperationException(
                        "A topology start is outside RestrictTo; the build would produce an empty topology.");
            }
        }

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
            if (options.MaxNodes > 0 && nodes.Count >= options.MaxNodes)
                throw new InvalidOperationException(
                    "The topology exceeds the configured MaxNodes (" + options.MaxNodes + ").");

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
                node, nodeIndex, port, routeKeyResolver, configureContext, services, restrictTo,
                options.IncludeSlotPairs, ct).ConfigureAwait(false);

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
        bool includeSlotPairs,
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
                        node,
                        target,
                        includeSlotPairs ? senderSlot : null,
                        includeSlotPairs ? receiverSlot : null,
                        entry.Key,
                        IsConditional: true));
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
                    node,
                    target,
                    includeSlotPairs ? sender : null,
                    includeSlotPairs ? receiver : null,
                    RouteKey: null,
                    IsConditional: false));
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
