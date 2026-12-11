using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

// 纯链快路径：行为必须与完整调度器相同，长链必须按 Order 线性完成而不是每轮全图扫描。
[TestClass]
public class LinearFastPathTests
{
    [TestMethod]
    public async Task PureChain_FastPathDrivesEveryNodeOnceInOrder()
    {
        var fixture = BuildChain(64);
        foreach (var node in fixture.Nodes) node.Handler = (_, _) => node.ToString();

        var context = new RuntimeContext();
        var executor = new GeneralGraphExecutor { UseFastPath = true };
        var outcome = await executor.ExecuteAsync(fixture.Plan, context, CancellationToken.None);

        Assert.AreEqual(RunOutcome.Completed, outcome);
        Assert.IsTrue(executor.IsFastPathEligible, "a single-incoming acyclic chain takes the fast path");
        Assert.AreEqual("n63", context.Result);
        foreach (var node in fixture.Nodes) Assert.HasCount(1, node.Calls, node + " runs once");
    }

    [TestMethod]
    public async Task FastPath_MatchesFullScheduler_AndAllocatesLess()
    {
        const int count = 400;

        var slowFixture = BuildChain(count);
        foreach (var node in slowFixture.Nodes) node.Handler = (_, _) => node.ToString();
        var slowContext = new RuntimeContext();
        var slowBefore = GC.GetTotalAllocatedBytes(precise: false);
        var slowOutcome = await new GeneralGraphExecutor { UseFastPath = false }
            .ExecuteAsync(slowFixture.Plan, slowContext, CancellationToken.None);
        var slowBytes = GC.GetTotalAllocatedBytes(precise: false) - slowBefore;

        var fastFixture = BuildChain(count);
        foreach (var node in fastFixture.Nodes) node.Handler = (_, _) => node.ToString();
        var fastContext = new RuntimeContext();
        var fastBefore = GC.GetTotalAllocatedBytes(precise: false);
        var fastOutcome = await new GeneralGraphExecutor { UseFastPath = true }
            .ExecuteAsync(fastFixture.Plan, fastContext, CancellationToken.None);
        var fastBytes = GC.GetTotalAllocatedBytes(precise: false) - fastBefore;

        Assert.AreEqual(slowOutcome, fastOutcome);
        Assert.AreEqual(slowContext.Result, fastContext.Result);
        Assert.AreEqual(fastFixture.Nodes[^1].ToString(), fastContext.Result);
        foreach (var node in fastFixture.Nodes) Assert.HasCount(1, node.Calls);
        Assert.IsLessThan(slowBytes, fastBytes,
            $"the fast path allocates less than the full scheduler ({fastBytes} vs {slowBytes} bytes)");
    }

    [TestMethod]
    public async Task FastPath_LongChain_TenThousandNodes_CompletesWithoutScanningTheWholeGraph()
    {
        const int count = 10_000;
        var fixture = BuildChain(count);
        foreach (var node in fixture.Nodes) node.Handler = (_, _) => node.ToString();

        var context = new RuntimeContext();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var executor = new GeneralGraphExecutor { UseFastPath = true };
        var outcome = await executor.ExecuteAsync(fixture.Plan, context, CancellationToken.None);
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);

        Assert.AreEqual(RunOutcome.Completed, outcome);
        Assert.IsTrue(executor.IsFastPathEligible);
        Assert.AreEqual("n9999", context.Result);
        foreach (var node in fixture.Nodes) Assert.HasCount(1, node.Calls);
        Assert.IsLessThan(TimeSpan.FromSeconds(30), elapsed,
            $"10k-node chain finished in {elapsed.TotalSeconds:0.00}s");
    }

    [TestMethod]
    public async Task FastPath_HandsARedirectedSuffixToTheFullScheduler()
    {
        var fixture = BuildChain(5, i => i == 3 ? new RedirectableNode($"n{i}") : new ProbeNode($"n{i}"));
        var target = fixture.Nodes[1];
        var redirecting = (RedirectableNode)fixture.Nodes[3];
        redirecting.Resolve = context => context.Attempt == 1 ? target : null;
        foreach (var node in fixture.Nodes)
        {
            node.Handler = (_, _) => node.ToString();
        }

        redirecting.Handler = (context, _) =>
        {
            if (context is IRuntimeContext runtime && runtime.Attempt == 1)
                ((IRunLog)runtime).Error("retry");
            return redirecting.ToString();
        };

        var context = new RuntimeContext { Attempt = 1 };
        var outcome = await new GeneralGraphExecutor { UseFastPath = true }
            .ExecuteAsync(fixture.Plan, context, CancellationToken.None);

        Assert.AreEqual(RunOutcome.Completed, outcome);
        Assert.AreEqual(2, context.Attempt, "the redirect routed the rest through the full scheduler");
        Assert.HasCount(2, redirecting.Calls,
            string.Join(",", System.Linq.Enumerable.Select(fixture.Nodes, n => n + "=" + n.Calls.Count)));
        Assert.AreEqual("n4", context.Result);
    }

    private static ChainFixture BuildChain(int count, Func<int, ProbeNode>? factory = null)
    {
        factory ??= i => new ProbeNode($"n{i}");
        var nodes = new List<ProbeNode>(count);
        for (var i = 0; i < count; i++) nodes.Add(factory(i));

        var edges = new PlanEdge[count - 1];
        for (var i = 0; i < edges.Length; i++)
            edges[i] = new PlanEdge(i, $"n{i}->n{i + 1}#0", nodes[i], nodes[i + 1]);

        var plans = new Dictionary<INodeComponent, NodePlan>(
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        for (var i = 0; i < count; i++)
        {
            var incoming = i == 0 ? Array.Empty<PlanEdge>() : new[] { edges[i - 1] };
            var outgoing = i == count - 1 ? Array.Empty<PlanEdge>() : new[] { edges[i] };
            plans[nodes[i]] = new NodePlan(
                nodes[i], order: i, incoming: incoming, outgoing: outgoing,
                isSink: i == count - 1);
        }

        return new ChainFixture(nodes, new ExternalPlan(nodes, edges, plans));
    }

    private sealed record ChainFixture(List<ProbeNode> Nodes, ExternalPlan Plan);

    private sealed class ExternalPlan : IExecutionPlan
    {
        private readonly Dictionary<INodeComponent, NodePlan> _nodePlans;

        public ExternalPlan(
            IReadOnlyList<INodeComponent> nodes,
            IReadOnlyList<PlanEdge> edges,
            IReadOnlyDictionary<INodeComponent, NodePlan> nodePlans)
        {
            Nodes = nodes;
            Edges = edges;
            _nodePlans = new Dictionary<INodeComponent, NodePlan>(
                WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
            foreach (var pair in nodePlans) _nodePlans[pair.Key] = pair.Value;
        }

        public GraphMode Mode => GraphMode.Dag;

        public GraphCapabilities Capabilities => GraphCapabilities.ForkJoin | GraphCapabilities.Checkpoint;

        public IReadOnlyList<INodeComponent> Nodes { get; }

        public IReadOnlyList<PlanEdge> Edges { get; }

        public IReadOnlyList<LoopRegion> Loops => Array.Empty<LoopRegion>();

        public IReadOnlyList<PlanDiagnostic> Diagnostics => Array.Empty<PlanDiagnostic>();

        public bool TryGetNodePlan(INodeComponent node, out NodePlan? plan)
            => _nodePlans.TryGetValue(node, out plan);
    }
}
