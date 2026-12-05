using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx;

/// <summary>
/// What happens when a contract the <b>host</b> implements throws. The router and the redirect resolver decide where
/// the run goes, so their failure leaves no answer and ends it.
/// </summary>
[TestClass]
public class EngineHostContractFailureTests
{
    [TestMethod]
    public async Task ARouterThatThrows_EndsTheRun_InsteadOfLeavingItLookingRunning()
    {
        var router = new RouterNode("router") { CompileMode = RouterCompileMode.Dynamic, Selection = "A" };
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        router.RouteTable["A"] = [a];
        ProbeGraph.Wire(router, a);

        var graph = ProbeGraph.Compile(router);
        // 编译之后再设：编译期也会解析一次键（payload 为 null）。
        router.ResolveOverride = _ => throw new InvalidOperationException("router boom");

        var records = new List<ExecutionError>();
        var context = new RuntimeContext { ErrorSink = new DelegateExecutionErrorSink(records.Add) };

        await new RuntimeEngine().RunAsync(graph, context, CancellationToken.None);

        Assert.AreEqual("Stopped", context.Status,
            "a host contract that throws must not leave the session saying the run is still going");
        Assert.IsTrue(context.EndedWithError);
        Assert.AreEqual(-1, context.CurrentOrder);
        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.IsEmpty(a.Calls, "without a key there is no branch to drive");
        Assert.HasCount(1, records);
        Assert.AreEqual(ExecutionFailurePhase.Router, records[0].Phase);
        Assert.AreSame(router, records[0].Node);
    }

    [TestMethod]
    public async Task ARedirectResolutionThatThrows_EndsTheRun_InsteadOfLeavingItLookingRunning()
    {
        var a = new RedirectableNode("a") { ResolveThrows = new InvalidOperationException("resolve boom") };
        a.Handler = (ctx, _) => { ((IRuntimeContext)ctx).Error("boom"); return "A"; };

        var records = new List<ExecutionError>();
        var context = new RuntimeContext { ErrorSink = new DelegateExecutionErrorSink(records.Add) };

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(a), context, CancellationToken.None);

        Assert.AreEqual("Stopped", context.Status);
        Assert.IsTrue(context.EndedWithError);
        Assert.AreEqual(-1, context.CurrentOrder);
        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.HasCount(1, records);
        Assert.AreEqual(ExecutionFailurePhase.Redirect, records[0].Phase);
        Assert.AreSame(a, records[0].Node);
    }
}
