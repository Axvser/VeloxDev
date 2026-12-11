using System.Linq;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx;

/// <summary>
/// Reverse compilation (CompileRole.Terminal): given a target node, compiles only its ancestor cone (walking
/// Sources backward over valid edges) and runs it from the cone's own entry frontier — no start node required.
/// Consistent with forward semantics: routers on the cone keep real branch selection and only the branch leading to
/// the target is in the plan; if the router selects a sibling branch at runtime, the target is not driven and the
/// flow ends there (targetReached = false) — no value is fabricated.
/// </summary>
[TestClass]
public class CompileToReverseTests
{
    private static CompiledGraph CompileTerminal(ProbeNodeBase target)
        => ((IPlanCompiler)new CompilerViewModel()).CompileAsync(
            new CompilePlanRequest(target, CompileRole.Terminal, new WorkflowCompileOptions()))
            .GetAwaiter()
            .GetResult();

    private static CompiledGraph CompileRoot(ProbeNodeBase start)
        => ((IPlanCompiler)new CompilerViewModel()).CompileAsync(
            new CompilePlanRequest(start, CompileRole.Root, new WorkflowCompileOptions()))
            .GetAwaiter()
            .GetResult();

    [TestMethod]
    public async Task LinearChain_TargetMidCone_CompilesFromOwnEntry_MatchesForwardRun()
    {
        var s = new ProbeNode("s") { Handler = (_, _) => "S" };
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(a, b);

        var reverse = CompileTerminal(b);
        var reverseSession = await ProbeGraph.RunAsync(reverse, target: b);

        // 锥 {s,a,b} 的入口 = s → 编译产物与从 s 正向跑完全一致。
        var forward = CompileRoot(s);
        var forwardSession = await ProbeGraph.RunAsync(forward, target: b);

        Assert.AreEqual("Completed", reverseSession.Status);
        Assert.IsTrue(reverseSession.TargetReached, "linear target must be reached");
        Assert.AreEqual("B", reverseSession.Result, "reverse run must end with the target's own output");
        Assert.AreEqual("B", forwardSession.Result, "must equal the forward run's result for the same node");
        CollectionAssert.AreEqual(
            forward.Plan!.Nodes.ToArray(),
            reverse.Plan!.Nodes.ToArray(),
            "the cone's plan is the forward plan for the same nodes");
    }

    [TestMethod]
    public async Task RouterOnConePath_SelectedBranchMatchesTarget_ReachesAndReturnsResult()
    {
        // 动态 Router,选中 A(目标所在支)→ 反向锥只包含通往目标的支。
        var router = new RouterNode("router") { CompileMode = RouterCompileMode.Dynamic, Selection = "A" };
        var a1 = new ProbeNode("a1") { Handler = (_, _) => "a1" };
        var target = new ProbeNode("target") { Handler = (_, _) => "A-result" };
        var b1 = new ProbeNode("b1") { Handler = (_, _) => "b1" };
        router.RouteTable["A"] = [a1];
        router.RouteTable["B"] = [b1];
        ProbeGraph.Wire(router, a1);
        ProbeGraph.Wire(router, b1);
        ProbeGraph.Wire(a1, target);

        var graph = CompileTerminal(target);
        var session = await ProbeGraph.RunAsync(graph, target: target);

        Assert.AreEqual("Completed", session.Status);
        Assert.IsTrue(session.TargetReached, "selecting the target's branch must reach the target");
        Assert.AreEqual("A-result", session.Result);
        Assert.IsEmpty(b1.Calls, "sibling branch B must not run");
        Assert.IsFalse(graph.Plan!.Nodes.Any(n => ReferenceEquals(n, b1)),
            "the sibling branch is outside the ancestor cone and absent from the plan");
        Assert.HasCount(1, router.Calls);
        Assert.HasCount(1, a1.Calls);
        Assert.HasCount(1, target.Calls);
    }

    [TestMethod]
    public async Task RouterOnConePath_SelectedSiblingBranch_TargetNotReached_FlowEndsWithoutValue()
    {
        // 动态 Router 选中 B,目标在 A 支 → 与正向一致:目标的分支未被选中,目标不执行、流程结束,不给假想值。
        var router = new RouterNode("router") { CompileMode = RouterCompileMode.Dynamic, Selection = "B" };
        var a1 = new ProbeNode("a1") { Handler = (_, _) => "a1" };
        var target = new ProbeNode("target") { Handler = (_, _) => "A-result" };
        var b1 = new ProbeNode("b1") { Handler = (_, _) => "b1" };
        router.RouteTable["A"] = [a1];
        router.RouteTable["B"] = [b1];
        ProbeGraph.Wire(router, a1);
        ProbeGraph.Wire(router, b1);
        ProbeGraph.Wire(a1, target);

        var graph = CompileTerminal(target);
        var session = await ProbeGraph.RunAsync(graph, target: target);

        Assert.AreEqual("Completed", session.Status, "the run itself completes (ends) normally");
        Assert.IsFalse(session.TargetReached, "the target's branch was not selected → target must NOT be reached");
        Assert.IsEmpty(target.Calls, "the target must not be driven");
        Assert.IsEmpty(a1.Calls, "the target's branch head must not be driven");
        Assert.IsNull(session.Result, "no value may be fabricated when the target is unreached");
        Assert.HasCount(1, router.Calls, "the router itself is still driven before its decision");
    }

    [TestMethod]
    public async Task FanOutJoin_TargetAfterJoin_CompilesConeFunnel_NodeInputAtJoin()
    {
        object? joinPayload = "unset";
        var p = new ProbeNode("p") { Handler = (_, _) => "SRC" };
        var a = new ProbeNode("a") { Handler = (_, _) => "AV" };
        var b = new ProbeNode("b") { Handler = (_, _) => "BV" };
        var join = new ProbeNode("join")
        {
            Handler = (ctx, _) => { joinPayload = ctx.Input; return "J"; },
        };
        var target = new ProbeNode("target") { Handler = (_, _) => "T" };
        ProbeGraph.Wire(p, a);
        ProbeGraph.Wire(p, b);
        ProbeGraph.Wire(a, join);
        ProbeGraph.Wire(b, join);
        ProbeGraph.Wire(join, target);

        var graph = CompileTerminal(target);
        var session = await ProbeGraph.RunAsync(graph, target: target);

        Assert.AreEqual("Completed", session.Status);
        Assert.IsTrue(session.TargetReached, "target after the funnel join must be reached");
        Assert.AreEqual("T", session.Result);
        var joinInput = Assert.IsInstanceOfType<NodeInput>(joinPayload);
        Assert.IsTrue(joinInput.TryGetNode(a, out var va) && Equals(va, "AV"), "join aggregates branch a");
        Assert.IsTrue(joinInput.TryGetNode(b, out var vb) && Equals(vb, "BV"), "join aggregates branch b");
        // 两条平行分支读到的都是同一个源负载(扇出语义在锥内保留)。
        Assert.AreEqual("SRC", a.Calls[0].Input.Value);
        Assert.AreEqual("SRC", b.Calls[0].Input.Value);
    }

    [TestMethod]
    public async Task TwoIndependentSources_FunnelingIntoTarget_CompilesFanOutBranchesPlusTargetJoin()
    {
        object? targetPayload = "unset";
        var e1 = new ProbeNode("e1") { Handler = (_, _) => "E1" };
        var e2 = new ProbeNode("e2") { Handler = (_, _) => "E2" };
        var target = new ProbeNode("target")
        {
            Handler = (ctx, _) => { targetPayload = ctx.Input; return "N"; },
        };
        ProbeGraph.Wire(e1, target);
        ProbeGraph.Wire(e2, target);

        var graph = CompileTerminal(target);
        var session = await ProbeGraph.RunAsync(graph, target: target);

        Assert.AreEqual("Completed", session.Status);
        Assert.IsTrue(session.TargetReached, "two-source funnel must reach the target");
        Assert.AreEqual("N", session.Result);
        var targetInput = Assert.IsInstanceOfType<NodeInput>(targetPayload);
        Assert.IsTrue(targetInput.TryGetNode(e1, out var v1) && Equals(v1, "E1"), "target sees source e1 output");
        Assert.IsTrue(targetInput.TryGetNode(e2, out var v2) && Equals(v2, "E2"), "target sees source e2 output");

        Assert.IsTrue(graph.TryGetNodePlan(target, out var plan), "the funnel target has a join plan entry");
        Assert.HasCount(2, plan!.InputNodes);
    }

    [TestMethod]
    public void NoStartNodeProvided_EntryFrontierIsDerivedFromTheCone()
    {
        // 目标没有任何输入 → 锥 = {target},入口 = target 自己,一样能跑。
        var leaf = new ProbeNode("leaf") { Handler = (_, _) => "leaf" };

        var graph = CompileTerminal(leaf);
        var session = ProbeGraph.RunAsync(graph, target: leaf).GetAwaiter().GetResult();

        Assert.AreEqual("Completed", session.Status);
        Assert.IsTrue(session.TargetReached, "an entry-less leaf is trivially reached");
        Assert.AreEqual("leaf", session.Result);
        Assert.HasCount(1, leaf.Calls);
    }

    [TestMethod]
    public async Task MultiLevelFanIn_IsRepresentableAsADagPlan()
    {
        // E1,E2 先汇到 J,J 再与 E3 汇到 target —— 两层漏斗。计划是一般 DAG,可以表达。
        var e1 = new ProbeNode("e1") { Handler = (_, _) => "E1" };
        var e2 = new ProbeNode("e2") { Handler = (_, _) => "E2" };
        var e3 = new ProbeNode("e3") { Handler = (_, _) => "E3" };
        var j = new ProbeNode("j") { Handler = (_, _) => "J" };
        var target = new ProbeNode("target") { Handler = (_, _) => "T" };
        ProbeGraph.Wire(e1, j);
        ProbeGraph.Wire(e2, j);
        ProbeGraph.Wire(j, target);
        ProbeGraph.Wire(e3, target);

        var graph = CompileTerminal(target);
        var session = await ProbeGraph.RunAsync(graph, target: target);

        Assert.AreEqual("Completed", session.Status);
        Assert.IsTrue(session.TargetReached, "a multi-level fan-in is an ordinary DAG plan");
        Assert.AreEqual("T", session.Result);
    }
}
