using System;
using System.Collections.Generic;
using System.Linq;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 5: cyclic token execution. A back edge that is active produces the next iteration; suppressing it (an
/// unhandled <c>RuntimeValidateEdge</c> defaults to continue, a handler returning false ends the region) exits the
/// loop, and the region cap fails the run with <c>GraphIterationLimitExceeded</c>.
/// </summary>
[TestClass]
public class TokenGraphTests
{
    private static CompilePlanOptions Cyclic(int maxIterations = 1000)
        => new() { RequestedMode = GraphMode.Cyclic, DefaultMaxLoopIterations = maxIterations };

    // 迭代号随到达携带；没有到达时与旧旁路契约一样报告 -1。
    private static int IterationOf(ITaskContext ctx)
        => ctx.Input.Count > 0 ? ctx.Input.Arrivals[0].Iteration : -1;

    private static (GraphSpec Spec, CompiledGraph Graph, GraphPlan Plan) Terminating(int limit)
    {
        var spec = GraphFixtures.TerminatingLoop();
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");

        a.Handler = (ctx, _) => IterationOf(ctx);
        b.Handler = (ctx, _) => IterationOf(ctx);

        // The back edge is A→B or B→A depending on the SCC tree; both senders answer the same guard.
        Func<IAccessContext, bool> guard = access => Convert.ToInt32(access.Value ?? 0) < limit;
        a.AccessGate = guard;
        b.AccessGate = guard;

        var graph = PlanRuntimeHarness.Compile(spec, Cyclic());
        return (spec, graph, PlanRuntimeHarness.PlanOf(graph));
    }

    [TestMethod]
    public void TerminatingLoop_EmitsOneLoopRegionWithABackEdge()
    {
        var (_, _, plan) = Terminating(2);

        Assert.HasCount(1, plan.Loops);
        Assert.AreEqual(1, plan.Loops[0].BackEdges.Count);
        Assert.IsTrue(plan.Edges.Any(edge => edge.IsBackEdge));
    }

    [TestMethod]
    public async Task TerminatingLoop_StopsNaturally_BeforeTheLimit()
    {
        var (spec, graph, _) = Terminating(2);

        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual("Completed", context.Status);
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        Assert.HasCount(3, a.Calls, "iterations 0, 1, 2; the guard suppresses the third back edge");
        Assert.HasCount(3, b.Calls);
    }

    [TestMethod]
    public async Task TerminatingLoop_SuppressedEmissionEndsTheRegion()
    {
        var spec = GraphFixtures.TerminatingLoop();
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        a.Handler = (_, _) => "A";
        b.Handler = (_, _) => "B";
        b.AccessGate = access => access.Value is null;   // compile-time allowed, runtime denied

        var graph = PlanRuntimeHarness.Compile(spec, Cyclic());
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, a.Calls);
        Assert.HasCount(1, b.Calls);
    }

    [TestMethod]
    public async Task SelfLoop_ExhaustsMaxIterations_AndFails()
    {
        var spec = GraphFixtures.SelfLoop();
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        a.Handler = (_, _) => "A";

        var graph = PlanRuntimeHarness.Compile(spec, Cyclic(maxIterations: 3));
        var context = new RuntimeContext();
        var sink = new RecordingObservationSink();
        context.ObservationSinks = [sink];

        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.AreEqual("Stopped", context.Status);
        Assert.AreEqual(-1, context.CurrentOrder);
        Assert.HasCount(3, a.Calls, "the loop stops at its cap");
    }

    [TestMethod]
    public async Task MaxTotalSteps_StopsAWideTokenExplosion()
    {
        var spec = GraphFixtures.TerminatingLoop();
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        a.Handler = (_, _) => "A";
        b.Handler = (_, _) => "B";
        a.AccessGate = _ => true;
        b.AccessGate = _ => true;

        var graph = PlanRuntimeHarness.Compile(spec, Cyclic(maxIterations: 100));
        var context = new RuntimeContext
        {
            TokenOptions = new TokenGraphOptions { MaxTotalSteps = 4 },
        };

        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.AreEqual("Stopped", context.Status);
    }

    [TestMethod]
    public async Task MaxIterationsPerNode_StopsTheLoop()
    {
        var spec = GraphFixtures.TerminatingLoop();
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        a.Handler = (_, _) => "A";
        b.Handler = (_, _) => "B";
        a.AccessGate = _ => true;
        b.AccessGate = _ => true;

        var graph = PlanRuntimeHarness.Compile(spec, Cyclic(maxIterations: 100));
        var context = new RuntimeContext
        {
            TokenOptions = new TokenGraphOptions { MaxIterationsPerNode = 2 },
        };

        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
    }

    [TestMethod]
    public async Task Loop_EmitsIterationObservations()
    {
        var (_, graph, _) = Terminating(1);
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };

        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(2, sink.CountOf(PipelineObservationKind.DagLoopIterationStarted),
            "the guard allows iterations 0 and 1");
        Assert.AreEqual(2, sink.CountOf(PipelineObservationKind.DagLoopIterationCompleted));
    }

    [TestMethod]
    public async Task NodeRevisitedInLoop_SeesPerIterationValues()
    {
        var spec = GraphFixtures.TerminatingLoop();
        var seen = new List<int>();
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        a.Handler = (ctx, _) => { var iteration = IterationOf(ctx); seen.Add(iteration); return iteration; };
        b.Handler = (ctx, _) => { var iteration = IterationOf(ctx); seen.Add(iteration); return iteration; };
        Func<IAccessContext, bool> guard = access => Convert.ToInt32(access.Value ?? 0) < 2;
        a.AccessGate = guard;
        b.AccessGate = guard;

        var graph = PlanRuntimeHarness.Compile(spec, Cyclic());
        // 入口种子让循环头的首次驱动也带一个到达（迭代 0）；否则它是空输入、没有迭代号可读。
        await PlanRuntimeHarness.RunAsync(graph, seed: "seed");

        CollectionAssert.AreEqual(new[] { 0, 0, 1, 1, 2, 2 }, seen,
            "each iteration is visible to the nodes that run in it");
    }
}
