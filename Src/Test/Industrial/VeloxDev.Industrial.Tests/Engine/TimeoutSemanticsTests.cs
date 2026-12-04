using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Industrial.Tests.Engine;

/// <summary>
/// Engine-level timeouts: one bound for the whole run and one for each node drive, with outcomes that keep a
/// timeout distinct from a host cancellation.
/// </summary>
[TestClass]
public sealed class TimeoutSemanticsTests
{
    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>A run timeout ends a hanging run as TimedOut, compensates what ran, and leaves the periodic checkpoint.</summary>
    [TestMethod]
    public async Task RunTimeout_EndsAHangingRun_AsTimedOut()
    {
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b");
        b.AsyncHandler = async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return "B";
        };
        ProbeGraph.Wire(a, b);

        var store = new InMemoryCheckpointStore();
        var compensated = new List<string>();
        var context = new RuntimeContext
        {
            RunTimeout = TimeSpan.FromMilliseconds(120),
            CheckpointStore = store,
            MaxRetainedLogs = 0,
            Compensation = new DelegateExecutionCompensation(item => compensated.Add(((ProbeNode)item.Node).Name)),
        };

        await RunWithin(ProbeGraph.Compile(a), context, TimeSpan.FromSeconds(5));

        Assert.AreEqual(RunOutcome.TimedOut, context.Outcome);
        Assert.AreEqual("Stopped", context.Status);
        Assert.HasCount(1, a.Calls);
        Assert.HasCount(1, b.Calls, "the hanging node was driven once and then cut off");
        CollectionAssert.Contains(compensated, "a");
        var checkpoint = await store.LoadAsync(CancellationToken.None);
        Assert.IsNotNull(checkpoint, "the node completed before the timeout is still durable");
    }

    /// <summary>A host cancellation is Cancelled, not TimedOut.</summary>
    [TestMethod]
    public async Task HostCancellation_StaysCancelled()
    {
        var node = new ProbeNode("a");
        node.AsyncHandler = async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return "A";
        };

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
        var context = new RuntimeContext { MaxRetainedLogs = 0 };

        await RunWithin(ProbeGraph.Compile(node), context, TimeSpan.FromSeconds(5), cancellation.Token);

        Assert.AreEqual(RunOutcome.Cancelled, context.Outcome);
        Assert.AreEqual("Stopped", context.Status);
    }

    /// <summary>A node timeout is a retryable failure: the policy gets its attempts, then the run fails.</summary>
    [TestMethod]
    public async Task NodeTimeout_IsRetried_ThenFails()
    {
        var a = new ProbeNode("a");
        a.AsyncHandler = async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return "A";
        };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        ProbeGraph.Wire(a, b);

        var errors = new List<ExecutionError>();
        var context = new RuntimeContext
        {
            NodeTimeout = TimeSpan.FromMilliseconds(60),
            RetryPolicy = new ExponentialBackoffRetry(maxAttempts: 2, baseDelayMs: 0),
            ErrorSink = new DelegateExecutionErrorSink(errors.Add),
            MaxRetainedLogs = 0,
        };

        await RunWithin(ProbeGraph.Compile(a), context, TimeSpan.FromSeconds(5));

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.HasCount(2, a.Calls, "each timeout gets a retry");
        Assert.IsEmpty(b.Calls, "nothing behind the timed-out node runs");
        Assert.IsTrue(errors.Any(error => error.Error is TimeoutException), "the sink sees the timeout");
    }

    /// <summary>Every fan-out branch is bounded independently; one timeout cannot strand its sibling.</summary>
    [TestMethod]
    public async Task FanOut_NodeTimeouts_BoundEachBranch()
    {
        var source = new ProbeNode("source") { Handler = (_, _) => "SRC" };
        var first = new ProbeNode("first");
        var second = new ProbeNode("second");
        foreach (var branch in new[] { first, second })
        {
            branch.AsyncHandler = async (_, ct) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return "branch";
            };
            ProbeGraph.Wire(source, branch);
        }

        var context = new RuntimeContext { NodeTimeout = TimeSpan.FromMilliseconds(60), MaxRetainedLogs = 0 };

        await RunWithin(ProbeGraph.Compile(source), context, TimeSpan.FromSeconds(5));

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.HasCount(1, first.Calls);
        Assert.HasCount(1, second.Calls);
    }

    /// <summary>The timeout capability is read through the optional interface, not a concrete context.</summary>
    [TestMethod]
    public async Task ACustomContext_GetsTimeoutSemantics()
    {
        var context = new CustomRuntimeContextTests.CapableContext();
        context.Inner.NodeTimeout = TimeSpan.FromMilliseconds(60);
        var node = new ProbeNode("a");
        node.AsyncHandler = async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return "A";
        };

        await RunWithin(ProbeGraph.Compile(node), context, TimeSpan.FromSeconds(5));

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.HasCount(1, node.Calls);
    }

    /// <summary>Negative bounds are configuration errors, not a silent immediate timeout.</summary>
    [TestMethod]
    public void NegativeTimeouts_AreRejected()
    {
        var context = new RuntimeContext();

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => context.RunTimeout = TimeSpan.FromMilliseconds(-1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => context.NodeTimeout = TimeSpan.FromMilliseconds(-1));
    }

    private static async Task RunWithin(
        CompiledGraph graph, IRuntimeContext context, TimeSpan budget, CancellationToken cancellationToken = default)
    {
        try
        {
            await new RuntimeEngine().RunAsync(graph, context, cancellationToken).WaitAsync(budget);
        }
        catch (TimeoutException)
        {
            Assert.Fail($"the run did not finish within {budget.TotalSeconds:F0}s");
        }
    }
}
