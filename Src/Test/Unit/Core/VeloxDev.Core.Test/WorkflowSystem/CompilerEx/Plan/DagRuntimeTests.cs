using System.Collections.Generic;
using System.Linq;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 5: the general DAG executor. Deterministic order, one drive per node, and the input invariant
/// (a single declared input → <see cref="NodeInput.Single"/>; several → the join shape).
/// </summary>
[TestClass]
public class DagRuntimeTests
{
    private static void Handle(ProbeNodeBase node, string value, List<string>? order = null)
        => node.Handler = (_, _) =>
        {
            order?.Add(node.ToString()!);
            return value;
        };

    [TestMethod]
    public async Task Diamond_DrivesEachNodeOnceInTopologicalOrder()
    {
        var spec = GraphFixtures.Diamond();
        var s = PlanRuntimeHarness.Find(spec, "s");
        var a = PlanRuntimeHarness.Find(spec, "a");
        var b = PlanRuntimeHarness.Find(spec, "b");
        var j = PlanRuntimeHarness.Find(spec, "j");

        var order = new List<string>();
        Handle(s, "S", order);
        Handle(a, "A", order);
        Handle(b, "B", order);

        object? seenByJoin = null;
        object? seenByA = null;
        object? seenByB = null;
        ((ProbeNodeBase)a).Handler = (ctx, _) => { seenByA = ctx.Input.Value; order.Add("a"); return "A"; };
        ((ProbeNodeBase)b).Handler = (ctx, _) => { seenByB = ctx.Input.Value; order.Add("b"); return "B"; };
        ((ProbeNodeBase)j).Handler = (ctx, _) => { seenByJoin = ctx.Input; order.Add("j"); return "J"; };

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = await PlanRuntimeHarness.RunAsync(graph, seed: "SEED");

        Assert.AreEqual("Completed", context.Status);
        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, ((ProbeNodeBase)s).Calls);
        Assert.HasCount(1, ((ProbeNodeBase)a).Calls);
        Assert.HasCount(1, ((ProbeNodeBase)b).Calls);
        Assert.HasCount(1, ((ProbeNodeBase)j).Calls);

        Assert.AreEqual("s", order.First());
        Assert.AreEqual("j", order.Last());
        CollectionAssert.AreEqual(new[] { "a", "b" }, order.Where(name => name is "a" or "b").ToArray(),
            "siblings launch in plan order");

        Assert.AreEqual("S", seenByA, "a branch receives the fan-out source, never a sibling");
        Assert.AreEqual("S", seenByB);
        var joinInput = Assert.IsInstanceOfType<NodeInput>(seenByJoin);
        Assert.IsTrue(joinInput.IsJoin);
        Assert.HasCount(2, joinInput.Arrivals);
        Assert.IsTrue(joinInput.TryGetNode(a, out _));
        Assert.IsTrue(joinInput.TryGetNode(b, out _));
        Assert.AreEqual("J", context.Result);
    }

    [TestMethod]
    public async Task MaxParallelBranchesOne_SerialisesInPlanOrder()
    {
        var spec = GraphFixtures.Diamond();
        var a = PlanRuntimeHarness.Find(spec, "a");
        var b = PlanRuntimeHarness.Find(spec, "b");
        var order = new List<string>();

        Handle(PlanRuntimeHarness.Find(spec, "s"), "S");
        ((ProbeNodeBase)a).Handler = (_, _) => { order.Add("a"); return "A"; };
        ((ProbeNodeBase)b).Handler = (_, _) => { order.Add("b"); return "B"; };

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = new RuntimeContext { MaxParallelBranches = 1 };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        CollectionAssert.AreEqual(new[] { "a", "b" }, order, "the plan order, one at a time");
        Assert.AreEqual("Completed", context.Status);
    }

    [TestMethod]
    public async Task CrossEdge_DReadsBothInputs()
    {
        var spec = GraphFixtures.CrossEdge();
        var a = PlanRuntimeHarness.Find(spec, "a");
        var b = PlanRuntimeHarness.Find(spec, "b");
        var d = PlanRuntimeHarness.Find(spec, "d");
        object? seenByD = null;

        Handle(PlanRuntimeHarness.Find(spec, "s"), "S");
        Handle(a, "A");
        Handle(b, "B");
        ((ProbeNodeBase)d).Handler = (ctx, _) => { seenByD = ctx.Input; return "D"; };

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        await PlanRuntimeHarness.RunAsync(graph);

        var input = Assert.IsInstanceOfType<NodeInput>(seenByD);
        Assert.HasCount(2, input.Arrivals, "the cross edge A→D must deliver");
        Assert.IsTrue(input.TryGetNode(a, out _));
        Assert.IsTrue(input.TryGetNode(b, out _));
    }

    [TestMethod]
    public async Task Wheatstone_CulturalBridgeForcesCBeforeB()
    {
        var spec = GraphFixtures.Wheatstone();
        var b = PlanRuntimeHarness.Find(spec, "b");
        var c = PlanRuntimeHarness.Find(spec, "c");
        var order = new List<string>();

        Handle(PlanRuntimeHarness.Find(spec, "s"), "S");
        Handle(PlanRuntimeHarness.Find(spec, "a"), "A");
        ((ProbeNodeBase)b).Handler = (_, _) => { order.Add("b"); return "B"; };
        ((ProbeNodeBase)c).Handler = (_, _) => { order.Add("c"); return "C"; };
        Handle(PlanRuntimeHarness.Find(spec, "t"), "T");

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        await PlanRuntimeHarness.RunAsync(graph);

        Assert.IsTrue(order.IndexOf("c") < order.IndexOf("b"), "C→B is a data dependency");
        Assert.HasCount(1, ((ProbeNodeBase)b).Calls);
        Assert.HasCount(1, ((ProbeNodeBase)c).Calls);
    }

    [TestMethod]
    public async Task NestedAfterJoin_SecondForkStartsOnlyAfterFirstJoin()
    {
        var spec = GraphFixtures.NestedAfterJoin();
        var order = new List<string>();
        foreach (var node in spec.Nodes) Handle(node, node.ToString()!, order);

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual("Completed", context.Status);
        var joinIndex = order.IndexOf("j");
        Assert.IsTrue(joinIndex > 0);
        Assert.IsTrue(order.IndexOf("c") > joinIndex && order.IndexOf("d") > joinIndex,
            "the second fork starts only after the first join");
    }

    [TestMethod]
    public async Task EveryNodeFiresOnceInOnePass()
    {
        foreach (var spec in new[]
                 {
                     GraphFixtures.Diamond(),
                     GraphFixtures.CrossEdge(),
                     GraphFixtures.Wheatstone(),
                     GraphFixtures.FanOutThree(),
                 })
        {
            var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
            var context = await PlanRuntimeHarness.RunAsync(graph);

            Assert.AreEqual("Completed", context.Status, spec.Name);
            foreach (var node in spec.Nodes)
                Assert.HasCount(1, ((ProbeNodeBase)node).Calls, spec.Name + ": " + node);
        }
    }

    [TestMethod]
    public async Task FanOutThree_JoinReceivesThreeInputs()
    {
        var spec = GraphFixtures.FanOutThree();
        var j = PlanRuntimeHarness.Find(spec, "j");
        object? seen = null;
        Handle(PlanRuntimeHarness.Find(spec, "s"), "S");
        Handle(PlanRuntimeHarness.Find(spec, "a"), "A");
        Handle(PlanRuntimeHarness.Find(spec, "b"), "B");
        Handle(PlanRuntimeHarness.Find(spec, "c"), "C");
        ((ProbeNodeBase)j).Handler = (ctx, _) => { seen = ctx.Input; return "J"; };

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        await PlanRuntimeHarness.RunAsync(graph);

        var input = Assert.IsInstanceOfType<NodeInput>(seen);
        Assert.HasCount(3, input.Arrivals);
    }
}
