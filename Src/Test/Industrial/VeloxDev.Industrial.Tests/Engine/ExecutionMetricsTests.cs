using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Industrial.Tests.Engine;

/// <summary>
/// The execution metrics collector: counts, timings and outcomes derived only from the observer seam.
/// </summary>
[TestClass]
public sealed class ExecutionMetricsTests
{
    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>A clean chain produces one run, one start per node, no failures, and a completed outcome.</summary>
    [TestMethod]
    public async Task AChain_CountsStartsSucceedsAndTheOutcome()
    {
        var (start, nodes) = BuildChain(3);
        var metrics = new ExecutionMetrics();
        var context = new RuntimeContext { MaxRetainedLogs = 0 };
        metrics.Attach(context);

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(start), context, CancellationToken.None);

        var snapshot = metrics.Snapshot();
        Assert.AreEqual(1L, snapshot.RunsStarted);
        Assert.AreEqual(1L, snapshot.RunsEnded);
        Assert.AreEqual(3L, snapshot.NodesStarted);
        Assert.AreEqual(3L, snapshot.NodesSucceeded);
        Assert.AreEqual(0L, snapshot.NodesFailed);
        Assert.AreEqual(0L, snapshot.NodesRetried);
        Assert.AreEqual(0L, snapshot.ActiveNodes);
        Assert.AreEqual(RunOutcome.Completed, snapshot.LastOutcome);
        Assert.AreEqual(1, snapshot.MaxAttempt);
        Assert.IsTrue(snapshot.AverageNodeElapsed >= TimeSpan.Zero);
        Assert.IsTrue(snapshot.MaxNodeElapsed >= snapshot.MinNodeElapsed);
        Assert.AreEqual(3, nodes.Sum(node => node.Calls.Count), "metrics must not change the run");
    }

    /// <summary>A failed drive that the retry policy accepts is counted as a failure, a retry, then a success.</summary>
    [TestMethod]
    public async Task ARetryThenSuccess_CountsTheFailureAndTheRetry()
    {
        var node = new ProbeNode("flaky");
        var tries = 0;
        node.Handler = (_, _) =>
        {
            if (++tries == 1) throw new InvalidOperationException("first");
            return "ok";
        };
        var metrics = new ExecutionMetrics();
        var context = new RuntimeContext
        {
            MaxRetainedLogs = 0,
            RetryPolicy = new ExponentialBackoffRetry(maxAttempts: 2, baseDelayMs: 0),
        };
        metrics.Attach(context);

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(node), context, CancellationToken.None);

        var snapshot = metrics.Snapshot();
        Assert.AreEqual(RunOutcome.Completed, snapshot.LastOutcome);
        Assert.AreEqual(2L, snapshot.NodesStarted);
        Assert.AreEqual(1L, snapshot.NodesFailed);
        Assert.AreEqual(1L, snapshot.NodesRetried);
        Assert.AreEqual(1L, snapshot.NodesSucceeded);
        Assert.AreEqual(1, snapshot.FailuresByPhase[ExecutionFailurePhase.Node]);
    }

    /// <summary>An unhandled failure ends the run as Failed and leaves a node-phase failure count.</summary>
    [TestMethod]
    public async Task AFailure_RecordsTheNodePhaseAndFailedOutcome()
    {
        var node = new ProbeNode("boom") { Handler = (_, _) => throw new InvalidOperationException("boom") };
        var metrics = new ExecutionMetrics();
        var context = new RuntimeContext { MaxRetainedLogs = 0 };
        metrics.Attach(context);

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(node), context, CancellationToken.None);

        var snapshot = metrics.Snapshot();
        Assert.AreEqual(RunOutcome.Failed, snapshot.LastOutcome);
        Assert.AreEqual(1L, snapshot.NodesFailed);
        Assert.AreEqual(0L, snapshot.ActiveNodes);
        Assert.AreEqual(1, snapshot.FailuresByPhase[ExecutionFailurePhase.Node]);
    }

    /// <summary>A fan-out reports each branch and drives the source plus both children.</summary>
    [TestMethod]
    public async Task AFanOut_CountsBranches()
    {
        var source = new ProbeNode("source") { Handler = (_, _) => "SRC" };
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        ProbeGraph.Wire(source, a);
        ProbeGraph.Wire(source, b);
        var metrics = new ExecutionMetrics();
        var context = new RuntimeContext { MaxRetainedLogs = 0 };
        metrics.Attach(context);

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(source), context, CancellationToken.None);

        var snapshot = metrics.Snapshot();
        Assert.AreEqual(2L, snapshot.BranchesStarted);
        Assert.AreEqual(3L, snapshot.NodesStarted);
        Assert.AreEqual(3L, snapshot.NodesSucceeded);
        Assert.AreEqual(0L, snapshot.ActiveNodes);
    }

    /// <summary>Taking snapshots while a run is appending never throws and never observes a torn count.</summary>
    [TestMethod]
    public async Task Snapshots_AreSafeWhileTheRunIsAppending()
    {
        var (start, nodes) = BuildChain(500);
        foreach (var node in nodes)
            node.AsyncHandler = async (context, cancellationToken) =>
            {
                await Task.Yield();
                return context.Input.Value;
            };

        var metrics = new ExecutionMetrics();
        var context = new RuntimeContext { MaxRetainedLogs = 0 };
        metrics.Attach(context);
        var run = new RuntimeEngine().RunAsync(ProbeGraph.Compile(start), context, CancellationToken.None);

        long lastStarted = 0;
        while (!run.IsCompleted)
        {
            var snapshot = metrics.Snapshot();
            Assert.IsTrue(snapshot.NodesStarted >= lastStarted, "counters must not go backwards");
            Assert.IsTrue(snapshot.ActiveNodes >= 0);
            lastStarted = snapshot.NodesStarted;
            await Task.Yield();
        }

        await run;
        var final = metrics.Snapshot();
        Assert.AreEqual(500L, final.NodesStarted);
        Assert.AreEqual(500L, final.NodesSucceeded);
        Assert.AreEqual(0L, final.ActiveNodes);
    }

    /// <summary>Detach removes the collector without changing the session's behavior.</summary>
    [TestMethod]
    public async Task Detach_StopsObservingAndLeavesTheRunAlone()
    {
        var metrics = new ExecutionMetrics();
        var context = new RuntimeContext { MaxRetainedLogs = 0 };
        metrics.Attach(context);
        metrics.Detach();

        Assert.IsNull(context.Observer, "detach must restore the session's observer slot");
        var (start, nodes) = BuildChain(2);
        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(start), context, CancellationToken.None);

        Assert.AreEqual(0L, metrics.Snapshot().RunsStarted);
        Assert.AreEqual(2, nodes.Sum(node => node.Calls.Count));
    }

    private static (ProbeNode Start, List<ProbeNode> Nodes) BuildChain(int count)
    {
        var nodes = new List<ProbeNode>(count);
        for (var index = 0; index < count; index++)
            nodes.Add(new ProbeNode($"n{index}") { Handler = (_, _) => "ok" });

        for (var index = 0; index + 1 < count; index++)
            ProbeGraph.Wire(nodes[index], nodes[index + 1]);

        return (nodes[0], nodes);
    }
}
