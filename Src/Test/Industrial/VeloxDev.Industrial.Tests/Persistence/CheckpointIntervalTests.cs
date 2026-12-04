using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Industrial.Tests.Support;

namespace VeloxDev.Industrial.Tests.Persistence;

/// <summary>
/// Checkpoint throttling: a full snapshot after every node is quadratic on a large graph. The interval cuts the
/// save count while keeping the re-drive window bounded, and the run still saves its final place.
/// </summary>
[TestClass]
public sealed class CheckpointIntervalTests
{
    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>An interval of ten saves ten times for one hundred nodes, not one hundred.</summary>
    [TestMethod]
    public async Task IntervalOfTen_SavesEveryTenCompletedNodes()
    {
        const int count = 100;
        var (start, nodes) = BuildChain(count);
        var store = new CountingStore();
        var context = new RuntimeContext { CheckpointStore = store, CheckpointInterval = 10, MaxRetainedLogs = 0 };

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(start), context, CancellationToken.None);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual(10, store.Saves, "one save per ten completed nodes; the final snapshot is not a duplicate");
        Assert.IsNotNull(store.Last);
        Assert.AreEqual(count, store.Last.Outputs.Count);
        Assert.AreEqual(count, nodes.Sum(node => node.Calls.Count));
    }

    /// <summary>
    /// A completed run whose final save fails still resumes from the last periodic checkpoint: only the tail
    /// after it is re-driven, which is exactly the bounded window the interval promises.
    /// </summary>
    [TestMethod]
    public async Task IntervalOfTen_AFailedFinalSave_LeavesOnlyTheTailToReDrive()
    {
        const int count = 95;
        const int interval = 10;
        var (start, nodes) = BuildChain(count);
        var store = new FailingAtCountStore(failWhenOutputs: count);
        var graph = ProbeGraph.Compile(start);

        var first = new RuntimeContext { CheckpointStore = store, CheckpointInterval = interval, MaxRetainedLogs = 0 };
        await new RuntimeEngine().RunAsync(graph, first, CancellationToken.None);

        Assert.AreEqual(RunOutcome.Completed, first.Outcome);
        Assert.IsTrue(store.FailedSaves >= 1, "the final snapshot is the one that fails");

        var checkpoint = await store.LoadAsync(CancellationToken.None);
        Assert.IsNotNull(checkpoint);
        Assert.AreEqual(90, checkpoint.Outputs.Count, "the last periodic save is the resume point");

        var resumed = new RuntimeContext { CheckpointStore = store, CheckpointInterval = interval, MaxRetainedLogs = 0 };
        await new RuntimeEngine().RunAsync(graph, resumed, CancellationToken.None, checkpoint);

        Assert.AreEqual(RunOutcome.Completed, resumed.Outcome);
        Assert.AreEqual(1, nodes[0].Calls.Count, "nodes before the periodic checkpoint are skipped");
        Assert.AreEqual(2, nodes[90].Calls.Count, "the first node after the checkpoint is re-driven");
        Assert.AreEqual(2, nodes[94].Calls.Count);
    }

    /// <summary>A completed run saves its last partial interval at the end, so the checkpoint reaches the last node.</summary>
    [TestMethod]
    public async Task IntervalOfTen_SavesTheTailAtCompletion()
    {
        const int count = 95;
        const int interval = 10;
        var (start, nodes) = BuildChain(count);
        var store = new CountingStore();
        var context = new RuntimeContext { CheckpointStore = store, CheckpointInterval = interval, MaxRetainedLogs = 0 };

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(start), context, CancellationToken.None);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual(10, store.Saves, "nine periodic saves plus the final tail");
        Assert.IsNotNull(store.Last);
        Assert.AreEqual(count, store.Last.Outputs.Count);
        Assert.AreEqual(count, nodes.Sum(node => node.Calls.Count));
    }

    /// <summary>The default interval of one still saves after every completed node.</summary>
    [TestMethod]
    public async Task IntervalOfOne_SavesEveryNode()
    {
        const int count = 20;
        var (start, nodes) = BuildChain(count);
        var store = new CountingStore();
        var context = new RuntimeContext { CheckpointStore = store, MaxRetainedLogs = 0 };

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(start), context, CancellationToken.None);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual(count, store.Saves);
        Assert.AreEqual(count, nodes.Sum(node => node.Calls.Count));
    }

    /// <summary>
    /// Throttling is the difference between a bounded and a quadratic checkpoint cost: on 1,500 nodes, saving
    /// every hundredth node is at least five times faster than saving every node, with fifteen writes instead of
    /// one thousand five hundred.
    /// </summary>
    [TestMethod]
    public async Task IntervalOfOneHundred_IsAtLeastFiveTimesFasterThanSavingEveryNode()
    {
        const int count = 1_500;
        const int interval = 100;

        var (everyStart, _) = BuildChain(count);
        var (throttledStart, _) = BuildChain(count);
        var everyGraph = ProbeGraph.Compile(everyStart);
        var throttledGraph = ProbeGraph.Compile(throttledStart);

        var everyStore = new CountingStore();
        var everyContext = new RuntimeContext { CheckpointStore = everyStore, CheckpointInterval = 1, MaxRetainedLogs = 0 };
        var every = await Measure.RunAsync(
            () => new RuntimeEngine().RunAsync(everyGraph, everyContext, CancellationToken.None));

        var throttledStore = new CountingStore();
        var throttledContext = new RuntimeContext
        {
            CheckpointStore = throttledStore,
            CheckpointInterval = interval,
            MaxRetainedLogs = 0,
        };
        var throttled = await Measure.RunAsync(
            () => new RuntimeEngine().RunAsync(throttledGraph, throttledContext, CancellationToken.None));

        Assert.AreEqual(count, everyStore.Saves);
        Assert.AreEqual(count / interval, throttledStore.Saves);
        Assert.IsTrue(
            every.Elapsed > throttled.Elapsed * 5,
            $"every-node {every.Elapsed.TotalMilliseconds:F0} ms vs throttled {throttled.Elapsed.TotalMilliseconds:F0} ms " +
            $"is not the expected 5× difference; {MachineProfile.Current.Describe()}");

        TestContext.WriteLine(
            $"checkpoint {count} nodes: every-node {every.Elapsed.TotalMilliseconds:F0} ms / {everyStore.Saves} writes, " +
            $"every-{interval} {throttled.Elapsed.TotalMilliseconds:F0} ms / {throttledStore.Saves} writes");
    }

    /// <summary>An interval below one is a configuration error, not a silent clamp.</summary>
    [TestMethod]
    public void AnIntervalBelowOne_IsRejected()
    {
        var context = new RuntimeContext();

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => context.CheckpointInterval = 0);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => context.CheckpointInterval = -1);
    }

    private static (ProbeNode Start, List<ProbeNode> Nodes) BuildChain(int count)
    {
        var nodes = new List<ProbeNode>(count);
        for (var index = 0; index < count; index++)
        {
            nodes.Add(new ProbeNode($"n{index}") { Handler = (_, _) => "ok" });
        }

        for (var index = 0; index + 1 < count; index++)
        {
            ProbeGraph.Wire(nodes[index], nodes[index + 1]);
        }

        return (nodes[0], nodes);
    }

    private class CountingStore : IExecutionCheckpointStore
    {
        public ExecutionCheckpoint? Last { get; protected set; }
        public int Saves { get; protected set; }

        public virtual Task SaveAsync(ExecutionCheckpoint checkpoint, CancellationToken cancellationToken)
        {
            Saves++;
            Last = checkpoint;
            return Task.CompletedTask;
        }

        public Task<ExecutionCheckpoint?> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult(Last);
    }

    private sealed class FailingAtCountStore : CountingStore
    {
        private readonly int _failWhenOutputs;

        public FailingAtCountStore(int failWhenOutputs) => _failWhenOutputs = failWhenOutputs;

        public int FailedSaves { get; private set; }

        public override Task SaveAsync(ExecutionCheckpoint checkpoint, CancellationToken cancellationToken)
        {
            if (checkpoint.Outputs.Count == _failWhenOutputs)
            {
                FailedSaves++;
                throw new IOException("the final checkpoint could not be written");
            }

            return base.SaveAsync(checkpoint, cancellationToken);
        }
    }
}
