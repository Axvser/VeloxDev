using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 2: cross-region redirect. A cyclic target is accepted only when its region is the failing node's innermost
/// region or one of its ancestors; siblings, descendants and jumps out of an active region are rejected with a path
/// diagnostic. A target and failing node both outside every loop keep the acyclic dominator rule. An accepted
/// redirect resets the target subtree, increments the epoch, and is check-pointed by region path.
/// </summary>
[TestClass]
public class CrossRegionRedirectTests
{
    private static CompilePlanOptions Cyclic()
        => new() { RequestedMode = GraphMode.Cyclic, DefaultMaxLoopIterations = 1000 };

    private static CompilePlanOptions FixedCount(int iterations)
        => new()
        {
            RequestedMode = GraphMode.Cyclic,
            LoopPolicyResolver = _ => new LoopPolicyOptions(iterations, LoopPolicyKind.FixedCount),
        };

    private static int IterationOf(ITaskContext ctx)
        => ctx.Input.Count > 0 ? ctx.Input.Arrivals[0].Iteration : -1;

    private sealed record NestedFixture(
        GraphSpec Spec,
        ProbeNode Start,
        ProbeNode OuterHead,
        RedirectableNode Mid,
        ProbeNode InnerHead,
        RedirectableNode InnerBody,
        ProbeNode AfterInner,
        ProbeNode Out);

    // 外层循环 header 在外、内层循环在它体内；mid 只属于外层，innerBody 只属于内层。
    private static NestedFixture NestedRedirect()
    {
        var s = new ProbeNode("s");
        var outerHead = new ProbeNode("outerHead");
        var mid = new RedirectableNode("mid");
        var innerHead = new ProbeNode("innerHead");
        var innerBody = new RedirectableNode("innerBody");
        var afterInner = new ProbeNode("afterInner");
        var outNode = new ProbeNode("out");

        ProbeGraph.Wire(s, outerHead);
        ProbeGraph.Wire(outerHead, mid);
        ProbeGraph.Wire(mid, innerHead);
        ProbeGraph.Wire(innerHead, innerBody);
        ProbeGraph.Wire(innerBody, innerHead);
        ProbeGraph.Wire(innerBody, afterInner);
        ProbeGraph.Wire(afterInner, outerHead);
        ProbeGraph.Wire(afterInner, outNode);

        var spec = new GraphSpec(
            "NestedRedirect",
            s,
            [s, outerHead, mid, innerHead, innerBody, afterInner, outNode],
            [
                (s, outerHead), (outerHead, mid), (mid, innerHead), (innerHead, innerBody),
                (innerBody, innerHead), (innerBody, afterInner), (afterInner, outerHead), (afterInner, outNode),
            ]);

        return new NestedFixture(spec, s, outerHead, mid, innerHead, innerBody, afterInner, outNode);
    }

    // 外层两轮、内层两轮：innerBody 的回边守门读它自己收到的内层迭代号，afterInner 读跨外层累计次数。
    private static void GateNestedLoops(NestedFixture f, int outer, int inner, out Func<int> afterCalls)
    {
        var calls = 0;
        afterCalls = () => calls;

        f.Start.Handler = (_, _) => "S";
        f.OuterHead.Handler = (_, _) => "OH";
        f.Mid.Handler = (_, _) => "M";
        f.InnerHead.Handler = (_, _) => "IH";
        f.InnerBody.Handler = (ctx, _) => IterationOf(ctx);
        f.InnerBody.AccessGate = access => Convert.ToInt32(access.Value ?? 0) < inner - 1;
        f.AfterInner.Handler = (_, _) => ++calls;
        f.AfterInner.AccessGate = access => Convert.ToInt32(access.Value ?? 0) < outer;
        f.Out.Handler = (_, _) => "OUT";
    }

    private static string PathKeyOf(GraphPlan plan, INodeComponent header)
    {
        var nodes = ExecutionCheckpoint.NodesOf(plan);
        foreach (var (node, key) in nodes)
            if (ReferenceEquals(node, header)) return key;
        throw new InvalidOperationException("the header is not part of the plan");
    }

    [TestMethod]
    public async Task CyclicRedirect_InnerToOuterHeader_RestartsAncestorRegion()
    {
        var f = NestedRedirect();
        GateNestedLoops(f, outer: 2, inner: 2, out _);

        var drives = 0;
        f.InnerBody.Handler = (ctx, _) =>
        {
            drives++;
            if (drives == 1) ((IRunLog)ctx).Error("boom");
            return IterationOf(ctx);
        };
        f.InnerBody.Resolve = _ => drives == 1 ? f.OuterHead : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, Cyclic());
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, f.Start.Calls, "upstream is not re-driven by a region restart");
        Assert.HasCount(3, f.OuterHead.Calls, "the failed outer iteration plus two restarted outer iterations");
        Assert.HasCount(5, f.InnerBody.Calls, "the failed drive plus two restarted passes of two inner iterations");
        Assert.HasCount(2, f.AfterInner.Calls);
        Assert.IsTrue(sink.Has(PipelineObservationKind.RedirectAccepted));
        var accepted = sink.Observations.First(observation =>
            observation.Kind == PipelineObservationKind.RedirectAccepted);
        Assert.AreSame(f.OuterHead, accepted.Value, "the accepted target is the ancestor region header");
    }

    [TestMethod]
    public async Task CyclicRedirect_ToOwnRegionHeader_RestartsThatRegion()
    {
        var f = NestedRedirect();
        GateNestedLoops(f, outer: 2, inner: 2, out _);

        var drives = 0;
        f.InnerBody.Handler = (ctx, _) =>
        {
            drives++;
            if (drives == 1) ((IRunLog)ctx).Error("boom");
            return IterationOf(ctx);
        };
        f.InnerBody.Resolve = _ => drives == 1 ? f.InnerHead : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, Cyclic());
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(2, f.OuterHead.Calls, "the outer region is not restarted");
        Assert.HasCount(5, f.InnerHead.Calls, "the failed inner pass plus two complete inner passes");
        Assert.HasCount(5, f.InnerBody.Calls);
        Assert.HasCount(2, f.AfterInner.Calls);
        var accepted = sink.Observations.First(observation =>
            observation.Kind == PipelineObservationKind.RedirectAccepted);
        Assert.AreSame(f.InnerHead, accepted.Value);
    }

    [TestMethod]
    public async Task CyclicRedirect_ToSiblingRegion_IsRejected_WithPathDiagnostic()
    {
        var s = new ProbeNode("s");
        var a = new RedirectableNode("a");
        var b = new ProbeNode("b");
        var c = new ProbeNode("c");
        var d = new ProbeNode("d");
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(a, b);
        ProbeGraph.Wire(b, a);
        ProbeGraph.Wire(s, c);
        ProbeGraph.Wire(c, d);
        ProbeGraph.Wire(d, c);
        var spec = new GraphSpec(
            "SiblingRegions", s, [s, a, b, c, d],
            [(s, a), (a, b), (b, a), (s, c), (c, d), (d, c)]);

        s.Handler = (_, _) => "S";
        a.Handler = (ctx, _) => { ((IRunLog)ctx).Error("boom"); return "A"; };
        a.Resolve = _ => d;
        b.Handler = (_, _) => "B";
        c.Handler = (_, _) => "C";
        d.Handler = (_, _) => "D";

        var graph = PlanRuntimeHarness.Compile(spec, FixedCount(1));
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome,
            "a rejected target inside a region ends the flow, as before this change");
        var rejection = sink.Observations.First(observation =>
            observation.Kind == PipelineObservationKind.RedirectRejected);
        var targetRegion = plan.Loops.Single(region => region.Body.Contains(d));
        var failingRegion = plan.Loops.Single(region => region.Body.Contains(a));
        var message = rejection.Message ?? "";
        StringAssert.Contains(message, PlanDiagnosticCodes.RedirectUnsupported);
        StringAssert.Contains(message, "target-region=" + PathKeyOf(plan, targetRegion.Header));
        StringAssert.Contains(message, "failing-region=" + PathKeyOf(plan, failingRegion.Header));
        StringAssert.Contains(message, "not the failing node's region or an ancestor");
        Assert.IsFalse(sink.Has(PipelineObservationKind.RedirectAccepted));
    }

    [TestMethod]
    public async Task CyclicRedirect_ToDescendantRegion_IsRejected_WithPathDiagnostic()
    {
        var f = NestedRedirect();
        GateNestedLoops(f, outer: 2, inner: 2, out _);

        var drives = 0;
        f.Mid.Handler = (ctx, _) =>
        {
            drives++;
            if (drives == 1) ((IRunLog)ctx).Error("boom");
            return "M";
        };
        f.Mid.Resolve = _ => drives == 1 ? f.InnerHead : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, Cyclic());
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome,
            "a rejected target inside a region ends the flow, as before this change");
        var rejection = sink.Observations.First(observation =>
            observation.Kind == PipelineObservationKind.RedirectRejected);
        var outerRegion = plan.Loops.Single(region => region.ParentId < 0);
        var innerRegion = plan.Loops.Single(region => region.ParentId == outerRegion.Id);
        var outerPath = PathKeyOf(plan, outerRegion.Header);
        var innerPath = outerPath + "/" + PathKeyOf(plan, innerRegion.Header);
        var message = rejection.Message ?? "";
        StringAssert.Contains(message, "target-region=" + innerPath);
        StringAssert.Contains(message, "failing-region=" + outerPath);
        StringAssert.Contains(message, "not the failing node's region or an ancestor");
        Assert.IsFalse(sink.Has(PipelineObservationKind.RedirectAccepted));
    }

    [TestMethod]
    public async Task CyclicRedirect_OutOfActiveRegion_IsRejected()
    {
        var f = NestedRedirect();
        GateNestedLoops(f, outer: 2, inner: 2, out _);

        var drives = 0;
        f.InnerBody.Handler = (ctx, _) =>
        {
            drives++;
            if (drives == 1) ((IRunLog)ctx).Error("boom");
            return IterationOf(ctx);
        };
        f.InnerBody.Resolve = _ => drives == 1 ? f.Start : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, Cyclic());
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome,
            "a rejected target inside a region ends the flow, as before this change");
        var rejection = sink.Observations.First(observation =>
            observation.Kind == PipelineObservationKind.RedirectRejected);
        var outerRegion = plan.Loops.Single(region => region.ParentId < 0);
        var innerRegion = plan.Loops.Single(region => region.ParentId == outerRegion.Id);
        var failingPath = PathKeyOf(plan, outerRegion.Header) + "/" + PathKeyOf(plan, innerRegion.Header);
        var message = rejection.Message ?? "";
        StringAssert.Contains(message, "failing-region=" + failingPath);
        StringAssert.Contains(message, "cannot jump out of an active region");
        StringAssert.Contains(message, "not inside a loop region");
        Assert.IsFalse(sink.Has(PipelineObservationKind.RedirectAccepted));
    }

    [TestMethod]
    public async Task CyclicRedirect_ResetsTargetSubtreeIterationsAndBuffers()
    {
        var f = NestedRedirect();
        GateNestedLoops(f, outer: 2, inner: 2, out _);

        var drives = 0;
        f.InnerBody.Handler = (ctx, _) =>
        {
            drives++;
            if (drives == 1) ((IRunLog)ctx).Error("boom");
            return IterationOf(ctx);
        };
        f.InnerBody.Resolve = _ => drives == 1 ? f.OuterHead : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, Cyclic());
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);

        var outerStarted = sink.Observations
            .Where(observation => observation.Kind == PipelineObservationKind.DagLoopIterationStarted &&
                                  ReferenceEquals(observation.Node, f.OuterHead))
            .Select(observation => Convert.ToInt32(observation.Value))
            .ToArray();
        var innerStarted = sink.Observations
            .Where(observation => observation.Kind == PipelineObservationKind.DagLoopIterationStarted &&
                                  ReferenceEquals(observation.Node, f.InnerHead))
            .Select(observation => Convert.ToInt32(observation.Value))
            .ToArray();

        CollectionAssert.AreEqual(new[] { 0, 0, 1 }, outerStarted,
            "the ancestor region restarts at iteration zero after the redirect");
        CollectionAssert.AreEqual(new[] { 0, 0, 1, 0, 1 }, innerStarted,
            "the descendant region is reset with its ancestor and restarts at zero");
    }

    [TestMethod]
    public async Task CyclicRedirect_PreservesUpstreamOutputs()
    {
        var f = NestedRedirect();
        GateNestedLoops(f, outer: 2, inner: 2, out _);

        var received = new List<object?[]>();
        f.OuterHead.Handler = (ctx, _) =>
        {
            received.Add(ctx.Input.Arrivals.Select(arrival => arrival.Value).ToArray());
            return "OH";
        };

        var drives = 0;
        f.InnerBody.Handler = (ctx, _) =>
        {
            drives++;
            if (drives == 1) ((IRunLog)ctx).Error("boom");
            return IterationOf(ctx);
        };
        f.InnerBody.Resolve = _ => drives == 1 ? f.OuterHead : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, Cyclic());
        await PlanRuntimeHarness.RunAsync(graph);

        Assert.HasCount(1, f.Start.Calls, "the preserved upstream node is not driven again");
        Assert.HasCount(3, received);
        Assert.IsTrue(received[0].Any(value => Equals(value, "S")),
            "the first entry delivers the upstream output");
        Assert.IsTrue(received[1].Any(value => Equals(value, "S")),
            "the restarted iteration zero re-delivers the preserved upstream output");
    }

    [TestMethod]
    public async Task CyclicRedirect_IncrementsTheEpochOnEveryDrive()
    {
        var f = NestedRedirect();
        GateNestedLoops(f, outer: 2, inner: 2, out _);

        var drives = 0;
        f.InnerBody.Handler = (ctx, _) =>
        {
            drives++;
            if (drives == 1) ((IRunLog)ctx).Error("boom");
            return IterationOf(ctx);
        };
        f.InnerBody.Resolve = _ => drives == 1 ? f.OuterHead : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, Cyclic());
        await PlanRuntimeHarness.RunAsync(graph);

        Assert.IsTrue(f.InnerBody.Calls.Count >= 2);
        Assert.AreEqual(1, f.InnerBody.Calls[0].Attempt, "the failing drive runs in the first pass");
        Assert.AreEqual(2, f.InnerBody.Calls[1].Attempt, "the restarted drive runs in the incremented epoch");
        Assert.IsTrue(f.InnerBody.Calls.Skip(1).All(call => call.Attempt == 2));
    }

    [TestMethod]
    public async Task CyclicRedirect_ThenResume_StartsTargetRegionAtZero()
    {
        var f = NestedRedirect();
        GateNestedLoops(f, outer: 2, inner: 2, out _);

        var resumedEntry = new List<object?>();
        f.OuterHead.Handler = (ctx, _) =>
        {
            if (ctx.Input.Count > 0) resumedEntry.Add(ctx.Input.Arrivals[0].Value);
            return "OH";
        };

        // 这份检查点就是「已经重定向、目标子树刚被重置」的形状：上游已完成，目标区域与后代停在第 0 轮。
        var graph = PlanRuntimeHarness.Compile(f.Spec, Cyclic());
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var nodes = ExecutionCheckpoint.NodesOf(plan);
        var keyOf = nodes.ToDictionary(entry => entry.Node, entry => entry.Key);
        var outerRegion = plan.Loops.Single(region => region.ParentId < 0);
        var innerRegion = plan.Loops.Single(region => region.ParentId == outerRegion.Id);
        var outerPath = PathKeyOf(plan, outerRegion.Header);
        var innerPath = outerPath + "/" + PathKeyOf(plan, innerRegion.Header);
        var entryEdge = plan.Edges.Single(edge =>
            ReferenceEquals(edge.Sender, f.Start) && ReferenceEquals(edge.Receiver, f.OuterHead));

        var checkpoint = new ExecutionCheckpoint
        {
            FormatVersion = ExecutionCheckpoint.CurrentFormatVersion,
            Mode = (int)GraphMode.Cyclic,
            Attempt = 2,
            PassEpoch = 2,
            Data = "S",
            Shape = nodes.Select(entry => entry.Key).ToList(),
            Types = nodes.Select(entry => entry.Node.GetType().Name).ToList(),
            EdgeShape = plan.Edges.Select(edge => edge.Key).ToList(),
            ActivationStates = nodes.ToDictionary(
                entry => entry.Key,
                entry => ReferenceEquals(entry.Node, f.Start)
                    ? (int)NodeActivationState.Completed
                    : (int)NodeActivationState.Inactive),
            Outputs = new Dictionary<string, object?> { [keyOf[f.Start]] = "S" },
            RegionIterations = new Dictionary<string, int>
            {
                [outerPath] = 0,
                [innerPath] = 0,
            },
            RedirectRegionPath = outerPath,
            EdgeBuffers =
            [
                new EdgeArrivalCheckpoint
                {
                    EdgeKey = entryEdge.Key,
                    Value = "S",
                    TokenId = 1,
                    RootTokenId = 1,
                    Iteration = 0,
                    PassEpoch = 2,
                },
            ],
            NextTokenId = 2,
        };

        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context, resumeFrom: checkpoint);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(0, f.Start.Calls, "the completed upstream node is not driven again");

        var outerStarted = sink.Observations
            .Where(observation => observation.Kind == PipelineObservationKind.DagLoopIterationStarted &&
                                  ReferenceEquals(observation.Node, f.OuterHead))
            .Select(observation => Convert.ToInt32(observation.Value))
            .ToArray();
        CollectionAssert.AreEqual(new[] { 0, 1 }, outerStarted, "the redirected region resumes at iteration zero");
        Assert.IsTrue(resumedEntry.Any(value => Equals(value, "S")),
            "the preserved upstream output is re-delivered to the resumed region");
        Assert.AreEqual("OUT", context.Result);
    }

    [TestMethod]
    public async Task CyclicRedirect_StillHonoursThe50Cap()
    {
        var a = new RedirectableNode("a");
        var b = new ProbeNode("b");
        ProbeGraph.Wire(a, b);
        ProbeGraph.Wire(b, a);
        var spec = new GraphSpec("CyclicRedirectCap", a, [a, b], [(a, b), (b, a)]);

        a.Handler = (ctx, _) => { ((IRunLog)ctx).Error("boom"); return "A"; };
        a.Resolve = _ => a;
        b.Handler = (_, _) => "B";

        var graph = PlanRuntimeHarness.Compile(spec, FixedCount(1000));
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.IsTrue(a.Calls.Count <= 52, "the 50-redirect cap bounds the restarted drives");
        Assert.IsTrue(sink.Has(PipelineObservationKind.RedirectLimitExceeded));
    }

    [TestMethod]
    public async Task CyclicRedirect_AcyclicDominator_StillWorksInACyclicPlan()
    {
        var s = new ProbeNode("s");
        var a = new RedirectableNode("a");
        var b = new ProbeNode("b");
        var l1 = new ProbeNode("l1");
        var l2 = new ProbeNode("l2");
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(a, b);
        ProbeGraph.Wire(s, l1);
        ProbeGraph.Wire(l1, l2);
        ProbeGraph.Wire(l2, l1);
        var spec = new GraphSpec(
            "CyclicAcyclicRedirect", s, [s, a, b, l1, l2],
            [(s, a), (a, b), (s, l1), (l1, l2), (l2, l1)]);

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
        l1.Handler = (_, _) => "L1";
        l2.Handler = (_, _) => "L2";

        var graph = PlanRuntimeHarness.Compile(spec, FixedCount(1));
        var plan = PlanRuntimeHarness.PlanOf(graph);
        Assert.IsTrue(plan.Loops.Count > 0, "precondition: the plan is cyclic");
        Assert.IsEmpty(PlanRuntimeHarness.NodePlanOf(graph, a).LoopPath, "a is outside every loop");
        Assert.IsEmpty(PlanRuntimeHarness.NodePlanOf(graph, s).LoopPath, "s is outside every loop");

        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(2, s.Calls, "the dominator is re-driven by the acyclic suffix reset");
        Assert.HasCount(2, a.Calls);
        Assert.HasCount(1, b.Calls, "the sink was never reached before the redirect");
        Assert.IsTrue(sink.Has(PipelineObservationKind.RedirectAccepted));
    }
}
