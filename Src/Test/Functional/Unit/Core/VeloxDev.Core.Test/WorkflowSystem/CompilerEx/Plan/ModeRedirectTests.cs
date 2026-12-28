using System.Collections.Generic;
using System.Linq;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 5/6: redirect on the general path. Acyclic plans accept only a dominator and reset the dominated suffix;
/// cyclic plans remap any target inside the failing region to that region's header and restart it; the 50-redirect
/// cap is shared with PNFJ.
/// </summary>
[TestClass]
public class ModeRedirectTests
{
    private static WorkflowCompileOptions FixedCountCyclic(int iterations = 2)
        => new()
        {
            RequestedMode = GraphMode.Cyclic,
            LoopPolicyResolver = _ => new LoopPolicyOptions(iterations, LoopPolicyKind.FixedCount),
        };

    private static (GraphSpec Spec, CompiledGraph Graph) TwoNodeLoop()
    {
        var a = new RedirectableNode("a");
        var b = new ProbeNode("b");
        ProbeGraph.Wire(a, b);
        ProbeGraph.Wire(b, a);
        var spec = new GraphSpec("CyclicRedirect", a, [a, b], [(a, b), (b, a)]);
        return (spec, PlanRuntimeHarness.Compile(spec, FixedCountCyclic()));
    }

    private static GraphSpec Chain()
    {
        var s = new ProbeNode("s");
        var a = new RedirectableNode("a");
        var b = new ProbeNode("b");
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(a, b);
        return new GraphSpec("RedirectChain", s, [s, a, b], [(s, a), (a, b)]);
    }

    [TestMethod]
    public async Task Dag_Redirect_ToDominator_ReexecutesTheSuffix()
    {
        var spec = Chain();
        var s = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "s");
        var a = (RedirectableNode)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        var calls = 0;

        s.Handler = (_, _) => "S";
        a.Handler = (ctx, _) =>
        {
            calls++;
            if (calls == 1) ((IRunLog)ctx).Error("boom");
            return "A" + calls;
        };
        a.Resolve = _ => calls == 1 ? s : null;
        b.Handler = (_, _) => "B";

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(2, s.Calls, "the dominator is re-driven");
        Assert.HasCount(2, a.Calls, "the failing node is re-driven");
        Assert.HasCount(1, b.Calls, "the sink was never reached before the redirect");
        Assert.AreEqual("B", context.Result);
        Assert.IsTrue(sink.Has(PipelineObservationKind.RedirectAccepted));
    }

    [TestMethod]
    public async Task Dag_Redirect_ToNonDominator_IsNowAccepted()
    {
        var s = new ProbeNode("s");
        var a = new RedirectableNode("a");
        var b = new ProbeNode("b");
        var j = new ProbeNode("j");
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(s, b);
        ProbeGraph.Wire(a, j);
        ProbeGraph.Wire(b, j);
        var redirectSpec = new GraphSpec("RejectNonDominator", s, [s, a, b, j], [(s, a), (s, b), (a, j), (b, j)]);

        s.Handler = (_, _) => "S";
        a.Handler = (ctx, _) => { ((IRunLog)ctx).Error("boom"); return "A"; };
        a.Resolve = _ => b;   // sibling, no longer required to be a dominator
        b.Handler = (_, _) => "B";
        j.Handler = (_, _) => "J";

        var graph = PlanRuntimeHarness.Compile(redirectSpec, GraphMode.Dag);
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(2, b.Calls, "the new target is re-driven after the reset");
        Assert.HasCount(1, j.Calls, "the join still fires once");
        Assert.IsTrue(sink.Has(PipelineObservationKind.RedirectAccepted));
        Assert.IsFalse(sink.Has(PipelineObservationKind.RedirectRejected));
    }

    [TestMethod]
    public async Task Cyclic_Redirect_InsideTheRegion_RestartsAtTheHeader()
    {
        var (spec, graph) = TwoNodeLoop();
        var a = (RedirectableNode)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        var plan = PlanRuntimeHarness.PlanOf(graph);
        Assert.AreSame(a, plan.Loops.Single().Header, "precondition: a is the loop header");

        var calls = 0;
        a.Handler = (ctx, _) =>
        {
            calls++;
            if (calls == 1) ((IRunLog)ctx).Error("boom");
            return "A" + calls;
        };
        // The target is b, not the header: the executor must remap it to the region header.
        a.Resolve = _ => calls == 1 ? b : null;
        b.Handler = (_, _) => "B";

        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(3, a.Calls, "the failed drive plus two restarted iterations from the header");
        Assert.HasCount(2, b.Calls, "the failed iteration never reached b; the two restarted ones did");
        Assert.IsTrue(sink.Has(PipelineObservationKind.RedirectAccepted));
        var accepted = sink.Observations.First(observation =>
            observation.Kind == PipelineObservationKind.RedirectAccepted);
        Assert.AreSame(a, accepted.Value, "the accepted target is the region header, not the requested node");
    }

    [TestMethod]
    public async Task Cyclic_Redirect_ToATargetOutsideTheLoop_IsNowAccepted()
    {
        var a = new RedirectableNode("a");
        var b = new ProbeNode("b");
        var c = new ProbeNode("c");
        ProbeGraph.Wire(a, b);
        ProbeGraph.Wire(b, a);
        ProbeGraph.Wire(a, c);
        var spec = new GraphSpec("CyclicRedirectOutside", a, [a, b, c], [(a, b), (b, a), (a, c)]);

        var drives = 0;
        a.Handler = (ctx, _) =>
        {
            drives++;
            if (drives == 1) ((IRunLog)ctx).Error("boom");
            return "A";
        };
        a.Resolve = _ => drives == 1 ? c : null;   // outside the loop: unwind, then drive c
        b.Handler = (_, _) => "B";
        c.Handler = (_, _) => "C";

        var graph = PlanRuntimeHarness.Compile(spec, FixedCountCyclic());
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, c.Calls, "the out-of-loop target is driven after the unwind");
        var accepted = sink.Observations.First(observation =>
            observation.Kind == PipelineObservationKind.RedirectAccepted);
        Assert.AreSame(c, accepted.Value);
        Assert.IsFalse(sink.Has(PipelineObservationKind.RedirectRejected));
    }

    [TestMethod]
    public async Task RedirectLimit_AppliesToTheGeneralPath()
    {
        var spec = Chain();
        var s = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "s");
        var a = (RedirectableNode)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");

        s.Handler = (_, _) => "S";
        a.Handler = (ctx, _) => { ((IRunLog)ctx).Error("boom"); return "A"; };
        a.Resolve = _ => s;
        b.Handler = (_, _) => "B";

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.IsTrue(a.Calls.Count <= 52, "the 50-redirect cap bounds the re-drives");
    }

    [TestMethod]
    public async Task HostRedirect_PlacesTheRunWhenTheNodeCannotAnswer()
    {
        var s = new ProbeNode("s");
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(a, b);
        var spec = new GraphSpec("HostRedirect", s, [s, a, b], [(s, a), (a, b)]);
        var calls = 0;

        s.Handler = (_, _) => "S";
        a.Handler = (ctx, _) => { calls++; if (calls == 1) ((IRunLog)ctx).Error("boom"); return "A" + calls; };
        b.Handler = (_, _) => "B";

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = new RuntimeContext
        {
            HostRedirect = (_, node) => calls == 1 && ReferenceEquals(node, a) ? s : null,
        };

        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(2, s.Calls);
        Assert.HasCount(2, a.Calls);
    }
}
