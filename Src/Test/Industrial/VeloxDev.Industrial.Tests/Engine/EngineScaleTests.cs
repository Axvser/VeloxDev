using System.Diagnostics;
using System.Runtime.CompilerServices;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Industrial.Tests.Support;

namespace VeloxDev.Industrial.Tests.Engine;

/// <summary>
/// The execution engine under production-shaped load: long chains, wide fan-outs, many concurrent runs, and
/// allocation / Gen2 / retention budgets.
/// </summary>
/// <remarks>
/// Every test in this class is serial (the assembly is not parallelized). The concurrency being measured is
/// inside the engine — independent runs and fan-out branches — not test-runner parallelism.
/// Time budgets are calibrated to the current machine; allocation budgets are absolute because bytes do not
/// depend on CPU speed.
/// </remarks>
[TestClass]
public sealed class EngineScaleTests
{
    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// A 10,000-node linear chain compiles and runs exactly once per node, without stack overflow, inside the
    /// calibrated budget.
    /// </summary>
    [TestMethod]
    public async Task LinearChain_OfTenThousandNodes_CompilesAndRunsOnceWithinBudget()
    {
        const int count = 10_000;
        var (start, nodes) = BuildChain(count);

        var compileClock = Stopwatch.StartNew();
        var graph = ProbeGraph.Compile(start);
        compileClock.Stop();
        Assert.IsTrue(
            compileClock.Elapsed < MachineProfile.Budget(5_000),
            $"compiling {count} nodes took {compileClock.Elapsed.TotalMilliseconds:F0} ms; {MachineProfile.Current.Describe()}");

        var context = new RuntimeContext { MaxRetainedLogs = 0 };
        var budget = MachineProfile.Budget(5_000);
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
    /// A 256-branch fan-out drives every branch exactly once, and <see cref="RuntimeContext.MaxParallelBranches"/>
    /// really caps how many run at the same time.
    /// </summary>
    [TestMethod]
    public async Task WideFanOut_Of256Branches_RunsEveryBranch_AndHonorsTheCap()
    {
        const int branches = 256;
        const int cap = 8;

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
                    await Task.Delay(5, cancellationToken).ConfigureAwait(false);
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
            "a source with 256 targets must compile into a plan with all branches");

        var context = new RuntimeContext { MaxParallelBranches = cap, MaxRetainedLogs = 0 };
        await RunWithinBudget(graph, context, MachineProfile.ParallelBudget(5_000, branches));

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(branches, nodes.Skip(1).Where(node => node.Calls.Count == 1));
        Assert.IsTrue(maxInFlight <= cap, $"the cap is {cap} but {maxInFlight} branches were in flight");
        Assert.IsTrue(maxInFlight >= 2, $"the fan-out did not overlap at all (max in flight {maxInFlight})");

        TestContext.WriteLine($"fan-out {branches}, cap {cap}, observed max in flight {maxInFlight}");
    }

    /// <summary>
    /// Thirty-two independent runs, each a 100-node chain, complete concurrently without sharing state.
    /// </summary>
    [TestMethod]
    public async Task ThirtyTwoIndependentRuns_CompleteConcurrently_WithoutCrossTalk()
    {
        const int runs = 32;
        const int nodesPerRun = 100;

        var graphs = new List<(CompiledGraph Graph, List<ProbeNode> Nodes)>(runs);
        for (var index = 0; index < runs; index++)
        {
            var (start, nodes) = BuildChain(nodesPerRun);
            graphs.Add((ProbeGraph.Compile(start), nodes));
        }

        var contexts = graphs.Select(_ => new RuntimeContext { MaxRetainedLogs = 0 }).ToArray();
        var tasks = graphs.Select((pair, index) =>
            new RuntimeEngine().RunAsync(pair.Graph, contexts[index], CancellationToken.None)).ToArray();

        var budget = MachineProfile.ParallelBudget(5_000, runs);
        try
        {
            await Task.WhenAll(tasks).WaitAsync(budget);
        }
        catch (TimeoutException)
        {
            Assert.Fail($"32 concurrent runs did not finish within {budget.TotalSeconds:F1} s; {MachineProfile.Current.Describe()}");
        }

        for (var index = 0; index < runs; index++)
        {
            Assert.AreEqual(RunOutcome.Completed, contexts[index].Outcome, $"run {index}");
            Assert.AreEqual(nodesPerRun, graphs[index].Nodes.Sum(node => node.Calls.Count), $"run {index} drove every node once");
        }

        TestContext.WriteLine($"32 independent runs × {nodesPerRun} nodes finished; {MachineProfile.Current.Describe()}");
    }

    /// <summary>
    /// Twenty independent 1,000-node runs keep their p95 completion latency inside the calibrated budget.
    /// </summary>
    [TestMethod]
    public async Task ThousandNodeRuns_KeepP95LatencyWithinBudget()
    {
        const int runs = 20;
        const int nodesPerRun = 1_000;
        var samples = new List<double>(runs);

        for (var index = 0; index < runs; index++)
        {
            var (start, nodes) = BuildChain(nodesPerRun);
            var graph = ProbeGraph.Compile(start);
            var context = new RuntimeContext { MaxRetainedLogs = 0 };
            var clock = Stopwatch.StartNew();
            await RunWithinBudget(graph, context, MachineProfile.Budget(2_000));
            clock.Stop();

            Assert.AreEqual(RunOutcome.Completed, context.Outcome);
            Assert.AreEqual(nodesPerRun, nodes.Sum(node => node.Calls.Count));
            samples.Add(clock.Elapsed.TotalMilliseconds);
        }

        samples.Sort();
        var median = samples[samples.Count / 2];
        var p95 = samples[(int)Math.Ceiling(samples.Count * 0.95) - 1];
        var budget = MachineProfile.Budget(2_000).TotalMilliseconds;

        Assert.IsTrue(
            p95 <= budget,
            $"p95 latency {p95:F1} ms exceeds the {budget:F1} ms budget; {MachineProfile.Current.Describe()}");

        TestContext.WriteLine(
            $"{runs} × {nodesPerRun} nodes: median {median:F1} ms, p95 {p95:F1} ms, " +
            $"{nodesPerRun / (median / 1000d):F0} nodes/s median; {MachineProfile.Current.Describe()}");
    }

    /// <summary>
    /// A 2,000-node run stays inside an absolute per-node allocation budget and does not cause Gen2 pressure.
    /// </summary>
    [TestMethod]
    public async Task TwoThousandNodeRun_StaysWithinAllocationAndGen2Budgets()
    {
        const int count = 2_000;

        var (warmupStart, _) = BuildChain(100);
        await new RuntimeEngine().RunAsync(
            ProbeGraph.Compile(warmupStart),
            new RuntimeContext { MaxRetainedLogs = 0 },
            CancellationToken.None);

        var (start, nodes) = BuildChain(count);
        var graph = ProbeGraph.Compile(start);
        var context = new RuntimeContext { MaxRetainedLogs = 0 };

        var measurement = await Measure.RunAsync(
            () => new RuntimeEngine().RunAsync(graph, context, CancellationToken.None));

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual(count, nodes.Sum(node => node.Calls.Count));

        // 每节点预算。单计划管道下每个节点要穿过异步信号端口做一次 Receive，并发出 NodeStarted /
        // NodeSucceeded / DagNodeReady 三条组件观察；每次运行还会构建引擎表（每节点 2 个 NodePlan）。
        // 预算取 12_000，仍能抓住把日志/快照之类大对象按节点复制的回归——那会再增加数 KB/节点。
        var perNode = measurement.BytesPer(count);
        Assert.IsTrue(
            perNode <= 12_000,
            $"{count} nodes allocated {perNode:F0} B/node (budget 12000); {measurement.Describe(count)}");
        Assert.IsTrue(
            measurement.Gen2Collections <= 5,
            $"the run caused {measurement.Gen2Collections} Gen2 collections (budget 5); {measurement.Describe(count)}");

        TestContext.WriteLine($"{count} nodes: {measurement.Describe(count)}");
    }

    /// <summary>
    /// A finished run releases its nodes: nothing static roots the graph after the session goes out of scope.
    /// </summary>
    [TestMethod]
    public void FinishedRun_DoesNotRootItsNodes()
    {
        var weak = RunAndAbandon(1_000);

        for (var index = 0; index < 3; index++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        Assert.IsFalse(weak.IsAlive, "a finished run must not keep its node graph alive");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RunAndAbandon(int count)
    {
        var (start, nodes) = BuildChain(count);
        var graph = ProbeGraph.Compile(start);
        var context = new RuntimeContext { MaxRetainedLogs = 0 };
        new RuntimeEngine().RunAsync(graph, context, CancellationToken.None).GetAwaiter().GetResult();
        return new WeakReference(nodes);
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
