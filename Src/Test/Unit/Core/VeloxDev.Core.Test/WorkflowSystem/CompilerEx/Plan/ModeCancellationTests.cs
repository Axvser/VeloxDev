using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 5: cancellation and timeouts. Cancelling stops further scheduling at the next boundary; a node timeout fails
/// the whole run; a run timeout maps to <see cref="RunOutcome.TimedOut"/>.
/// </summary>
[TestClass]
public class ModeCancellationTests
{
    private static (GraphSpec Spec, CompiledGraph Graph) Chain()
    {
        var s = new ProbeNode("s");
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(a, b);
        var spec = new GraphSpec("CancelChain", s, [s, a, b], [(s, a), (a, b)]);
        return (spec, PlanRuntimeHarness.Compile(spec, GraphMode.Dag));
    }

    [TestMethod]
    public async Task Dag_Cancellation_StopsSchedulingNewNodes()
    {
        var (spec, graph) = Chain();
        using var cts = new CancellationTokenSource();
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        PlanRuntimeHarness.Find(spec, "s").Handler = (_, _) => "S";
        a.Handler = (_, _) => { cts.Cancel(); return "A"; };
        b.Handler = (_, _) => "B";

        var context = new RuntimeContext();
        await PlanRuntimeHarness.RunAsync(graph, context: context, ct: cts.Token);

        Assert.AreEqual(RunOutcome.Cancelled, context.Outcome);
        Assert.AreEqual("Stopped", context.Status);
        Assert.HasCount(1, a.Calls);
        Assert.HasCount(0, b.Calls, "no new node is scheduled after the cancellation");
    }

    [TestMethod]
    public async Task CancelledRun_ReachesErrorSink_ButWritesNoErrorLog()
    {
        var (spec, graph) = Chain();
        using var cts = new CancellationTokenSource();
        var records = new List<ExecutionError>();
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");

        PlanRuntimeHarness.Find(spec, "s").Handler = (_, _) => "S";
        a.Handler = (_, _) => { cts.Cancel(); return "A"; };
        PlanRuntimeHarness.Find(spec, "b").Handler = (_, _) => "B";

        var context = new RuntimeContext
        {
            ErrorSink = new DelegateExecutionErrorSink(record => records.Add(record)),
        };
        await PlanRuntimeHarness.RunAsync(graph, context: context, ct: cts.Token);

        Assert.AreEqual(RunOutcome.Cancelled, context.Outcome);
        Assert.IsTrue(records.Count > 0, "a cancelled run is reported to the sink");
        Assert.IsFalse(context.SnapshotLogs().Any(line => line.Contains("[Error]")),
            "cancellation is not an error and must not add an error log line");
    }

    [TestMethod]
    public async Task NodeTimeout_InDag_FailsTheRun()
    {
        var (spec, graph) = Chain();
        var records = new List<ExecutionError>();
        var s = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "s");
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");

        s.Handler = (_, _) => "S";
        a.AsyncHandler = async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return "A";
        };

        var context = new RuntimeContext
        {
            NodeTimeout = TimeSpan.FromMilliseconds(50),
            ErrorSink = new DelegateExecutionErrorSink(record => records.Add(record)),
        };

        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.AreEqual("Stopped", context.Status);
        Assert.IsTrue(records.Any(record => record.Error is TimeoutException));
        _ = a;
    }

    [TestMethod]
    public async Task RunTimeout_ReturnsRunOutcomeTimedOut()
    {
        var (spec, graph) = Chain();
        var s = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "s");
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");

        s.Handler = (_, _) => "S";
        a.AsyncHandler = async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return "A";
        };

        var context = new RuntimeContext { RunTimeout = TimeSpan.FromMilliseconds(50) };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.TimedOut, context.Outcome);
        Assert.AreEqual("Stopped", context.Status);
    }

    [TestMethod]
    public async Task Token_Cancellation_StopsBetweenIterations()
    {
        var spec = GraphFixtures.TerminatingLoop();
        using var cts = new CancellationTokenSource();
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        a.Handler = (_, _) => "A";
        b.Handler = (_, _) => { if (b.Calls.Count == 1) cts.Cancel(); return "B"; };
        a.AccessGate = _ => true;
        b.AccessGate = _ => true;

        var graph = PlanRuntimeHarness.Compile(spec, new WorkflowCompileOptions { RequestedMode = GraphMode.Cyclic });
        var context = new RuntimeContext();
        await PlanRuntimeHarness.RunAsync(graph, context: context, ct: cts.Token);

        Assert.AreEqual(RunOutcome.Cancelled, context.Outcome);
        Assert.HasCount(1, a.Calls, "the next iteration is never started");
        Assert.HasCount(1, b.Calls);
    }
}
