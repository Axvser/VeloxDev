using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 5: activation. A router selects one branch; the unselected branch and everything only reachable through it
/// are skipped and observed, and a <see cref="JoinPolicyKind.WaitAllActive"/> join does not wait for them.
/// </summary>
[TestClass]
public class ActivationMaskTests
{
    private static (GraphSpec Spec, CompiledGraph Graph, GraphPlan Plan) CompileSelected(string selection)
    {
        var spec = GraphFixtures.ConditionalActivation();
        var router = (RouterNode)PlanRuntimeHarness.Find(spec, "s");
        router.Selection = selection;
        router.Handler = (_, _) => "R";
        foreach (var name in new[] { "a", "b", "c", "d", "e", "f" })
            PlanRuntimeHarness.Find(spec, name).Handler = (_, _) => name.ToUpperInvariant();

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        return (spec, graph, PlanRuntimeHarness.PlanOf(graph));
    }

    [TestMethod]
    public void ConditionalEdgesCarryAnActivationMask()
    {
        var (spec, graph, _) = CompileSelected("K1");
        var a = PlanRuntimeHarness.Find(spec, "a");
        var e = PlanRuntimeHarness.Find(spec, "e");

        Assert.AreEqual(1, PlanRuntimeHarness.NodePlanOf(graph, a).Activation.Count,
            "a has one conditional incoming edge");
        Assert.AreEqual(0, PlanRuntimeHarness.NodePlanOf(graph, e).Activation.Count,
            "the join's own incoming edges are unconditional; reachability is inferred separately");
    }

    [TestMethod]
    public async Task UnselectedBranchAndItsDescendants_AreSkippedAndObserved()
    {
        var (spec, graph, _) = CompileSelected("K1");
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };

        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        var d = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "d");
        Assert.HasCount(0, b.Calls);
        Assert.HasCount(0, d.Calls);

        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var c = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "c");
        var e = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "e");
        Assert.HasCount(1, a.Calls);
        Assert.HasCount(1, c.Calls);
        Assert.HasCount(1, e.Calls);

        Assert.IsTrue(sink.Has(PipelineObservationKind.DagNodeSkipped) || sink.Has(PipelineObservationKind.NodeSkipped),
            "an inactive branch must be visible to observers");
    }

    [TestMethod]
    public async Task WaitAllActive_DoesNotDeadlockOnTheInactiveInput()
    {
        var (spec, graph, _) = CompileSelected("K2");

        object? seenByE = null;
        ((ProbeNodeBase)PlanRuntimeHarness.Find(spec, "e")).Handler = (ctx, _) => { seenByE = ctx.Input; return "E"; };

        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        var input = Assert.IsInstanceOfType<NodeInput>(seenByE);
        Assert.IsTrue(input.IsJoin, "one active arrival keeps the declared join shape");
        Assert.AreEqual(1, input.Count);
        Assert.AreEqual("D", input.Value, "B is inactive; only D's line was activated");
    }

    [TestMethod]
    public async Task ActiveBranchDescendantsRunInOrder()
    {
        var (spec, graph, _) = CompileSelected("K1");
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual("Completed", context.Status);
        Assert.HasCount(1, ((ProbeNodeBase)PlanRuntimeHarness.Find(spec, "f")).Calls);
    }
}
