using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Industrial.Tests.Support;

namespace VeloxDev.Industrial.Tests.Engine;

/// <summary>
/// Deterministic chaos: seeded faults across many independent runs, and cancellation of a wide fan-out.
/// </summary>
/// <remarks>
/// The seed is fixed, so a failure is reproducible; the assertions stay structural (every run ends, every failed
/// run reports, no node behind the first fault is driven) rather than asserting an exact random distribution.
/// </remarks>
[TestClass]
public sealed class EngineChaosTests
{
    private const int ChaosSeed = 20261204;
    private const int ChaosRuns = 24;
    private const int ChaosNodes = 100;
    private const int FaultProbabilityDenominator = 13;

    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// Seeded faults across 24 concurrent chains: every run terminates, every failed run has a record, and no
    /// node behind the first fault is driven.
    /// </summary>
    [TestMethod]
    public async Task SeededFaults_TerminateEveryRun_AndReportEveryFailure()
    {
        var random = new Random(ChaosSeed);
        var runs = new List<ChaosRun>(ChaosRuns);

        for (var runIndex = 0; runIndex < ChaosRuns; runIndex++)
        {
            var nodes = new List<ProbeNode>(ChaosNodes);
            var firstFault = -1;
            // 偶数 run 保持干净，确保「全部完成」那半条路径也有覆盖；奇数 run 才注入。
            var mayFault = runIndex % 2 == 1;

            for (var nodeIndex = 0; nodeIndex < ChaosNodes; nodeIndex++)
            {
                var name = $"r{runIndex}n{nodeIndex}";
                var node = new ProbeNode(name);
                if (mayFault && firstFault < 0 && random.Next(FaultProbabilityDenominator) == 0)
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
            {
                ProbeGraph.Wire(nodes[index], nodes[index + 1]);
            }

            var errors = new List<ExecutionError>();
            var compensated = new List<string>();
            var context = new RuntimeContext
            {
                MaxRetainedLogs = 0,
                RetryPolicy = new ExponentialBackoffRetry(maxAttempts: 2, baseDelayMs: 0),
                ErrorSink = new DelegateExecutionErrorSink(errors.Add),
                Compensation = new DelegateExecutionCompensation(item =>
                    compensated.Add(((ProbeNode)item.Node).Name)),
            };

            runs.Add(new ChaosRun(
                ProbeGraph.Compile(nodes[0]), nodes, firstFault, context, errors, compensated));
        }

        var tasks = runs.Select(run =>
            new RuntimeEngine().RunAsync(run.Graph, run.Context, CancellationToken.None)).ToArray();
        var budget = MachineProfile.ParallelBudget(15_000, runs.Count);
        try
        {
            await Task.WhenAll(tasks).WaitAsync(budget);
        }
        catch (TimeoutException)
        {
            Assert.Fail($"seeded chaos did not finish within {budget.TotalSeconds:F1} s; {MachineProfile.Current.Describe()}");
        }

        var failed = 0;
        foreach (var run in runs)
        {
            Assert.IsTrue(
                run.Context.Outcome is RunOutcome.Completed or RunOutcome.Failed,
                $"a seeded run ended with {run.Context.Outcome}; it must complete or fail, never hang");

            if (run.FirstFault < 0)
            {
                Assert.AreEqual(RunOutcome.Completed, run.Context.Outcome, "a chain with no fault must complete");
                Assert.IsTrue(run.Nodes.All(node => node.Calls.Count == 1), "every node in a clean chain runs once");
                continue;
            }

            failed++;
            Assert.AreEqual(RunOutcome.Failed, run.Context.Outcome, "a chain with a fault must fail");
            Assert.IsTrue(run.Errors.Count > 0, "a failed run must hand at least one record to the sink");
            Assert.IsTrue(run.Compensated.Count > 0, "a failed run must hand its driven nodes to compensation");
            Assert.AreEqual(
                run.Nodes[run.FirstFault].Name, run.Compensated[0],
                "compensation starts with the node that failed (most recent first)");
            Assert.AreEqual(
                2, run.Nodes[run.FirstFault].Calls.Count,
                "the retry policy allows exactly two attempts at the first fault");
            Assert.IsTrue(
                run.Nodes.Skip(run.FirstFault + 1).All(node => node.Calls.Count == 0),
                "nothing behind the first fault may be driven");
        }

        Assert.IsTrue(failed > 0, "the seed exercised no failing chain");
        Assert.IsTrue(runs.Count - failed > 0, "the seed exercised no clean chain");
        TestContext.WriteLine(
            $"seeded {ChaosSeed}: {runs.Count} runs, {failed} failed, {runs.Count - failed} clean; " +
            $"{MachineProfile.Current.Describe()}");
    }

    /// <summary>
    /// Cancelling a 512-branch fan-out ends every blocked branch and leaves the session stopped.
    /// </summary>
    [TestMethod]
    public async Task CancellingAWideFanOut_EndsEveryBranch()
    {
        const int branches = 512;
        var source = new ProbeNode("source") { Handler = (_, _) => "SRC" };
        var nodes = new List<ProbeNode>(branches) { source };

        for (var index = 0; index < branches; index++)
        {
            var branch = new ProbeNode($"b{index}");
            branch.AsyncHandler = async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                return "unreachable";
            };
            ProbeGraph.Wire(source, branch);
            nodes.Add(branch);
        }

        var graph = ProbeGraph.Compile(source);
        using var cancellation = new CancellationTokenSource();
        var context = new RuntimeContext { MaxRetainedLogs = 0 };
        var run = new RuntimeEngine().RunAsync(graph, context, cancellation.Token);

        await Task.Delay(50);
        cancellation.Cancel();

        var budget = MachineProfile.Budget(5_000);
        try
        {
            await run.WaitAsync(budget);
        }
        catch (TimeoutException)
        {
            Assert.Fail($"cancelling the fan-out did not finish within {budget.TotalSeconds:F1} s; {MachineProfile.Current.Describe()}");
        }

        Assert.AreEqual(RunOutcome.Cancelled, context.Outcome);
        Assert.IsFalse(context.IsRunning, "a cancelled run must not stay marked running");
        TestContext.WriteLine($"cancelled a {branches}-branch fan-out; {MachineProfile.Current.Describe()}");
    }

    private sealed record ChaosRun(
        CompiledGraph Graph,
        List<ProbeNode> Nodes,
        int FirstFault,
        RuntimeContext Context,
        List<ExecutionError> Errors,
        List<string> Compensated);
}
