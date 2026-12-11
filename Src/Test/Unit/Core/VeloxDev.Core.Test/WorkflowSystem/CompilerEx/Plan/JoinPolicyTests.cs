using System.Collections.Generic;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 5: join evaluation. A dead input is a deadlock for <see cref="JoinPolicyKind.WaitAll"/> and is ignored by
/// <see cref="JoinPolicyKind.WaitAllActive"/>; <see cref="JoinPolicyKind.WaitAny"/> fires once and takes the first
/// edge in plan order when several arrivals are observed in the same scheduling round.
/// </summary>
[TestClass]
public class JoinPolicyTests
{
    private static WorkflowCompileOptions DagWithJoin(INodeComponent join, JoinPolicyKind kind)
        => new()
        {
            RequestedMode = GraphMode.Dag,
            JoinPolicyResolver = (node, _) => ReferenceEquals(node, join) ? kind : JoinPolicyKind.WaitAll,
        };

    [TestMethod]
    public async Task WaitAll_FiresOnlyWhenAllInputsProduced()
    {
        var spec = GraphFixtures.Diamond();
        var j = PlanRuntimeHarness.Find(spec, "j");
        object? seen = null;

        PlanRuntimeHarness.Find(spec, "s").Handler = (_, _) => "S";
        PlanRuntimeHarness.Find(spec, "a").Handler = (_, _) => "A";
        PlanRuntimeHarness.Find(spec, "b").Handler = (_, _) => "B";
        ((ProbeNodeBase)j).Handler = (ctx, _) => { seen = ctx.Input; return "J"; };

        var graph = PlanRuntimeHarness.Compile(spec, DagWithJoin(j, JoinPolicyKind.WaitAll));
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual("Completed", context.Status);
        Assert.HasCount(1, ((ProbeNodeBase)j).Calls);
        var input = Assert.IsInstanceOfType<NodeInput>(seen);
        Assert.IsTrue(input.IsJoin);
        Assert.HasCount(2, input.Arrivals);
    }

    [TestMethod]
    public async Task WaitAll_WithAnInactiveInput_ReportsDagDeadlock()
    {
        var spec = GraphFixtures.BranchReconvergence();
        var router = (RouterNode)PlanRuntimeHarness.Find(spec, "s");
        var j = PlanRuntimeHarness.Find(spec, "j");
        router.Selection = "K1";
        router.Handler = (_, _) => "R";
        PlanRuntimeHarness.Find(spec, "a").Handler = (_, _) => "A";

        var context = new RuntimeContext();
        var sink = new RecordingObservationSink();
        context.ObservationSinks = [sink];

        var graph = PlanRuntimeHarness.Compile(spec, DagWithJoin(j, JoinPolicyKind.WaitAll));
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.AreEqual("Stopped", context.Status);
        Assert.AreEqual(-1, context.CurrentOrder);
        Assert.HasCount(0, ((ProbeNodeBase)j).Calls, "a deadlocked join is never driven");
    }

    [TestMethod]
    public async Task WaitAllActive_IgnoresInactiveDeclaredInput()
    {
        var spec = GraphFixtures.BranchReconvergence();
        var router = (RouterNode)PlanRuntimeHarness.Find(spec, "s");
        var j = PlanRuntimeHarness.Find(spec, "j");
        router.Selection = "K2";
        router.Handler = (_, _) => "R";
        PlanRuntimeHarness.Find(spec, "b").Handler = (_, _) => "B";

        object? seen = null;
        ((ProbeNodeBase)j).Handler = (ctx, _) => { seen = ctx.Input; return "J"; };

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(0, ((ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a")).Calls,
            "the unselected router branch is never driven");
        Assert.HasCount(1, ((ProbeNodeBase)j).Calls);
        var input = Assert.IsInstanceOfType<NodeInput>(seen);
        Assert.IsTrue(input.IsJoin, "one active arrival does not collapse the declared join shape");
        Assert.AreEqual(1, input.Count);
        Assert.AreEqual("B", input.Value, "one active input keeps the raw value");
    }

    [TestMethod]
    public async Task WaitAny_FiresOnFirstArrival_OnceOnly()
    {
        var spec = GraphFixtures.Diamond();
        var j = PlanRuntimeHarness.Find(spec, "j");
        object? seen = null;

        PlanRuntimeHarness.Find(spec, "s").Handler = (_, _) => "S";
        PlanRuntimeHarness.Find(spec, "a").Handler = (_, _) => "A";
        PlanRuntimeHarness.Find(spec, "b").Handler = (_, _) => "B";
        ((ProbeNodeBase)j).Handler = (ctx, _) => { seen = ctx.Input; return "J"; };

        var graph = PlanRuntimeHarness.Compile(spec, DagWithJoin(j, JoinPolicyKind.WaitAny));
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual("Completed", context.Status);
        Assert.HasCount(1, ((ProbeNodeBase)j).Calls, "WaitAny never re-fires");
        var input = Assert.IsInstanceOfType<NodeInput>(seen);
        Assert.AreEqual(1, input.Count);
        Assert.AreEqual("A", input.Value, "both arrivals are observed in one round; the plan order decides");
    }

    [TestMethod]
    public async Task WaitAny_LateArrivals_AreIgnored()
    {
        var spec = GraphFixtures.Diamond();
        var j = PlanRuntimeHarness.Find(spec, "j");

        PlanRuntimeHarness.Find(spec, "s").Handler = (_, _) => "S";
        PlanRuntimeHarness.Find(spec, "a").Handler = (_, _) => "A";
        PlanRuntimeHarness.Find(spec, "b").Handler = (_, _) => "B";
        ((ProbeNodeBase)j).Handler = (_, _) => "J";

        var graph = PlanRuntimeHarness.Compile(spec, DagWithJoin(j, JoinPolicyKind.WaitAny));
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual("Completed", context.Status);
        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, ((ProbeNodeBase)j).Calls);
    }

    [TestMethod]
    public async Task ConditionalJoin_ActiveInputsExcludeTheInactiveProducer()
    {
        var spec = GraphFixtures.ConditionalActivation();
        var router = (RouterNode)PlanRuntimeHarness.Find(spec, "s");
        router.Selection = "K1";
        router.Handler = (_, _) => "R";

        var a = PlanRuntimeHarness.Find(spec, "a");
        var b = PlanRuntimeHarness.Find(spec, "b");
        var c = PlanRuntimeHarness.Find(spec, "c");
        var d = PlanRuntimeHarness.Find(spec, "d");
        var e = PlanRuntimeHarness.Find(spec, "e");
        a.Handler = (_, _) => "A";
        b.Handler = (_, _) => "B";
        c.Handler = (_, _) => "C";
        d.Handler = (_, _) => "D";

        object? seenByE = null;
        ((ProbeNodeBase)e).Handler = (ctx, _) => { seenByE = ctx.Input; return "E"; };

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, ((ProbeNodeBase)a).Calls);
        Assert.HasCount(0, ((ProbeNodeBase)b).Calls);
        Assert.HasCount(0, ((ProbeNodeBase)d).Calls);
        var input = Assert.IsInstanceOfType<NodeInput>(seenByE);
        Assert.IsTrue(input.IsJoin);
        Assert.AreEqual(1, input.Count, "only the active producer feeds the join");
        Assert.AreEqual("C", input.Value);
        Assert.HasCount(1, ((ProbeNodeBase)PlanRuntimeHarness.Find(spec, "f")).Calls);
        _ = e;
    }
}
