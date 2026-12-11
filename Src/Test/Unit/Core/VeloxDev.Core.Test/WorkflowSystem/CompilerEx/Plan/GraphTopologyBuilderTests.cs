using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// The public topology-builder contract: an external caller can build a topology using only public types, restrict the
/// walk, supply route and signal seams, and can never mutate the returned snapshot.
/// </summary>
[TestClass]
public class GraphTopologyBuilderTests
{
    private sealed class CountingSignalPort : IEngineSignalPort
    {
        private readonly IEngineSignalPort _inner = DefaultEngineSignalPort.Instance;

        public int Calls { get; private set; }

        public Task<EngineSignalResponse<TResult>> SendAsync<TResult>(
            INodeComponent node,
            IEngineSignal<TResult> signal,
            EngineSignalContext context,
            CancellationToken cancellationToken)
        {
            Calls++;
            return _inner.SendAsync(node, signal, context, cancellationToken);
        }

        public Task SendObservationAsync(
            INodeComponent node,
            PipelineObservation observation,
            EngineSignalContext context,
            CancellationToken cancellationToken)
        {
            Calls++;
            return _inner.SendObservationAsync(node, observation, context, cancellationToken);
        }
    }

    private static Task<IGraphTopology> BuildAsync(
        IReadOnlyList<INodeComponent> starts,
        ISet<INodeComponent>? restrictTo = null,
        Func<INodeComponent, Task<object?>>? routeKeyResolver = null,
        IEngineSignalPort? signalPort = null,
        bool throwOnUnreachableStart = false)
    {
        IGraphTopologyBuilder builder = GraphTopologyBuilder.Instance;
        return builder.BuildAsync(
            new GraphTopologyRequest(
                starts,
                new GraphTopologyOptions { ThrowOnUnreachableStart = throwOnUnreachableStart },
                restrictTo,
                routeKeyResolver,
                ConfigureContext: null,
                SignalPort: signalPort,
                Services: null));
    }

    [TestMethod]
    public async Task PublicBuilder_BuildsTopologyFromATree_UsingOnlyPublicContracts()
    {
        var spec = GraphFixtures.Diamond();

        var topology = await BuildAsync(new[] { spec.Start });

        Assert.HasCount(4, topology.Nodes);
        Assert.HasCount(4, topology.Edges);
        Assert.HasCount(1, topology.Entries);
        Assert.AreSame(spec.Start, topology.Entries[0]);
        Assert.HasCount(1, topology.Sinks);
    }

    [TestMethod]
    public async Task PublicBuilder_RestrictTo_DropsOutOfConeEdges()
    {
        var spec = GraphFixtures.Diamond();
        var nodes = spec.Nodes;
        var restrictTo = new HashSet<INodeComponent>
        {
            nodes[0], nodes[1],
        };

        var topology = await BuildAsync(new[] { spec.Start }, restrictTo);

        Assert.HasCount(2, topology.Nodes);
        Assert.HasCount(1, topology.Edges);
        Assert.AreSame(nodes[0], topology.Edges[0].Sender);
        Assert.AreSame(nodes[1], topology.Edges[0].Receiver);
    }

    [TestMethod]
    public async Task PublicBuilder_RouteResolverAndSignalPort_AreUsed()
    {
        var router = new RouterNode("s") { CompileMode = RouterCompileMode.Dynamic };
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        router.RouteTable["K1"] = [a];
        router.RouteTable["K2"] = [b];
        ProbeGraph.Wire(router, a);
        ProbeGraph.Wire(router, b);

        var port = new CountingSignalPort();
        var topology = await BuildAsync(
            new[] { router },
            routeKeyResolver: _ => Task.FromResult<object?>("K1"),
            signalPort: port);

        Assert.IsTrue(port.Calls > 0, "the builder must send its compile signals through the supplied port");
        Assert.HasCount(1, topology.Edges, "the static route resolver keeps only K1");
        Assert.IsTrue(topology.Edges[0].IsConditional);
        Assert.AreEqual("K1", topology.Edges[0].RouteKey);
        Assert.AreSame(a, topology.Edges[0].Receiver);
    }

    [TestMethod]
    public async Task PublicBuilder_LoneStart_IsAOneNodeTopology()
    {
        var lone = new ProbeNode("a");

        var topology = await BuildAsync(new[] { lone });

        Assert.HasCount(1, topology.Nodes);
        Assert.IsEmpty(topology.Edges);
        Assert.HasCount(1, topology.Entries);
        Assert.HasCount(1, topology.Sinks);
    }

    [TestMethod]
    public async Task PublicBuilder_UnknownStart_ThrowsWhenConfigured()
    {
        var start = new ProbeNode("s");
        var other = new ProbeNode("other");
        var restrictTo = new HashSet<INodeComponent> { other };

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => BuildAsync(
                new[] { start },
                restrictTo,
                throwOnUnreachableStart: true));
    }

    [TestMethod]
    public async Task PublicTopology_CollectionsAreReadOnly()
    {
        var spec = GraphFixtures.Diamond();
        var topology = await BuildAsync(new[] { spec.Start });

        var nodes = (IList<INodeComponent>)topology.Nodes;
        Assert.IsTrue(nodes.IsReadOnly);
        Assert.ThrowsExactly<NotSupportedException>(() => nodes.Add(spec.Start));

        var edges = (IList<TopologyEdge>)topology.Edges;
        Assert.IsTrue(edges.IsReadOnly);
        Assert.ThrowsExactly<NotSupportedException>(() => edges.Clear());

        var predecessors = (IDictionary<INodeComponent, IReadOnlyList<INodeComponent>>)topology.Predecessors;
        Assert.IsTrue(predecessors.IsReadOnly);
        Assert.ThrowsExactly<NotSupportedException>(() => predecessors.Clear());

        var inner = (IList<INodeComponent>)topology.Predecessors[spec.Start];
        Assert.IsTrue(inner.IsReadOnly);
        Assert.ThrowsExactly<NotSupportedException>(() => inner.Add(spec.Start));
    }
}
