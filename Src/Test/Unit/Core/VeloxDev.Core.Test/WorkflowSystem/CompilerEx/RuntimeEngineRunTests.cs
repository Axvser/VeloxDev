using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx;

/// <summary>
/// Runtime engine contract: drives nodes through the compiled plan; the engine owns downstream dispatch (never
/// triggers ReceiveCommand/BroadcastCommand). ReceiveAsync return values are threaded into the next node's input and
/// into the session Result; fan-out is "structurally parallel, executed in order + source payload restore";
/// multi-input joins expose every upstream output through <see cref="NodeInput"/>; terminal/error decide the final state.
/// </summary>
[TestClass]
public class RuntimeEngineRunTests
{
    [TestMethod]
    public async Task LinearChain_DrivesEachNodeOnceInOrder_DataFlowsThroughSession()
    {
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        var c = new ProbeNode("c") { Handler = (_, _) => "C" };
        ProbeGraph.Wire(a, b);
        ProbeGraph.Wire(b, c);
        var graph = ProbeGraph.Compile(a);

        var session = await ProbeGraph.RunAsync(graph);

        Assert.AreEqual("Completed", session.Status);
        Assert.AreEqual(1, session.Attempt, "no redirects happened");
        Assert.HasCount(1, a.Calls);
        Assert.HasCount(1, b.Calls);
        Assert.HasCount(1, c.Calls);

        // 数据链:每个节点收到的是上一个节点的返回值。
        Assert.IsNull(a.Calls[0].Input.Value, "first node receives the seed (null)");
        Assert.AreEqual("A", b.Calls[0].Input.Value, "B must receive A's output");
        Assert.AreEqual("B", c.Calls[0].Input.Value, "C must receive B's output");
        Assert.IsTrue(a.Calls[0].Compiled && b.Calls[0].Compiled && c.Calls[0].Compiled,
            "compiled driving passes an IRuntimeContext (IsCompilePhase == false)");
        Assert.AreEqual("C", session.Result, "session Result is the last node's output");

        // ReceiveAsync hands the same run session to every node.
        Assert.IsTrue(a.ReceivedContexts.Count == 1 && ReferenceEquals(a.ReceivedContexts[0], session));
    }

    [TestMethod]
    public async Task DynamicRouter_AtRuntimeSelectsBranchByResolvedKey_OtherBranchNotDriven()
    {
        var router = new RouterNode("router") { CompileMode = RouterCompileMode.Dynamic };
        var a = new ProbeNode("a") { Handler = (_, _) => "A-run" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B-run" };
        router.RouteTable["A"] = [a];
        router.RouteTable["B"] = [b];
        ProbeGraph.Wire(router, a);
        ProbeGraph.Wire(router, b);

        // 编译期不可判(动态,payload=null);运行期把选中键改为 B。
        router.Selection = "B";
        var graph = ProbeGraph.Compile(router);

        var session = await ProbeGraph.RunAsync(graph);

        Assert.AreEqual("Completed", session.Status);
        Assert.AreEqual("B", session.BranchKey, "runtime route key should be recorded on the session");
        Assert.IsEmpty(a.Calls, "unselected branch A must not be driven");
        Assert.HasCount(1, b.Calls, "selected branch B must run");
    }

    [TestMethod]
    public async Task FanOutParallel_RestoresSourcePayload_BeforeEachBranch()
    {
        var p = new ProbeNode("p") { Handler = (_, _) => "SRC" };
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        ProbeGraph.Wire(p, a);
        ProbeGraph.Wire(p, b);
        var graph = ProbeGraph.Compile(p);

        var session = await ProbeGraph.RunAsync(graph);

        Assert.AreEqual("Completed", session.Status);
        Assert.HasCount(1, p.Calls);
        Assert.HasCount(1, a.Calls);
        Assert.HasCount(1, b.Calls);

        // 两条分支都必须读到同一个源负载,而不是前一条分支的输出。
        Assert.AreEqual("SRC", a.Calls[0].Input.Value, "first branch receives the fan-out source payload");
        Assert.AreEqual("SRC", b.Calls[0].Input.Value, "second branch must NOT see the first branch's output");
    }

    [TestMethod]
    public async Task JoinWithTwoUpstreams_ReceivesNodeInputKeyedBySourceNode()
    {
        object? joinPayload = "unset";
        var p = new ProbeNode("p") { Handler = (_, _) => "SRC" };
        var a = new ProbeNode("a") { Handler = (_, _) => "AV" };
        var b = new ProbeNode("b") { Handler = (_, _) => "BV" };
        var join = new ProbeNode("join")
        {
            Handler = (ctx, _) =>
            {
                joinPayload = ctx.Input;
                return ctx.Input;
            },
        };
        ProbeGraph.Wire(p, a);
        ProbeGraph.Wire(p, b);
        ProbeGraph.Wire(a, join);
        ProbeGraph.Wire(b, join);
        var graph = ProbeGraph.Compile(p);

        var session = await ProbeGraph.RunAsync(graph);

        Assert.AreEqual("Completed", session.Status);
        var input = Assert.IsInstanceOfType<NodeInput>(joinPayload, "join node should receive the join shape");
        Assert.AreEqual(2, input.Count);
        Assert.IsTrue(input.TryGetNode(a, out var va) && Equals(va, "AV"), "input must carry upstream A's output");
        Assert.IsTrue(input.TryGetNode(b, out var vb) && Equals(vb, "BV"), "input must carry upstream B's output");
    }

    [TestMethod]
    public async Task TerminalBranch_NoDownstream_EndsRunAsCompleted()
    {
        var router = new RouterNode("router") { CompileMode = RouterCompileMode.Dynamic, Selection = "stop" };
        router.RouteTable["stop"] = []; // 有路由键但没有下游 → terminal
        var graph = ProbeGraph.Compile(router);

        var session = await ProbeGraph.RunAsync(graph);

        Assert.AreEqual("Completed", session.Status, "a terminal branch ends the flow normally");
        Assert.AreEqual(1, session.Attempt);
    }

    /// <summary>
    /// An uncaught exception is the same level as <c>Error</c>: the line is written and, with nobody to redirect
    /// through, the flow ends at that node.
    /// </summary>
    [TestMethod]
    public async Task ANodeThatThrows_WithoutARedirectAnswer_EndsTheFlowWithStatusMinusOne()
    {
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b")
        {
            Handler = (_, _) => throw new InvalidOperationException("boom"),
        };
        ProbeGraph.Wire(a, b);
        var graph = ProbeGraph.Compile(a);

        var session = await ProbeGraph.RunAsync(graph);

        Assert.IsTrue(session.EndedWithError, "an error-level failure with no ResolveRedirect answer must end the run");
        Assert.AreEqual("Stopped", session.Status);
        Assert.AreEqual(-1, session.CurrentOrder, "status code should drop to -1 (absolute stop)");
        Assert.HasCount(1, a.Calls);
        Assert.HasCount(1, b.Calls, "the failing node itself is driven once");
        Assert.IsTrue(session.Logs.Any(l => l.Contains("[Error]", StringComparison.Ordinal) && l.Contains("boom")),
            "the error must be surfaced on the session log");
        Assert.AreEqual(RunOutcome.Failed, session.Outcome);
    }
}
