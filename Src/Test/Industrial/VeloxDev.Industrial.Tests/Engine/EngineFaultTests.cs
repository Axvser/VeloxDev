using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Industrial.Tests.Support;

namespace VeloxDev.Industrial.Tests.Engine;

/// <summary>
/// Failure behaviour under load: retries, compensation, cancellation storms, and sinks that fail while the run
/// is still going.
/// </summary>
[TestClass]
public sealed class EngineFaultTests
{
    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// One node that always throws gets exactly the retry policy's attempts; every earlier success is handed to
    /// compensation in reverse order and nothing downstream runs.
    /// </summary>
    [TestMethod]
    public async Task AThrowingNode_IsRetriedExactlyAndItsPredecessorsAreCompensated()
    {
        const int count = 50;
        const int failingIndex = 10;

        var (start, nodes) = BuildChain(count);
        nodes[failingIndex].Handler = (_, _) => throw new InvalidOperationException("industrial fault");

        var errors = new List<ExecutionError>();
        var compensated = new List<string>();
        var context = new RuntimeContext
        {
            MaxRetainedLogs = 0,
            RetryPolicy = new ExponentialBackoffRetry(maxAttempts: 3, baseDelayMs: 0),
            ErrorSink = new DelegateExecutionErrorSink(errors.Add),
            Compensation = new DelegateExecutionCompensation(item =>
                compensated.Add(((ProbeNode)item.Node).Name)),
        };

        await RunWithinBudget(ProbeGraph.Compile(start), context, MachineProfile.Budget(5_000));

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.AreEqual(3, nodes[failingIndex].Calls.Count, "the policy allows exactly three attempts");
        Assert.IsTrue(nodes.Skip(failingIndex + 1).All(node => node.Calls.Count == 0), "no node past the failure may run");
        Assert.IsTrue(nodes.Take(failingIndex).All(node => node.Calls.Count == 1), "every predecessor ran exactly once");

        Assert.IsTrue(errors.Count >= 2, $"the node failure and the engine's decision must reach the sink; got {errors.Count}");
        Assert.IsTrue(errors.Any(error => error.Node == nodes[failingIndex] && error.Message.Contains("industrial fault")));

        // 补偿按已驱动的节点逆序交回；失败节点本身也算「驱动过」，只是它没有产物。
        var expected = Enumerable.Range(0, failingIndex + 1).Reverse().Select(index => $"n{index}").ToArray();
        CollectionAssert.AreEqual(
            expected, compensated,
            $"compensation walks the driven prefix backwards; got [{string.Join(", ", compensated)}]");
    }

    /// <summary>
    /// Thirty-two runs blocked inside their first node are all cancelled by one token and every run ends — none
    /// is stranded on a thread or left running.
    /// </summary>
    [TestMethod]
    public async Task CancellationStorm_EndsEveryBlockedRun()
    {
        const int runs = 32;
        const int nodesPerRun = 200;

        var graphs = new List<CompiledGraph>(runs);
        for (var index = 0; index < runs; index++)
        {
            var (start, nodes) = BuildChain(nodesPerRun);
            foreach (var node in nodes)
            {
                node.AsyncHandler = async (_, cancellationToken) =>
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                    return "unreachable";
                };
            }

            graphs.Add(ProbeGraph.Compile(start));
        }

        using var cancellation = new CancellationTokenSource();
        var contexts = graphs.Select(_ => new RuntimeContext { MaxRetainedLogs = 0 }).ToArray();
        var tasks = graphs.Select((graph, index) =>
            new RuntimeEngine().RunAsync(graph, contexts[index], cancellation.Token)).ToArray();

        // 让每个 run 都真正进入第一个节点再取消；否则测到的是「还没开始就取消了」。
        await Task.Delay(50);
        cancellation.Cancel();

        var budget = MachineProfile.ParallelBudget(10_000, runs);
        try
        {
            await Task.WhenAll(tasks).WaitAsync(budget);
        }
        catch (TimeoutException)
        {
            Assert.Fail($"cancelled runs did not finish within {budget.TotalSeconds:F1} s; {MachineProfile.Current.Describe()}");
        }

        for (var index = 0; index < runs; index++)
        {
            Assert.AreEqual(RunOutcome.Cancelled, contexts[index].Outcome, $"run {index}");
            Assert.IsFalse(contexts[index].IsRunning, $"run {index} is still marked running");
        }

        TestContext.WriteLine($"cancelled {runs} blocked runs; {MachineProfile.Current.Describe()}");
    }

    /// <summary>
    /// A warning sink that throws on every call must not change the run's outcome; the sink failure is visible
    /// in the log instead of becoming the run's failure.
    /// </summary>
    [TestMethod]
    public async Task AThrowingSink_DuringAThousandNodeRun_DoesNotChangeTheOutcome()
    {
        const int count = 1_000;
        var (start, nodes) = BuildChain(count);

        // 每 100 个节点报一次 warning，让 sink 有 10 次被调用的机会。
        for (var index = 0; index < nodes.Count; index += 100)
        {
            nodes[index].AsyncHandler = async (context, _) =>
            {
                await ((IRuntimeContext)context).WarnAsync("industrial warning").ConfigureAwait(false);
                return "ok";
            };
        }

        var context = new RuntimeContext
        {
            ErrorSink = new DelegateExecutionErrorSink(_ => throw new InvalidOperationException("sink failed")),
        };

        await RunWithinBudget(ProbeGraph.Compile(start), context, MachineProfile.Budget(5_000));

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.IsTrue(context.Logs.Any(line => line.Contains("[ErrorSink]", StringComparison.Ordinal)));
    }

    /// <summary>
    /// A checkpoint store that throws on every save is a reporting failure, not a run failure: all nodes still
    /// execute and each failure is logged.
    /// </summary>
    [TestMethod]
    public async Task AThrowingCheckpointStore_DuringAThousandNodeRun_DoesNotStopTheRun()
    {
        const int count = 1_000;
        var (start, nodes) = BuildChain(count);
        var context = new RuntimeContext
        {
            CheckpointStore = new ThrowingCheckpointStore(),
        };

        await RunWithinBudget(ProbeGraph.Compile(start), context, MachineProfile.Budget(5_000));

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual(count, nodes.Sum(node => node.Calls.Count));
        Assert.IsTrue(
            context.Logs.Count(line => line.Contains("[Checkpoint]", StringComparison.Ordinal)) >= count,
            "every failed save must leave a line; a silent save failure is indistinguishable from a working one");
    }

    private static (ProbeNode Start, List<ProbeNode> Nodes) BuildChain(int count)
    {
        var nodes = new List<ProbeNode>(count);
        for (var index = 0; index < count; index++)
        {
            var node = new ProbeNode($"n{index}") { Handler = (_, _) => "ok" };
            nodes.Add(node);
        }

        for (var index = 0; index + 1 < count; index++)
        {
            ProbeGraph.Wire(nodes[index], nodes[index + 1]);
        }

        return (nodes[0], nodes);
    }

    private static async Task RunWithinBudget(CompiledGraph graph, RuntimeContext context, TimeSpan budget)
    {
        try
        {
            await new RuntimeEngine().RunAsync(graph, context, CancellationToken.None).WaitAsync(budget);
        }
        catch (TimeoutException)
        {
            Assert.Fail($"the run did not finish within {budget.TotalSeconds:F1} s; {MachineProfile.Current.Describe()}");
        }
    }

    private sealed class ThrowingCheckpointStore : IExecutionCheckpointStore
    {
        public Task SaveAsync(ExecutionCheckpoint checkpoint, CancellationToken cancellationToken)
            => throw new IOException("the disk is full");

        public Task<ExecutionCheckpoint?> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult<ExecutionCheckpoint?>(null);
    }
}
