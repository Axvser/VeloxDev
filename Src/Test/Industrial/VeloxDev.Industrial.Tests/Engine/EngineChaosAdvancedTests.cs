using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Industrial.Tests.Support;

namespace VeloxDev.Industrial.Tests.Engine;

/// <summary>
/// Seeded mixed faults (throws, retries, a failing checkpoint store, fan-out) plus engine timeouts and
/// cancellation: every run has to terminate and keep the structural invariants.
/// </summary>
[TestClass]
public sealed class EngineChaosAdvancedTests
{
    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// Sixteen chains with seeded throws, a checkpoint store that fails every third save, retry and compensation:
    /// each run finishes, failures stop the chain at the fault, and compensation walks the driven prefix backwards.
    /// </summary>
    [TestMethod]
    public async Task SeededThrowsAndFlakyCheckpoints_TerminateEveryChain()
    {
        const int runs = 16;
        const int nodesPerRun = 60;
        const int seed = 20261204;

        var graphs = new List<(CompiledGraph Graph, List<ProbeNode> Nodes, int FirstFault, RuntimeContext Context, FlakyCheckpointStore Store, List<ExecutionError> Errors, List<string> Compensated)>();
        for (var runIndex = 0; runIndex < runs; runIndex++)
        {
            var random = new Random(seed + runIndex);
            var nodes = new List<ProbeNode>(nodesPerRun);
            var firstFault = -1;
            for (var nodeIndex = 0; nodeIndex < nodesPerRun; nodeIndex++)
            {
                var name = $"r{runIndex}n{nodeIndex}";
                var node = new ProbeNode(name);
                if (firstFault < 0 && random.Next(11) == 0)
                {
                    node.Handler = (_, _) => throw new InvalidOperationException($"chaos fault at {name}");
                    firstFault = nodeIndex;
                }
                else
                {
                    node.Handler = (_, _) => "ok";
                }

                nodes.Add(node);
            }

            for (var index = 0; index + 1 < nodes.Count; index++)
                ProbeGraph.Wire(nodes[index], nodes[index + 1]);

            var errors = new List<ExecutionError>();
            var compensated = new List<string>();
            var store = new FlakyCheckpointStore();
            var context = new RuntimeContext
            {
                RetryPolicy = new ExponentialBackoffRetry(maxAttempts: 2, baseDelayMs: 0),
                ErrorSink = new DelegateExecutionErrorSink(errors.Add),
                Compensation = new DelegateExecutionCompensation(item => compensated.Add(((ProbeNode)item.Node).Name)),
                CheckpointStore = store,
                CheckpointInterval = 5,
            };

            graphs.Add((ProbeGraph.Compile(nodes[0]), nodes, firstFault, context, store, errors, compensated));
        }

        var tasks = graphs.Select(item => new RuntimeEngine().RunAsync(item.Graph, item.Context, CancellationToken.None)).ToArray();
        try { await Task.WhenAll(tasks).WaitAsync(MachineProfile.ParallelBudget(15_000, runs)); }
        catch (TimeoutException) { Assert.Fail($"seeded chaos did not finish within budget; {MachineProfile.Current.Describe()}"); }

        for (var runIndex = 0; runIndex < runs; runIndex++)
        {
            var item = graphs[runIndex];
            Assert.IsTrue(item.Context.Outcome is RunOutcome.Completed or RunOutcome.Failed, $"run {runIndex} ended {item.Context.Outcome}");
            if (item.FirstFault < 0)
            {
                Assert.AreEqual(RunOutcome.Completed, item.Context.Outcome, $"clean run {runIndex}");
                Assert.IsTrue(item.Nodes.All(node => node.Calls.Count == 1), $"clean run {runIndex} drove every node once");
                continue;
            }

            Assert.AreEqual(RunOutcome.Failed, item.Context.Outcome, $"faulted run {runIndex}");
            Assert.AreEqual(2, item.Nodes[item.FirstFault].Calls.Count, "the retry policy allows two attempts");
            Assert.IsTrue(item.Nodes.Skip(item.FirstFault + 1).All(node => node.Calls.Count == 0), "no node behind the fault ran");
            Assert.IsTrue(item.Errors.Count > 0, "a failed run must report at least one error");
            Assert.IsTrue(item.Compensated.Count > 0, "a failed run must compensate its driven prefix");
            Assert.AreEqual(item.Nodes[item.FirstFault].Name, item.Compensated[0], "compensation starts at the failing node");
        }

        Assert.IsTrue(graphs.Any(item => item.Store.Failures > 0), "the flaky store never failed");
        Assert.IsTrue(graphs.Any(item => item.Context.Logs.Any(line => line.Contains("[Checkpoint]", StringComparison.Ordinal))),
            "a failed save must leave a visible log line");
        TestContext.WriteLine($"seeded {runs} runs × {nodesPerRun} nodes; store failures={graphs.Sum(item => item.Store.Failures)}");
    }

    /// <summary>
    /// A fan-out whose branches outlive the node timeout ends every branch at the deadline; cancellation through
    /// the host token still reads as Cancelled, not TimedOut.
    /// </summary>
    [TestMethod]
    public async Task NodeTimeoutAndHostCancellation_OnAFanOut_AreDistinctAndBounded()
    {
        const int branches = 32;
        var source = new ProbeNode("source") { Handler = (_, _) => "SRC" };
        var nodes = new List<ProbeNode>(branches) { source };
        for (var index = 0; index < branches; index++)
        {
            var branch = new ProbeNode($"b{index}")
            {
                AsyncHandler = async (_, cancellationToken) =>
                {
                    await Task.Delay(200, cancellationToken).ConfigureAwait(false);
                    return "late";
                },
            };
            ProbeGraph.Wire(source, branch);
            nodes.Add(branch);
        }

        var graph = ProbeGraph.Compile(source);
        var timedOut = new RuntimeContext { NodeTimeout = TimeSpan.FromMilliseconds(30), MaxRetainedLogs = 0 };
        var timeoutErrors = new List<ExecutionError>();
        timedOut.ErrorSink = new DelegateExecutionErrorSink(timeoutErrors.Add);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await new RuntimeEngine().RunAsync(graph, timedOut, CancellationToken.None)
            .WaitAsync(MachineProfile.Budget(10_000));
        clock.Stop();

        Assert.AreEqual(RunOutcome.Failed, timedOut.Outcome);
        Assert.IsTrue(clock.Elapsed < MachineProfile.Budget(10_000), $"the timeout run took {clock.Elapsed}");
        Assert.IsTrue(timeoutErrors.Any(error => error.Error is TimeoutException), "the sink must see the node timeout");
        Assert.IsTrue(nodes.Skip(1).Any(node => node.Calls.Count == 1), "the fan-out started");
        Assert.IsTrue(nodes.Skip(1).All(node => node.Calls.Count <= 1), "no branch may be driven twice");

        using var cancellation = new CancellationTokenSource();
        var cancelled = new RuntimeContext { MaxRetainedLogs = 0 };
        var run = new RuntimeEngine().RunAsync(graph, cancelled, cancellation.Token);
        await Task.Delay(30);
        cancellation.Cancel();
        await run.WaitAsync(MachineProfile.Budget(10_000));

        Assert.AreEqual(RunOutcome.Cancelled, cancelled.Outcome, "host cancellation is not a timeout");
    }

    private sealed class FlakyCheckpointStore : IExecutionCheckpointStore
    {
        private ExecutionCheckpoint? _last;
        private int _saves;

        public int Failures;

        public Task SaveAsync(ExecutionCheckpoint checkpoint, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _saves) % 3 == 0)
            {
                Interlocked.Increment(ref Failures);
                throw new IOException("the simulated store failed");
            }

            _last = checkpoint;
            return Task.CompletedTask;
        }

        public Task<ExecutionCheckpoint?> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult(_last);
    }
}
