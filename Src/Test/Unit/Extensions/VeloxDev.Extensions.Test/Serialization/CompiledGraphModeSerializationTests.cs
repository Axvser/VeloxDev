using System;
using System.Linq;
using System.Text.RegularExpressions;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Serialization;

/// <summary>
/// The general plan as a document. The segments carry a <see cref="PlanSegment"/> whose <see cref="GraphPlan"/>
/// must survive with its mode, node/edge topology, join policies, activation masks and loop regions.
/// </summary>
[TestClass]
public class CompiledGraphModeSerializationTests
{
    private static SlotDefaultViewModel AddNode(out NodeDefaultViewModel node)
    {
        node = new NodeDefaultViewModel();
        var slot = new SlotDefaultViewModel { Channel = SlotChannel.OneBoth };
        node.CreateSlotCommand.Execute(slot);
        return slot;
    }

    private static void Wire(ISlotComponent from, ISlotComponent to)
    {
        from.Targets.Add(to);
        to.Sources.Add(from);
    }

    private static CompiledGraph Compile(INodeComponent start, CompilePlanOptions options)
        => ((IPlanCompiler)new CompilerViewModel()).CompileAsync(
            new CompilePlanRequest(start, CompileRole.Root, options)).GetAwaiter().GetResult();

    private static GraphPlan PlanOf(CompiledGraph graph)
    {
        var segment = graph.Entries.OfType<PlanSegment>().FirstOrDefault();
        Assert.IsNotNull(segment, "a general graph carries a PlanSegment");
        Assert.IsNotNull(segment!.Plan, "the PlanSegment carries a plan");
        return segment.Plan!;
    }

    private static NodePlan NodePlanOf(CompiledGraph graph, INodeComponent node)
    {
        Assert.IsTrue(graph.TryGetNodePlan(node, out var plan), "missing node plan for " + node);
        Assert.IsNotNull(plan);
        return plan!;
    }

    private static (CompiledGraph Graph, GraphPlan Plan, NodeDefaultViewModel S, NodeDefaultViewModel A,
        NodeDefaultViewModel B, NodeDefaultViewModel J) Diamond()
    {
        var sSlot = AddNode(out var s);
        var aSlot = AddNode(out var a);
        var bSlot = AddNode(out var b);
        var jSlot = AddNode(out var j);
        Wire(sSlot, aSlot);
        Wire(sSlot, bSlot);
        Wire(aSlot, jSlot);
        Wire(bSlot, jSlot);

        var graph = Compile(s, new CompilePlanOptions { RequestedMode = GraphMode.Dag });
        return (graph, PlanOf(graph), s, a, b, j);
    }

    [TestMethod]
    public void DagPlan_RoundTripsModeCapabilitiesNodesEdgesAndJoins()
    {
        var (graph, plan, _, _, _, j) = Diamond();
        Assert.AreEqual(GraphMode.Dag, graph.Mode);
        Assert.IsTrue(plan.Capabilities.HasFlag(GraphCapabilities.ForkJoin));
        Assert.HasCount(4, plan.Nodes);
        Assert.HasCount(4, plan.Edges);

        var join = plan.Nodes
            .Select(node => NodePlanOf(graph, node))
            .Single(nodePlan => ReferenceEquals(nodePlan.Node, j));
        Assert.AreEqual(JoinPolicyKind.WaitAll, join.JoinPolicy);
        Assert.HasCount(2, join.InputNodes);

        var restored = graph.SerializeCompiledGraph().DeserializeCompiledGraph();
        Assert.IsNotNull(restored);
        Assert.AreEqual(GraphMode.Dag, restored!.Mode);
        Assert.AreEqual(plan.Capabilities, restored.Capabilities);

        var restoredPlan = PlanOf(restored);
        Assert.AreEqual(plan.Mode, restoredPlan.Mode);
        Assert.HasCount(plan.Nodes.Count, restoredPlan.Nodes);
        Assert.HasCount(plan.Edges.Count, restoredPlan.Edges);
        CollectionAssert.AreEqual(
            plan.Edges.Select(edge => edge.Key).ToArray(),
            restoredPlan.Edges.Select(edge => edge.Key).ToArray());

        // 节点引用必须重新指回同一批还原节点，而不是各自散落的副本。
        foreach (var edge in restoredPlan.Edges)
        {
            Assert.IsTrue(restoredPlan.Nodes.Contains(edge.Sender), "edge sender must be a plan node");
            Assert.IsTrue(restoredPlan.Nodes.Contains(edge.Receiver), "edge receiver must be a plan node");
        }

        var restoredJoin = restoredPlan.Nodes
            .Select(node => NodePlanOf(restored, node))
            .Single(nodePlan => nodePlan.JoinPolicy == JoinPolicyKind.WaitAll);
        Assert.HasCount(2, restoredJoin.InputNodes);
        Assert.IsTrue(restored.TryGetNodePlan(restoredJoin.Node, out _),
            "the restored graph exposes the node plan through its public reader");
    }

    [TestMethod]
    public void ConditionalEdge_RoundTripsRouteKeyAndActivation()
    {
        var a = new NodeDefaultViewModel();
        var b = new NodeDefaultViewModel();
        var edge = new PlanEdge(0, "a->b#0", a, b, routeKey: "K1", isConditional: true);

        var activation = new ActivationMask(1);
        activation.Set(0);

        var aPlan = new NodePlan(a, 0, outgoing: new[] { edge });
        var bPlan = new NodePlan(
            b, 1,
            inputNodes: new INodeComponent[] { a },
            incoming: new[] { edge },
            joinPolicy: JoinPolicyKind.WaitAllActive,
            activation: activation,
            isSink: true);

        var plan = new GraphPlan(
            GraphMode.Dag,
            GraphCapabilities.ForkJoin | GraphCapabilities.ConditionalEdges,
            new[] { aPlan, bPlan },
            new[] { edge },
            Array.Empty<LoopRegion>());
        var graph = CompiledGraph.Create(
            entries: new CompileSegment[] { new PlanSegment { Plan = plan } }, plan: plan);

        var restored = graph.SerializeCompiledGraph().DeserializeCompiledGraph();
        Assert.IsNotNull(restored);
        var restoredPlan = PlanOf(restored!);
        Assert.AreEqual(GraphMode.Dag, restoredPlan.Mode);

        var restoredEdge = restoredPlan.Edges.Single();
        Assert.AreEqual("K1", restoredEdge.RouteKey, "the route key stays a string");
        Assert.IsTrue(restoredEdge.IsConditional);

        var restoredB = restoredPlan.Nodes
            .Select(node => NodePlanOf(restored, node))
            .Single(nodePlan => nodePlan.IsSink);
        Assert.AreEqual(JoinPolicyKind.WaitAllActive, restoredB.JoinPolicy);
        Assert.AreEqual(1, restoredB.Activation.Capacity);
        Assert.IsTrue(restoredB.Activation.IsSet(0), "the activation mask survives the round trip");
    }

    [TestMethod]
    public void CyclicPlan_RoundTripsLoopRegions()
    {
        var a = new NodeDefaultViewModel();
        var b = new NodeDefaultViewModel();
        var forward = new PlanEdge(0, "a->b#0", a, b);
        var back = new PlanEdge(1, "b->a#0", b, a, isBackEdge: true, loopRegionId: 0);

        var aPlan = new NodePlan(
            a, 0,
            incoming: new[] { back },
            outgoing: new[] { forward },
            joinPolicy: JoinPolicyKind.WaitAllActive,
            sccId: 0, isLoopHeader: true, loopDepth: 1);
        var bPlan = new NodePlan(
            b, 1,
            inputNodes: new INodeComponent[] { a },
            incoming: new[] { forward },
            outgoing: new[] { back },
            joinPolicy: JoinPolicyKind.Single,
            sccId: 0, loopDepth: 1, isSink: true);

        var loop = new LoopRegion(
            0, a, new INodeComponent[] { a, b }, new[] { back },
            maxIterations: 3, policy: LoopPolicyKind.FixedCount);

        var plan = new GraphPlan(
            GraphMode.Cyclic,
            GraphCapabilities.LoopRegions | GraphCapabilities.Tokens,
            new[] { aPlan, bPlan },
            new[] { forward, back },
            new[] { loop });

        var graph = CompiledGraph.Create(
            entries: new CompileSegment[] { new PlanSegment { Plan = plan } }, plan: plan);

        var restored = graph.SerializeCompiledGraph().DeserializeCompiledGraph();
        Assert.IsNotNull(restored);
        Assert.AreEqual(GraphMode.Cyclic, restored!.Mode);
        var restoredPlan = PlanOf(restored);

        Assert.HasCount(1, restoredPlan.Loops);
        var restoredLoop = restoredPlan.Loops[0];
        Assert.AreEqual(0, restoredLoop.Id);
        Assert.AreEqual(3, restoredLoop.MaxIterations);
        Assert.AreEqual(LoopPolicyKind.FixedCount, restoredLoop.Policy);
        Assert.HasCount(1, restoredLoop.BackEdges);
        Assert.HasCount(2, restoredLoop.Body);
        Assert.IsTrue(restoredLoop.BackEdges[0].IsBackEdge);
        Assert.AreEqual("b->a#0", restoredLoop.BackEdges[0].Key);

        var headerPlan = NodePlanOf(restored, restoredLoop.Header);
        Assert.IsTrue(headerPlan.IsLoopHeader, "the header flag survives the round trip");
        Assert.AreEqual(0, headerPlan.SccId);
    }

    [TestMethod]
    public void ADocumentWithoutMode_LoadsAsPnfj()
    {
        var aSlot = AddNode(out var a);
        var bSlot = AddNode(out var b);
        Wire(aSlot, bSlot);

        var graph = Compile(a, new CompilePlanOptions());
        Assert.AreEqual(GraphMode.Pnfj, graph.Mode);
        Assert.IsNull(graph.Entries.OfType<PlanSegment>().FirstOrDefault(), "the fast path carries no plan");

        var json = graph.SerializeCompiledGraph();
        json = Regex.Replace(json, "\\s*\"Mode\"\\s*:\\s*-?\\d+\\s*,?", "");
        var restored = json.DeserializeCompiledGraph();

        Assert.IsNotNull(restored);
        Assert.AreEqual(GraphMode.Pnfj, restored!.Mode, "a document written before Mode existed is the PNFJ path");
    }
}
