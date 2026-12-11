using System.Collections.Generic;
using System.Linq;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// The strong two-terminal series-parallel parser: F3/Wheatstone stay non-SP, a genuine nested bypass reduces, and the
/// reduction tree covers every original edge exactly once.
/// </summary>
[TestClass]
public class SeriesParallelReductionTests
{
    private static IGraphTopology Topology(GraphSpec spec)
        => GraphTopologyBuilder.Instance.BuildAsync(spec.Start, default).GetAwaiter().GetResult();

    private static SeriesParallelReduction Reduce(GraphSpec spec)
        => SeriesParallelReducer.Reduce(Topology(spec));

    private static IEnumerable<SeriesParallelReductionNode> Descendants(SeriesParallelReductionNode? node)
    {
        if (node is null) yield break;

        yield return node;

        switch (node)
        {
            case SeriesParallelSeries series:
                foreach (var child in Descendants(series.Left)) yield return child;
                foreach (var child in Descendants(series.Right)) yield return child;
                break;
            case SeriesParallelParallel parallel:
                foreach (var alternative in parallel.Alternatives)
                    foreach (var child in Descendants(alternative))
                        yield return child;
                break;
        }
    }

    private static SeriesParallelParallel? FindParallel(SeriesParallelReductionNode? root)
        => Descendants(root).OfType<SeriesParallelParallel>().FirstOrDefault();

    private static GraphSpec BuildParallelThree()
    {
        var s = new ProbeNode("s");
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        var t = new ProbeNode("t");
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(s, b);
        ProbeGraph.Wire(a, t);
        ProbeGraph.Wire(b, t);
        ProbeGraph.Wire(s, t);
        return new GraphSpec(
            "ParallelThree", s, [s, a, b, t], [(s, a), (s, b), (a, t), (b, t), (s, t)]);
    }

    [TestMethod]
    public void SpNestedBypass_DetectsSeriesParallel()
    {
        var reduction = Reduce(GraphFixtures.SpNestedBypass());

        Assert.IsTrue(reduction.IsSeriesParallel);
        Assert.IsNotNull(reduction.Root);
        Assert.IsEmpty(reduction.UnreducedNodeIndices);

        var parallel = FindParallel(reduction.Root);
        Assert.IsNotNull(parallel, "the bypass must fold into a parallel composition");
        Assert.IsTrue(
            parallel!.Alternatives.OfType<SeriesParallelSeries>().Any(),
            "one alternative is the a/b -> c chain; the other is the direct bypass");
    }

    [TestMethod]
    public void Diamond_ReductionTree_IsSeriesThenParallel()
    {
        var reduction = Reduce(GraphFixtures.Diamond());

        Assert.IsTrue(reduction.IsSeriesParallel);
        Assert.IsInstanceOfType<SeriesParallelSeries>(reduction.Root, "the virtual source/sink wrap the core");

        var parallel = FindParallel(reduction.Root);
        Assert.IsNotNull(parallel);
        Assert.HasCount(2, parallel!.Alternatives);
        Assert.IsTrue(parallel.Alternatives.All(alternative => alternative is SeriesParallelSeries));
    }

    [TestMethod]
    public void ParallelThree_ReductionTree_RootIsParallel()
    {
        var reduction = Reduce(BuildParallelThree());

        Assert.IsTrue(reduction.IsSeriesParallel);
        var parallel = FindParallel(reduction.Root);
        Assert.IsNotNull(parallel);
        Assert.HasCount(3, parallel!.Alternatives,
            "two series paths and the direct s->t bypass");
    }

    [TestMethod]
    public void SharedJoin_IsSeriesParallel()
    {
        var reduction = Reduce(GraphFixtures.SharedJoin());

        Assert.IsTrue(reduction.IsSeriesParallel);
        Assert.IsNotNull(reduction.Root);
    }

    [TestMethod]
    public void SelfLoop_IsNeverSeriesParallel()
    {
        var reduction = Reduce(GraphFixtures.SelfLoop());

        Assert.IsFalse(reduction.IsSeriesParallel);
        Assert.IsNull(reduction.Root);
        Assert.IsNotEmpty(reduction.UnreducedNodeIndices);
    }

    [TestMethod]
    public void Cycle_IsNeverSeriesParallel()
    {
        var reduction = Reduce(GraphFixtures.Cycle());

        Assert.IsFalse(reduction.IsSeriesParallel);
        Assert.IsNull(reduction.Root);
        Assert.IsNotEmpty(reduction.UnreducedNodeIndices);
    }

    [TestMethod]
    public void MultiEdgeWithDifferentRouteKeys_FoldsAsParallel()
    {
        var router = new RouterNode("s") { CompileMode = RouterCompileMode.Dynamic };
        var a = new ProbeNode("a");
        var t = new ProbeNode("t");
        router.RouteTable["K1"] = [a];
        router.RouteTable["K2"] = [a];
        ProbeGraph.Wire(router, a);
        ProbeGraph.Wire(a, t);
        var spec = new GraphSpec(
            "MultiEdge", router, [router, a, t], [(router, a), (router, a), (a, t)]);

        var topology = Topology(spec);
        Assert.HasCount(3, topology.Edges, "two route keys survive deduplication");

        var reduction = SeriesParallelReducer.Reduce(topology);
        Assert.IsTrue(reduction.IsSeriesParallel);

        var parallel = FindParallel(reduction.Root);
        Assert.IsNotNull(parallel, "the two router edges must fold into a parallel composition");
        var leaves = parallel!.Alternatives.OfType<SeriesParallelLeaf>().ToList();
        Assert.HasCount(2, leaves);
        Assert.AreEqual(2, leaves.Select(leaf => leaf.EdgeId).Distinct().Count(),
            "each route key keeps its own edge identity");
    }

    [TestMethod]
    public void ReductionTree_CoversEveryEdgeExactlyOnce()
    {
        var topology = Topology(GraphFixtures.Diamond());
        var reduction = SeriesParallelReducer.Reduce(topology);

        Assert.IsTrue(reduction.IsSeriesParallel);

        var leaves = Descendants(reduction.Root).OfType<SeriesParallelLeaf>().ToList();
        var original = leaves.Where(leaf => leaf.EdgeId >= 0).Select(leaf => leaf.EdgeId).ToList();

        Assert.HasCount(topology.Edges.Count, original);
        CollectionAssert.AreEquivalent(
            Enumerable.Range(0, topology.Edges.Count).ToArray(),
            original.ToArray());
        Assert.HasCount(2, leaves.Where(leaf => leaf.EdgeId < 0).ToList(),
            "one virtual source edge and one virtual sink edge");
    }

    [TestMethod]
    public void RequestedSeriesParallel_OnWheatstone_ReportsUnreducedNodes()
    {
        var analysis = GraphAnalyzer.Analyze(
            Topology(GraphFixtures.Wheatstone()),
            new WorkflowCompileOptions { RequestedMode = GraphMode.SeriesParallel });

        Assert.IsTrue(analysis.HasErrors);
        var error = analysis.Diagnostics.First(d => d.Level == WorkflowDiagnosticLevel.Error);
        Assert.AreEqual(PlanDiagnosticCodes.GraphNotSeriesParallel, error.Code);
        Assert.IsNotNull(error.Node, "the diagnostic must name the first unreduced node");

        Assert.IsNotNull(analysis.SeriesParallelReduction);
        Assert.IsFalse(analysis.SeriesParallelReduction!.IsSeriesParallel);
        Assert.IsNotEmpty(analysis.SeriesParallelReduction.UnreducedNodeIndices);
    }
}
