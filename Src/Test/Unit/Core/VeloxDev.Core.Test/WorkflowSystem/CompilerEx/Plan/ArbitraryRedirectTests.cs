using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 2: arbitrary cross-region redirect is the only redirect behavior. Any plan node is a valid target: the
/// executor classifies the target region against the failing region, resets the forward cone plus the restart
/// subtree, and re-enters at a header (region modes) or the target itself (acyclic modes). Only a target with no
/// compiled plan entry is rejected.
/// </summary>
[TestClass]
public class ArbitraryRedirectTests
{
    // ── 选项 ───────────────────────────────────────────────────────────────

    // FixedCount 把每个区域的迭代次数钉死：n = 进入后的总轮数。
    private static WorkflowCompileOptions ArbitraryFixed(int iterations)
        => new()
        {
            RequestedMode = GraphMode.Cyclic,
            LoopPolicyResolver = _ => new LoopPolicyOptions(iterations, LoopPolicyKind.FixedCount),
        };

    // While + 有界上限，配合 AccessGate 控制退出（与 CrossRegionRedirectTests 同一套夹具）。
    private static WorkflowCompileOptions ArbitraryWhile()
        => new()
        {
            RequestedMode = GraphMode.Cyclic,
            MaxLoopIterations = 1000,
        };

    private static int IterationOf(ITaskContext ctx)
        => ctx.Input.Count > 0 ? ctx.Input.Arrivals[0].Iteration : -1;

    // ── 嵌套夹具（外层循环含内层循环） ─────────────────────────────────────

    private sealed record NestedFixture(
        GraphSpec Spec,
        ProbeNode Start,
        ProbeNode OuterHead,
        RedirectableNode Mid,
        ProbeNode InnerHead,
        RedirectableNode InnerBody,
        RedirectableNode AfterInner,
        ProbeNode Out);

    private static NestedFixture NestedRedirect()
    {
        var s = new ProbeNode("s");
        var outerHead = new ProbeNode("outerHead");
        var mid = new RedirectableNode("mid");
        var innerHead = new ProbeNode("innerHead");
        var innerBody = new RedirectableNode("innerBody");
        var afterInner = new RedirectableNode("afterInner");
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

    private static void WireNestedHandlers(NestedFixture f)
    {
        f.Start.Handler = (_, _) => "S";
        f.OuterHead.Handler = (_, _) => "OH";
        f.Mid.Handler = (_, _) => "M";
        f.InnerHead.Handler = (_, _) => "IH";
        f.InnerBody.Handler = (_, _) => "IB";
        f.AfterInner.Handler = (_, _) => "AI";
        f.Out.Handler = (_, _) => "OUT";
    }

    private static string PathKeyOf(GraphPlan plan, INodeComponent header)
    {
        foreach (var (node, key) in ExecutionCheckpoint.NodesOf(plan))
            if (ReferenceEquals(node, header)) return key;
        throw new InvalidOperationException("the header is not part of the plan");
    }

    private static PipelineObservation Accepted(RecordingObservationSink sink)
        => sink.Observations.First(observation =>
            observation.Kind == PipelineObservationKind.RedirectAccepted);

    // ── 1. 兄弟区域：重开共同父区域 ─────────────────────────────────────────

    // 外层循环体内顺序摆两个子循环；a 属于 A 区，b 属于 B 区，两者不可比，LCA 是外层区域。
    private sealed record SiblingFixture(
        GraphSpec Spec, ProbeNode S, ProbeNode OuterHead, ProbeNode AHead,
        RedirectableNode ABody, ProbeNode BHead, ProbeNode BBody, ProbeNode OuterTail, ProbeNode Out);

    private static SiblingFixture SiblingRegions()
    {
        var s = new ProbeNode("s");
        var outerHead = new ProbeNode("outerHead");
        var aHead = new ProbeNode("aHead");
        var aBody = new RedirectableNode("aBody");
        var bHead = new ProbeNode("bHead");
        var bBody = new ProbeNode("bBody");
        var outerTail = new ProbeNode("outerTail");
        var outNode = new ProbeNode("out");

        ProbeGraph.Wire(s, outerHead);
        ProbeGraph.Wire(outerHead, aHead);
        ProbeGraph.Wire(aHead, aBody);
        ProbeGraph.Wire(aBody, aHead);
        ProbeGraph.Wire(aBody, bHead);
        ProbeGraph.Wire(bHead, bBody);
        ProbeGraph.Wire(bBody, bHead);
        ProbeGraph.Wire(bBody, outerTail);
        ProbeGraph.Wire(outerTail, outerHead);
        ProbeGraph.Wire(outerTail, outNode);

        var spec = new GraphSpec(
            "SiblingRegions",
            s,
            [s, outerHead, aHead, aBody, bHead, bBody, outerTail, outNode],
            [
                (s, outerHead), (outerHead, aHead), (aHead, aBody), (aBody, aHead), (aBody, bHead),
                (bHead, bBody), (bBody, bHead), (bBody, outerTail), (outerTail, outerHead), (outerTail, outNode),
            ]);

        return new SiblingFixture(spec, s, outerHead, aHead, aBody, bHead, bBody, outerTail, outNode);
    }

    [TestMethod]
    public async Task ArbitraryRedirect_SiblingRegion_RestartsCommonParent()
    {
        var f = SiblingRegions();
        f.S.Handler = (_, _) => "S";
        f.OuterHead.Handler = (_, _) => "OH";
        f.AHead.Handler = (_, _) => "AH";
        f.BHead.Handler = (_, _) => "BH";
        f.BBody.Handler = (_, _) => "BB";
        f.OuterTail.Handler = (_, _) => "OT";
        f.Out.Handler = (_, _) => "OUT";

        var drives = 0;
        f.ABody.Handler = (_, _) =>
        {
            drives++;
            if (drives == 1) throw new InvalidOperationException("boom");
            return "AB";
        };
        f.ABody.Resolve = _ => drives == 1 ? (INodeComponent)f.BHead : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, ArbitraryFixed(1));
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(2, f.OuterHead.Calls, "the common parent region restarts at iteration zero");
        Assert.HasCount(1, f.BBody.Calls, "the sibling region runs once after the restart");
        Assert.AreSame(f.OuterHead, Accepted(sink).Value, "the accepted entry is the common parent header");
    }

    // ── 2. 后代区域：只重开子区域，祖先轮次继续 ─────────────────────────────

    [TestMethod]
    public async Task ArbitraryRedirect_DescendantRegion_RestartsChildOnly()
    {
        var f = NestedRedirect();
        WireNestedHandlers(f);

        var drives = 0;
        f.AfterInner.Handler = (_, _) =>
        {
            drives++;
            if (drives == 1) throw new InvalidOperationException("boom");
            return "AI";
        };
        f.AfterInner.Resolve = _ => drives == 1 ? (INodeComponent)f.InnerHead : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, ArbitraryFixed(1));
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, f.OuterHead.Calls, "the ancestor region is not restarted");
        Assert.HasCount(2, f.InnerHead.Calls, "the descendant region is force-entered again inside the same outer iteration");
        Assert.AreSame(f.InnerHead, Accepted(sink).Value);
    }

    [TestMethod]
    public async Task ArbitraryRedirect_OuterToInner_RestartsChildInsideCurrentIteration()
    {
        var f = NestedRedirect();
        WireNestedHandlers(f);

        var drives = 0;
        f.Mid.Handler = (_, _) =>
        {
            drives++;
            if (drives == 1) throw new InvalidOperationException("boom");
            return "M";
        };
        f.Mid.Resolve = _ => drives == 1 ? (INodeComponent)f.InnerHead : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, ArbitraryFixed(1));
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, f.OuterHead.Calls, "the ancestor region keeps the current iteration");
        Assert.HasCount(1, f.InnerHead.Calls, "the child is force-entered even though its entry edge was never delivered");
        Assert.HasCount(1, f.Out.Calls);
        Assert.AreSame(f.InnerHead, Accepted(sink).Value);
    }

    // ── 3. 循环外 → 循环内（Into） ─────────────────────────────────────────

    private sealed record AcyclicIntoFixture(
        GraphSpec Spec, ProbeNode S, RedirectableNode A, ProbeNode LoopHead, ProbeNode LoopBody, ProbeNode Out);

    private static AcyclicIntoFixture AcyclicIntoLoop()
    {
        var s = new ProbeNode("s");
        var a = new RedirectableNode("a");
        var loopHead = new ProbeNode("loopHead");
        var loopBody = new ProbeNode("loopBody");
        var outNode = new ProbeNode("out");

        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(a, loopHead);
        ProbeGraph.Wire(loopHead, loopBody);
        ProbeGraph.Wire(loopBody, loopHead);
        ProbeGraph.Wire(loopBody, outNode);

        var spec = new GraphSpec(
            "AcyclicIntoLoop",
            s,
            [s, a, loopHead, loopBody, outNode],
            [(s, a), (a, loopHead), (loopHead, loopBody), (loopBody, loopHead), (loopBody, outNode)]);

        return new AcyclicIntoFixture(spec, s, a, loopHead, loopBody, outNode);
    }

    [TestMethod]
    public async Task ArbitraryRedirect_AcyclicToLoop_PreparesRegionAndDrivesTarget()
    {
        var f = AcyclicIntoLoop();
        f.S.Handler = (_, _) => "S";
        f.LoopHead.Handler = (_, _) => "LH";
        f.LoopBody.Handler = (_, _) => "LB";
        f.Out.Handler = (_, _) => "OUT";

        var drives = 0;
        f.A.Handler = (_, _) =>
        {
            drives++;
            if (drives == 1) throw new InvalidOperationException("boom");
            return "A";
        };
        f.A.Resolve = _ => drives == 1 ? (INodeComponent)f.LoopHead : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, ArbitraryFixed(1));
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, f.A.Calls, "the failing acyclic node is not re-driven");
        Assert.HasCount(1, f.LoopHead.Calls, "the forced region runs from its header");
        Assert.HasCount(1, f.Out.Calls);
        Assert.AreSame(f.LoopHead, Accepted(sink).Value, "the accepted entry is the loop header");
    }

    // ── 4. 循环内 → 循环外（Out） ──────────────────────────────────────────

    private sealed record LoopToAcyclicFixture(
        GraphSpec Spec, ProbeNode S, ProbeNode LoopHead, RedirectableNode LoopBody, ProbeNode Out);

    private static LoopToAcyclicFixture LoopToAcyclic()
    {
        var s = new ProbeNode("s");
        var loopHead = new ProbeNode("loopHead");
        var loopBody = new RedirectableNode("loopBody");
        var outNode = new ProbeNode("out");

        ProbeGraph.Wire(s, loopHead);
        ProbeGraph.Wire(loopHead, loopBody);
        ProbeGraph.Wire(loopBody, loopHead);
        ProbeGraph.Wire(loopBody, outNode);

        var spec = new GraphSpec(
            "LoopToAcyclic",
            s,
            [s, loopHead, loopBody, outNode],
            [(s, loopHead), (loopHead, loopBody), (loopBody, loopHead), (loopBody, outNode)]);

        return new LoopToAcyclicFixture(spec, s, loopHead, loopBody, outNode);
    }

    [TestMethod]
    public async Task ArbitraryRedirect_LoopToAcyclic_UnwindsToTopAndResumes()
    {
        var f = LoopToAcyclic();
        f.S.Handler = (_, _) => "S";
        f.LoopHead.Handler = (_, _) => "LH";
        f.Out.Handler = (_, _) => "OUT";

        var drives = 0;
        f.LoopBody.Handler = (_, _) =>
        {
            drives++;
            if (drives == 1) throw new InvalidOperationException("boom");
            return "LB";
        };
        // 目标是从起点重新走：Outside every loop，重置前向锥后从顶部重跑。
        f.LoopBody.Resolve = _ => drives == 1 ? (INodeComponent)f.S : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, ArbitraryFixed(1));
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(2, f.S.Calls, "the acyclic target is driven at the top level after the unwind");
        Assert.HasCount(2, f.LoopHead.Calls, "the loop is re-entered from its header");
        Assert.HasCount(1, f.Out.Calls);
        Assert.AreSame(f.S, Accepted(sink).Value);
    }

    // ── 5. 非 header 目标：映射到包含区域 header ──────────────────────────

    [TestMethod]
    public async Task ArbitraryRedirect_ToNonHeaderNode_RestartsContainingRegion()
    {
        var f = NestedRedirect();
        WireNestedHandlers(f);

        var drives = 0;
        f.InnerBody.Handler = (_, _) =>
        {
            drives++;
            if (drives == 1) throw new InvalidOperationException("boom");
            return "IB";
        };
        // 目标是同区域里的非 header 节点 innerBody：应重开 inner 区域并映射到 innerHead。
        f.InnerBody.Resolve = _ => drives == 1 ? (INodeComponent)f.InnerBody : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, ArbitraryFixed(1));
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(2, f.InnerHead.Calls, "the containing region restarts at its header");
        Assert.AreSame(f.InnerHead, Accepted(sink).Value,
            "a non-header target is never entered mid-body: the header is the entry");
    }

    // ── 6. 保留上游产物 ────────────────────────────────────────────────────

    [TestMethod]
    public async Task ArbitraryRedirect_PreservesUpstreamOutputs_AndDropsResetOutputs()
    {
        var f = NestedRedirect();
        WireNestedHandlers(f);

        var received = new List<object?[]>();
        f.OuterHead.Handler = (ctx, _) =>
        {
            received.Add(ctx.Input.Arrivals.Select(arrival => arrival.Value).ToArray());
            return "OH";
        };

        var drives = 0;
        f.InnerBody.Handler = (_, _) =>
        {
            drives++;
            if (drives == 1) throw new InvalidOperationException("boom");
            return "IB";
        };
        f.InnerBody.Resolve = _ => drives == 1 ? (INodeComponent)f.OuterHead : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, ArbitraryFixed(1));
        await PlanRuntimeHarness.RunAsync(graph);

        Assert.HasCount(1, f.Start.Calls, "the upstream node outside the reset scope is preserved");
        Assert.HasCount(2, received);
        Assert.IsTrue(received[0].Any(value => Equals(value, "S")), "the first entry delivers the upstream output");
        Assert.IsTrue(received[1].Any(value => Equals(value, "S")),
            "the restarted iteration zero re-delivers the preserved upstream output");
    }

    // ── 7. 从重定向检查点恢复：重置作用域从第 0 轮开始 ─────────────────────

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

    [TestMethod]
    public async Task ArbitraryRedirect_ThenResume_StartsResetScopeAtZero()
    {
        var f = NestedRedirect();
        GateNestedLoops(f, outer: 2, inner: 2, out _);

        var resumedEntry = new List<object?>();
        f.OuterHead.Handler = (ctx, _) =>
        {
            if (ctx.Input.Count > 0) resumedEntry.Add(ctx.Input.Arrivals[0].Value);
            return "OH";
        };

        var graph = PlanRuntimeHarness.Compile(f.Spec, ArbitraryWhile());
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
            RegionIterations = new Dictionary<string, int> { [outerPath] = 0, [innerPath] = 0 },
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

    // ── 8. 50 次上限 ──────────────────────────────────────────────────────

    [TestMethod]
    public async Task ArbitraryRedirect_StillHonoursThe50Cap()
    {
        var a = new RedirectableNode("a");
        var b = new ProbeNode("b");
        ProbeGraph.Wire(a, b);
        ProbeGraph.Wire(b, a);
        var spec = new GraphSpec("ArbitraryRedirectCap", a, [a, b], [(a, b), (b, a)]);

        a.Handler = (ctx, _) => { ((IRunLog)ctx).Error("boom"); return "A"; };
        a.Resolve = _ => a;
        b.Handler = (_, _) => "B";

        var graph = PlanRuntimeHarness.Compile(spec, ArbitraryFixed(1000));
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.IsTrue(a.Calls.Count <= 52, "the shared 50-redirect cap bounds the restarted drives");
        Assert.IsTrue(sink.Has(PipelineObservationKind.RedirectLimitExceeded));
    }

    // ── 9. epoch 与幂等键 ─────────────────────────────────────────────────

    [TestMethod]
    public async Task ArbitraryRedirect_IncrementsEpoch_AndTheIdempotencyKey()
    {
        var f = NestedRedirect();
        WireNestedHandlers(f);

        var keys = new List<string>();
        f.OuterHead.Handler = (ctx, _) =>
        {
            keys.Add(((IIdempotentTaskContext)ctx).CurrentIdempotencyKey ?? "");
            return "OH";
        };

        var drives = 0;
        f.InnerBody.Handler = (_, _) =>
        {
            drives++;
            if (drives == 1) throw new InvalidOperationException("boom");
            return "IB";
        };
        f.InnerBody.Resolve = _ => drives == 1 ? (INodeComponent)f.OuterHead : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, ArbitraryFixed(1));
        var context = new RuntimeContext { RunId = "run-arbitrary" };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.IsTrue(f.InnerBody.Calls.Count >= 2);
        Assert.AreEqual(1, f.InnerBody.Calls[0].Attempt, "the failing drive runs in the first pass");
        Assert.AreEqual(2, f.InnerBody.Calls[1].Attempt, "the restarted drive runs in the incremented epoch");
        Assert.IsTrue(keys.Any(key => key.EndsWith(":0:2", StringComparison.Ordinal)),
            "the idempotency key carries the new pass epoch");
    }

    // ── 10. 批内剩余部分被丢弃 ─────────────────────────────────────────────

    [TestMethod]
    public async Task ArbitraryRedirect_DiscardsTheUnappliedBatchRemainder()
    {
        // s 扇出到 a / b / c。a、b、c 同一批就绪；a 接受重定向后，批内 b、c 的结果不应用，
        // 但在重置作用域内被重跑一次 —— 汇合点 j 因此只看到每个输入一次。
        var s = new ProbeNode("s");
        var a = new RedirectableNode("a");
        var b = new ProbeNode("b");
        var j = new ProbeNode("j");
        var c = new ProbeNode("c");
        var l1 = new ProbeNode("l1");
        var l2 = new ProbeNode("l2");

        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(s, b);
        ProbeGraph.Wire(s, c);
        ProbeGraph.Wire(a, j);
        ProbeGraph.Wire(b, j);
        ProbeGraph.Wire(c, l1);
        ProbeGraph.Wire(l1, l2);
        ProbeGraph.Wire(l2, l1);

        var spec = new GraphSpec(
            "BatchRemainder",
            s,
            [s, a, b, j, c, l1, l2],
            [(s, a), (s, b), (s, c), (a, j), (b, j), (c, l1), (l1, l2), (l2, l1)]);

        s.Handler = (_, _) => "S";
        b.Handler = (_, _) => "B";
        j.Handler = (_, _) => "J";
        c.Handler = (_, _) => "C";
        l1.Handler = (_, _) => "L1";
        l2.Handler = (_, _) => "L2";

        var drives = 0;
        a.Handler = (_, _) =>
        {
            drives++;
            if (drives == 1) throw new InvalidOperationException("boom");
            return "A";
        };
        a.Resolve = _ => drives == 1 ? (INodeComponent)s : null;

        var graph = PlanRuntimeHarness.Compile(spec, ArbitraryFixed(1));
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(2, b.Calls,
            "the discarded batch member ran once before the redirect and once after the reset");
        Assert.HasCount(1, j.Calls, "the join sees each input exactly once because the remainder was discarded");
    }

    // ── 11. 默认作用域回归：保留旧拒绝 ─────────────────────────────────────

    // ── 11. 互不相交的顶层区域：退出当前链并进入目标 ──────────────────────

    [TestMethod]
    public async Task ArbitraryRedirect_DisjointTopLevelRegions_EscapesToTarget()
    {
        // 两个顶层兄弟环：a↔b、c↔d；a 失败后跳到 d 所在的环，没有共同祖先可重开。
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
        var spec = new GraphSpec("DisjointSibling", s, [s, a, b, c, d], [(s, a), (a, b), (b, a), (s, c), (c, d), (d, c)]);

        s.Handler = (_, _) => "S";
        b.Handler = (_, _) => "B";
        c.Handler = (_, _) => "C";
        d.Handler = (_, _) => "D";

        var drives = 0;
        a.Handler = (_, _) =>
        {
            drives++;
            if (drives == 1) throw new InvalidOperationException("boom");
            return "A";
        };
        a.Resolve = _ => drives == 1 ? (INodeComponent)d : null;

        var graph = PlanRuntimeHarness.Compile(spec, ArbitraryFixed(1));
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, d.Calls, "the target region runs from its header");
        Assert.AreSame(c, Accepted(sink).Value,
            "a cross-region target maps to the header of its containing region");
    }

    // ── 12. 无效目标的精确拒绝 ─────────────────────────────────────────────

    [TestMethod]
    public async Task ArbitraryRedirect_UnknownTarget_IsRejectedWithAPreciseDiagnostic()
    {
        var f = NestedRedirect();
        WireNestedHandlers(f);

        var stranger = new ProbeNode("stranger");
        var drives = 0;
        f.InnerBody.Handler = (_, _) =>
        {
            drives++;
            throw new InvalidOperationException("boom");
        };
        f.InnerBody.Resolve = _ => drives == 1 ? stranger : null;

        var graph = PlanRuntimeHarness.Compile(f.Spec, ArbitraryFixed(1));
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome, "an uncompiled target ends the flow");
        var rejection = sink.Observations.First(observation =>
            observation.Kind == PipelineObservationKind.RedirectRejected);
        StringAssert.Contains(rejection.Message ?? "", PlanDiagnosticCodes.RedirectUnsupported);
        StringAssert.Contains(rejection.Message ?? "", "no compiled plan entry");
        Assert.IsFalse(sink.Has(PipelineObservationKind.RedirectAccepted));
    }

    // ── 13. 粗粒度（扁平回退区域）警告 ─────────────────────────────────────

    [TestMethod]
    public async Task ArbitraryRedirect_IntoFlatRegion_EmitsCoarseScopeWarning()
    {
        // IrreducibleScc 的回边集合重叠，编译成单个扁平回退区域；任意重定向重开它 ⇒ 整簇重开，警告一次。
        var s = new ProbeNode("s");
        var a = new RedirectableNode("a");
        var b = new ProbeNode("b");
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(s, b);
        ProbeGraph.Wire(a, b);
        ProbeGraph.Wire(b, a);
        var spec = new GraphSpec("CoarseFlat", s, [s, a, b], [(s, a), (s, b), (a, b), (b, a)]);

        s.Handler = (_, _) => "S";
        b.Handler = (_, _) => "B";

        var drives = 0;
        a.Handler = (_, _) =>
        {
            drives++;
            if (drives == 1) throw new InvalidOperationException("boom");
            return "A";
        };
        a.Resolve = _ => drives == 1 ? (INodeComponent)b : null;

        var graph = PlanRuntimeHarness.Compile(spec, ArbitraryFixed(1));
        var plan = PlanRuntimeHarness.PlanOf(graph);
        Assert.IsTrue(plan.Loops.Any(region => region.Kind != LoopRegionKind.Natural),
            "precondition: a coarse multi-entry / cluster region");

        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.IsTrue(context.Logs.Any(line => line.Contains(PlanDiagnosticCodes.RedirectCoarseScope, StringComparison.Ordinal)),
            "the coarse scope is reported as a warning");
        Assert.IsTrue(sink.Observations.Any(observation =>
                observation.Kind == PipelineObservationKind.DiagnosticReported &&
                (observation.Message ?? "").Contains(PlanDiagnosticCodes.RedirectCoarseScope, StringComparison.Ordinal)),
            "the warning is observed once");
        Assert.IsTrue(sink.Has(PipelineObservationKind.RedirectAccepted));
    }
}
