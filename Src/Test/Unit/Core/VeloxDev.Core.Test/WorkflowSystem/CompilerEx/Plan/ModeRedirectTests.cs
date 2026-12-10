using System.Collections.Generic;
using System.Linq;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 5: redirect on the general path. Acyclic plans accept only a dominator and reset the dominated suffix;
/// cyclic plans reject with <c>RedirectUnsupported</c>; the 50-redirect cap is shared with PNFJ.
/// </summary>
[TestClass]
public class ModeRedirectTests
{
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
        Assert.AreEqual("B", context.Data);
        Assert.IsTrue(sink.Has(PipelineObservationKind.RedirectAccepted));
    }

    [TestMethod]
    public async Task Dag_Redirect_ToNonDominator_IsRejected()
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
        a.Resolve = _ => b;   // sibling, not a dominator
        b.Handler = (_, _) => "B";
        j.Handler = (_, _) => "J";

        var graph = PlanRuntimeHarness.Compile(redirectSpec, GraphMode.Dag);
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome, "a rejected target continues the run");
        Assert.HasCount(1, b.Calls);
        Assert.HasCount(1, j.Calls);
        Assert.IsTrue(sink.Has(PipelineObservationKind.RedirectRejected));
    }

    [TestMethod]
    public async Task Cyclic_Redirect_IsRejected_ByDefault()
    {
        var a = new RedirectableNode("a");
        var b = new ProbeNode("b");
        ProbeGraph.Wire(a, b);
        ProbeGraph.Wire(b, a);
        var spec = new GraphSpec("CyclicRedirect", a, [a, b], [(a, b), (b, a)]);

        a.Handler = (ctx, _) => { ((IRunLog)ctx).Error("boom"); return "A"; };
        a.Resolve = _ => a;
        b.Handler = (_, _) => "B";

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Cyclic);
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.IsTrue(sink.Has(PipelineObservationKind.RedirectRejected));
        var rejection = sink.Observations.FirstOrDefault(observation =>
            observation.Kind == PipelineObservationKind.RedirectRejected);
        Assert.IsNotNull(rejection);
        StringAssert.Contains(rejection!.Message ?? "", PlanDiagnosticCodes.RedirectUnsupported);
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
