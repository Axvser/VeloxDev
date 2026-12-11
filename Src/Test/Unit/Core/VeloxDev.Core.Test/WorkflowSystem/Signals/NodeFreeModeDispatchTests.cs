using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Test.WorkflowSystem.Signals;

/// <summary>
/// Free mode and engine mode share one dispatch: a node's <see cref="INodeFreeMode"/> helper answers edge
/// validation, redirect, routing, join/loop policy and observation at both the PNFJ and the general path, while a
/// component handler still wins and nothing is called twice.
/// </summary>
[TestClass]
public class NodeFreeModeDispatchTests
{
    [TestMethod]
    public async Task HelperEdgeGate_PrunesTheCompileEdge()
    {
        var helper = new FreeModeProbeHelper { OnValidateEdge = (_, _, _, _) => Task.FromResult<bool?>(false) };
        var a = new FreeModeNode("a", helper);
        var b = new ProbeNode("b");
        ProbeGraph.Wire(a, b);

        var graph = ProbeGraph.Compile(a);

        CollectionAssert.AreEqual(new INodeComponent[] { a }, GraphFixtures.CompiledNodes(graph).ToArray(),
            "the helper rejected the only edge, so b is not part of the compiled topology");
        Assert.IsTrue(helper.ValidateEdgeCalls >= 1, "the helper's free-mode entry answered the compile gate");
    }

    [TestMethod]
    public async Task HelperEdgeGate_IsUsedByTheRuntimeBroadcast()
    {
        var helper = new FreeModeProbeHelper { OnValidateEdge = (_, _, _, _) => Task.FromResult<bool?>(false) };
        var a = new FreeModeNode("a", helper);
        var b = new ProbeNode("b");
        ProbeGraph.Wire(a, b);

        await a.StandardBroadcastAsync("payload", CancellationToken.None);

        Assert.IsEmpty(b.ReceivedDeliveries, "the helper vetoed the runtime edge");
        Assert.AreEqual(1, helper.ValidateEdgeCalls, "the helper is asked once, not once per fallback layer");
    }

    [TestMethod]
    public async Task HelperRedirect_IsUsedOnTheGeneralPath()
    {
        var helper = new FreeModeProbeHelper();
        var s = new ProbeNode("s") { Handler = (_, _) => "S" };
        var a = new FreeModeNode("a", helper);
        ProbeGraph.Wire(s, a);

        helper.OnResolveRedirect = (ctx, _) => Task.FromResult<INodeComponent?>(ctx.Attempt == 1 ? s : null);
        a.Handler = (ctx, _) =>
        {
            if (ctx is IRuntimeContext runtime && runtime.Attempt == 1) ((IRunLog)runtime).Error("retry");
            return "A";
        };

        var spec = new GraphSpec("HelperRedirect", s, [s, a], [(s, a)]);
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(2, a.Calls, "the helper's redirect re-ran the suffix");
        Assert.AreEqual(1, helper.ResolveRedirectCalls, "the helper answered once");
    }

    [TestMethod]
    public async Task HelperRedirect_IsUsedOnThePnfjPath()
    {
        var helper = new FreeModeProbeHelper();
        var s = new ProbeNode("s") { Handler = (_, _) => "S" };
        var a = new FreeModeNode("a", helper);
        ProbeGraph.Wire(s, a);

        helper.OnResolveRedirect = (ctx, _) => Task.FromResult<INodeComponent?>(ctx.Attempt == 1 ? s : null);
        a.Handler = (ctx, _) =>
        {
            if (ctx is IRuntimeContext runtime && runtime.Attempt == 1) ((IRunLog)runtime).Error("retry");
            return "A";
        };

        var context = await ProbeGraph.RunAsync(ProbeGraph.Compile(s));

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(2, a.Calls);
        Assert.AreEqual(1, helper.ResolveRedirectCalls);
    }

    [TestMethod]
    public async Task HelperRouteTableAndKey_DriveTheRouter()
    {
        var helper = new FreeModeProbeHelper();
        var router = new FreeModeNode("s", helper);
        var x = new ProbeNode("x");
        var y = new ProbeNode("y");
        ProbeGraph.Wire(router, x);
        ProbeGraph.Wire(router, y);

        var table = new RouteTable
        {
            ["K1"] = [x],
            ["K2"] = [y],
        };
        helper.OnRouteTable = _ => Task.FromResult<RouteTable?>(table);
        helper.OnRouteKey = (_, _) => Task.FromResult<object?>("K1");

        var spec = new GraphSpec("HelperRouter", router, [router, x, y], [(router, x), (router, y)]);
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var plan = PlanRuntimeHarness.PlanOf(graph);

        Assert.IsTrue(plan.Edges.Count > 0);
        Assert.IsTrue(plan.Edges.All(edge => Equals(edge.RouteKey, "K1")),
            "the helper's static route key kept only K1");
        Assert.IsTrue(helper.RouteTableCalls > 0, "the helper's table was asked for");
        Assert.IsTrue(helper.RouteKeyCalls > 0, "the helper's key was asked for");
    }

    [TestMethod]
    public async Task HelperJoinPolicy_IsUsedBeforeInference()
    {
        var helper = new FreeModeProbeHelper { JoinPolicy = JoinPolicyKind.WaitAny };
        var s = new ProbeNode("s") { Handler = (_, _) => "S" };
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        var j = new FreeModeNode("j", helper) { Handler = (_, _) => "J" };
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(s, b);
        ProbeGraph.Wire(a, j);
        ProbeGraph.Wire(b, j);

        var spec = new GraphSpec("HelperJoin", s, [s, a, b, j], [(s, a), (s, b), (a, j), (b, j)]);
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);

        Assert.AreEqual(JoinPolicyKind.WaitAny, PlanRuntimeHarness.NodePlanOf(graph, j).JoinPolicy,
            "WaitAny is never inferred, so it can only come from the helper");
    }

    [TestMethod]
    public async Task HelperLoopPolicy_IsUsedAtCompileAndRuntime()
    {
        var helper = new FreeModeProbeHelper
        {
            LoopPolicy = new LoopPolicyOptions(2, LoopPolicyKind.FixedCount),
        };
        var a = new FreeModeNode("a", helper) { Handler = (_, _) => "A" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        ProbeGraph.Wire(a, b);
        ProbeGraph.Wire(b, a);

        var spec = new GraphSpec("HelperLoop", a, [a, b], [(a, b), (b, a)]);
        var graph = PlanRuntimeHarness.Compile(spec, new CompilePlanOptions
        {
            RequestedMode = GraphMode.Cyclic,
            DefaultMaxLoopIterations = 1000,
        });
        var plan = PlanRuntimeHarness.PlanOf(graph);
        Assert.AreEqual(2, plan.Loops.Single().MaxIterations, "the helper's cap was applied at compile time");
        Assert.AreEqual(LoopPolicyKind.FixedCount, plan.Loops.Single().Policy);

        // 编译后改成 1：运行期必须重新问 helper，否则会按计划里的 2 跑两轮。
        helper.LoopPolicy = new LoopPolicyOptions(1, LoopPolicyKind.FixedCount);
        helper.LoopPolicyCalls = 0;
        var context = await PlanRuntimeHarness.RunAsync(graph, seed: "seed");

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual(1, a.Calls.Count, "the runtime helper policy stopped after one iteration");
        Assert.IsTrue(helper.LoopPolicyCalls > 0, "the runtime asked the helper again");
    }

    [TestMethod]
    public async Task ComponentHandler_Declines_SoTheHelperAnswers()
    {
        var helper = new FreeModeProbeHelper { JoinPolicy = JoinPolicyKind.WaitAllActive };
        var s = new ProbeNode("s");
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        var j = new FreeModeNode("j", helper);
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(s, b);
        ProbeGraph.Wire(a, j);
        ProbeGraph.Wire(b, j);

        var spec = new GraphSpec("DeclineToHelper", s, [s, a, b, j], [(s, a), (s, b), (a, j), (b, j)]);
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);

        Assert.AreEqual(JoinPolicyKind.WaitAllActive, PlanRuntimeHarness.NodePlanOf(graph, j).JoinPolicy);
    }

    [TestMethod]
    public async Task ComponentHandler_Wins_OverTheHelper()
    {
        var helper = new FreeModeProbeHelper { OnValidateEdge = (_, _, _, _) => Task.FromResult<bool?>(true) };
        var a = new ProbeNode("a", helper) { AccessGate = _ => false };
        var b = new ProbeNode("b");
        ProbeGraph.Wire(a, b);

        var graph = ProbeGraph.Compile(a);

        Assert.HasCount(1, GraphFixtures.CompiledNodes(graph).ToArray(),
            "the component's rejection won; the helper's allow did not resurrect the edge");
        Assert.AreEqual(0, helper.ValidateEdgeCalls, "the helper was never consulted");
    }

    [TestMethod]
    public async Task HelperObservation_IsDeliveredOnTheGeneralPath()
    {
        var helper = new FreeModeProbeHelper();
        var a = new FreeModeNode("a", helper) { Handler = (_, _) => "A" };
        var spec = new GraphSpec("HelperObservation", a, [a], []);
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        helper.ObservationCalls = 0;

        await PlanRuntimeHarness.RunAsync(graph, seed: "seed");

        Assert.IsTrue(helper.ObservationCalls > 0, "the helper observed the run's events");
    }

    [TestMethod]
    public async Task BaseHelperDefaults_DoNotChangeTheRun()
    {
        var helper = new FreeModeProbeHelper();
        var a = new FreeModeNode("a", helper) { Handler = (_, _) => "A" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        ProbeGraph.Wire(a, b);

        var spec = new GraphSpec("BaseDefaults", a, [a, b], [(a, b)]);
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = await PlanRuntimeHarness.RunAsync(graph, seed: "seed");

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual("B", context.Result);
    }
}
