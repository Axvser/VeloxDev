using System.Diagnostics;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Industrial.Tests.Support;

namespace VeloxDev.Industrial.Tests.Engine;

/// <summary>
/// Ceiling-scale runs: a six-figure chain, a four-thousand-branch fan-out and a hundred-plus concurrent sessions.
/// </summary>
/// <remarks>
/// These are tripwires for the shapes that turn a linear implementation quadratic or recursive. They run in the
/// serial industrial assembly; the concurrency is inside the engine, not between tests.
/// </remarks>
[TestClass]
public sealed class EngineCeilingTests
{
    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// A 100,000-node linear chain compiles and runs exactly once per node inside the calibrated budget.
    /// </summary>
    [TestMethod]
    public async Task LinearChain_OfOneHundredThousandNodes_RunsOnceWithinBudget()
    {
        const int count = 100_000;
        var (start, nodes) = BuildChain(count);

        var compileClock = Stopwatch.StartNew();
        var graph = ProbeGraph.Compile(start);
        compileClock.Stop();
        // 编译是分配/GC 密集型，不随 MachineProfile 的整数校准缩放，且在同一进程内波动明显；
        // speed-factor 下限 0.5 会把 nominal 压成一半。nominal 取 12_000（下限机 6s），只给编译留余量，
        // 运行预算仍按 ALU 校准。
        Assert.IsTrue(
            compileClock.Elapsed < MachineProfile.Budget(12_000),
            $"compiling {count} nodes took {compileClock.Elapsed.TotalMilliseconds:F0} ms; {MachineProfile.Current.Describe()}");

        var context = new RuntimeContext { MaxRetainedLogs = 0 };
        var budget = MachineProfile.Budget(4_000);
        var runClock = Stopwatch.StartNew();
        await RunWithinBudget(graph, context, budget);
        runClock.Stop();

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual(count, nodes.Sum(node => node.Calls.Count), "each node is driven exactly once");
        Assert.IsTrue(nodes.All(node => node.Calls.Count == 1), "no node may be driven twice in a linear chain");

        TestContext.WriteLine(
            $"{count} nodes: compile {compileClock.Elapsed.TotalMilliseconds:F0} ms, " +
            $"run {runClock.Elapsed.TotalMilliseconds:F0} ms, " +
            $"{count / Math.Max(0.001, runClock.Elapsed.TotalSeconds):F0} nodes/s; {MachineProfile.Current.Describe()}");
    }

    /// <summary>
    /// A 4,096-branch fan-out drives every branch once and never exceeds a cap of 64 in flight.
    /// </summary>
    [TestMethod]
    public async Task FanOut_Of4096Branches_HonorsACapOf64()
    {
        const int branches = 4_096;
        const int cap = 64;

        var source = new ProbeNode("source") { Handler = (_, _) => "SRC" };
        var nodes = new List<ProbeNode>(branches) { source };
        var inFlight = 0;
        var maxInFlight = 0;

        for (var index = 0; index < branches; index++)
        {
            var branch = new ProbeNode($"b{index}");
            branch.AsyncHandler = async (context, cancellationToken) =>
            {
                var current = Interlocked.Increment(ref inFlight);
                UpdateMax(ref maxInFlight, current);
                try
                {
                    await Task.Delay(1, cancellationToken).ConfigureAwait(false);
                    return context.Input.Value;
                }
                finally
                {
                    Interlocked.Decrement(ref inFlight);
                }
            };
            ProbeGraph.Wire(source, branch);
            nodes.Add(branch);
        }

        var graph = ProbeGraph.Compile(source);
        Assert.IsTrue(
            graph.Plan is { Nodes.Count: > 1 },
            "a source with 4,096 targets must compile into a plan with all branches");

        var context = new RuntimeContext { MaxParallelBranches = cap, MaxRetainedLogs = 0 };
        await RunWithinBudget(graph, context, MachineProfile.Budget(5_000));

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(branches, nodes.Skip(1).Where(node => node.Calls.Count == 1));
        Assert.IsTrue(maxInFlight <= cap, $"the cap is {cap} but {maxInFlight} branches were in flight");
        Assert.IsTrue(maxInFlight >= 2, $"the fan-out did not overlap at all (max in flight {maxInFlight})");

        TestContext.WriteLine($"fan-out {branches}, cap {cap}, observed max in flight {maxInFlight}");
    }

    /// <summary>
    /// One hundred and twenty-eight independent runs complete concurrently without cross-talk.
    /// </summary>
    [TestMethod]
    public async Task OneHundredTwentyEightConcurrentRuns_AllComplete()
    {
        const int runs = 128;
        const int nodesPerRun = 50;

        var graphs = new List<(CompiledGraph Graph, List<ProbeNode> Nodes)>(runs);
        for (var index = 0; index < runs; index++)
        {
            var (start, nodes) = BuildChain(nodesPerRun);
            graphs.Add((ProbeGraph.Compile(start), nodes));
        }

        var contexts = graphs.Select(_ => new RuntimeContext { MaxRetainedLogs = 0 }).ToArray();
        var tasks = graphs.Select((pair, index) =>
            new RuntimeEngine().RunAsync(pair.Graph, contexts[index], CancellationToken.None)).ToArray();

        var budget = MachineProfile.ParallelBudget(10_000, runs);
        try
        {
            await Task.WhenAll(tasks).WaitAsync(budget);
        }
        catch (TimeoutException)
        {
            Assert.Fail($"128 concurrent runs did not finish within {budget.TotalSeconds:F1} s; {MachineProfile.Current.Describe()}");
        }

        for (var index = 0; index < runs; index++)
        {
            Assert.AreEqual(RunOutcome.Completed, contexts[index].Outcome, $"run {index}");
            Assert.AreEqual(nodesPerRun, graphs[index].Nodes.Sum(node => node.Calls.Count), $"run {index} drove every node once");
        }

        TestContext.WriteLine($"128 independent runs × {nodesPerRun} nodes finished; {MachineProfile.Current.Describe()}");
    }

    /// <summary>
    /// Registering 100,000 distinct outputs must stay linear: the completed list may not be scanned per node.
    /// </summary>
    [TestMethod]
    public void RegisteringOneHundredThousandDistinctOutputs_StaysLinear()
    {
        const int count = 100_000;
        var context = new RuntimeContext { MaxRetainedLogs = 0 };
        var nodes = new List<ProbeNode>(count);
        for (var index = 0; index < count; index++) nodes.Add(new ProbeNode($"r{index}"));

        var measurement = Measure.Run(() =>
        {
            foreach (var node in nodes) context.RegisterOutput(node, null);
        });

        Assert.IsTrue(
            measurement.Elapsed < MachineProfile.Budget(2_000),
            $"registering {count} distinct outputs took {measurement.Elapsed.TotalMilliseconds:F0} ms; " +
            $"{MachineProfile.Current.Describe()}");
        TestContext.WriteLine($"register {count}: {measurement.Describe(count)}");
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

    private static async Task RunWithinBudget(CompiledGraph graph, RuntimeContext context, TimeSpan budget)
    {
        try
        {
            await new RuntimeEngine().RunAsync(graph, context, CancellationToken.None).WaitAsync(budget);
        }
        catch (TimeoutException)
        {
            Assert.Fail(
                $"the run did not finish within {budget.TotalSeconds:F1} s; " +
                $"{MachineProfile.Current.Describe()}, outcome={context.Outcome}, status={context.Status}");
        }
    }

    private static void UpdateMax(ref int target, int value)
    {
        var current = Volatile.Read(ref target);
        while (value > current)
        {
            var seen = Interlocked.CompareExchange(ref target, value, current);
            if (seen == current) return;
            current = seen;
        }
    }
}
