using System.Linq;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// F1–F13 shape detection. Detection is independent of compilation: the analyzer must pick the smallest
/// executable class (Pnfj → SeriesParallel → Dag, or Cyclic) without ever inventing a PNFJ result it cannot prove.
/// </summary>
[TestClass]
public class GraphShapeAnalysisTests
{
    [TestMethod]
    public void LinearGraph_DetectsPnfjChain()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.Linear());

        Assert.AreEqual(GraphMode.Pnfj, analysis.Mode);
        Assert.AreEqual(GraphShape.Chain, analysis.Shape);
        Assert.IsFalse(analysis.HasErrors);
    }

    [TestMethod]
    public void Diamond_DetectsPnfj()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.Diamond());

        Assert.AreEqual(GraphMode.Pnfj, analysis.Mode);
        Assert.AreEqual(GraphShape.ForkJoin, analysis.Shape);
        Assert.IsFalse(analysis.HasErrors);
    }

    [TestMethod]
    public void NestedAfterJoin_DetectsPnfj()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.NestedAfterJoin());

        Assert.AreEqual(GraphMode.Pnfj, analysis.Mode);
        Assert.AreEqual(GraphShape.ForkJoin, analysis.Shape);
        Assert.IsFalse(analysis.HasErrors);
    }

    [TestMethod]
    public void NestedBypass_IsDag_BecauseItIsTheWheatstoneMinor()
    {
        // F3 在强制串联 a/b/d 之后是 K4 − {s,f}，即 Wheatstone 桥，按定义不是 SP。
        var analysis = GraphFixtures.Analyze(GraphFixtures.NestedBypass());

        Assert.AreEqual(GraphMode.Dag, analysis.Mode);
        Assert.AreEqual(GraphShape.Dag, analysis.Shape);
        Assert.IsNotNull(analysis.SeriesParallelReduction);
        Assert.IsFalse(analysis.SeriesParallelReduction!.IsSeriesParallel);
    }

    [TestMethod]
    public void SpNestedBypass_DetectsSeriesParallel()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.SpNestedBypass());

        Assert.AreEqual(GraphMode.SeriesParallel, analysis.Mode);
        Assert.AreEqual(GraphShape.SeriesParallel, analysis.Shape);
        Assert.IsTrue(analysis.SeriesParallelReduction!.IsSeriesParallel);
    }

    [TestMethod]
    public void Wheatstone_RemainsDag_AndReportsNoReduction()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.Wheatstone());

        Assert.AreEqual(GraphMode.Dag, analysis.Mode);
        Assert.IsNotNull(analysis.SeriesParallelReduction);
        Assert.IsFalse(analysis.SeriesParallelReduction!.IsSeriesParallel);
    }

    [TestMethod]
    public void NestedAfterJoin_IsPnfj_AndAlsoReducesToSeriesParallel()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.NestedAfterJoin());

        Assert.AreEqual(GraphMode.Pnfj, analysis.Mode, "PNFJ is checked before SP");
        Assert.IsNotNull(analysis.SeriesParallelReduction);
        Assert.IsTrue(analysis.SeriesParallelReduction!.IsSeriesParallel);
    }

    [TestMethod]
    public void Wheatstone_DetectsGeneralDag()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.Wheatstone());

        Assert.AreEqual(GraphMode.Dag, analysis.Mode);
        Assert.AreEqual(GraphShape.Dag, analysis.Shape);
    }

    [TestMethod]
    public void CrossEdge_DetectsGeneralDag()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.CrossEdge());

        Assert.AreEqual(GraphMode.Dag, analysis.Mode);
        Assert.AreEqual(GraphShape.Dag, analysis.Shape);
    }

    [TestMethod]
    public void Cycle_DetectsCyclic()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.Cycle());

        Assert.AreEqual(GraphMode.Cyclic, analysis.Mode);
        Assert.AreEqual(GraphShape.Cyclic, analysis.Shape);
        Assert.IsTrue(analysis.Components.Any(c => c.IsCyclic), "the A/B component must be reported");
    }

    [TestMethod]
    public void SelfLoop_DetectsCyclic()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.SelfLoop());

        Assert.AreEqual(GraphMode.Cyclic, analysis.Mode);
        Assert.AreEqual(GraphShape.Cyclic, analysis.Shape);
        Assert.IsTrue(analysis.Components.Any(c => c.Nodes.Count == 1 && c.IsCyclic));
    }

    [TestMethod]
    public void DisconnectedEntries_AreAnalyzedPerRoot()
    {
        foreach (var spec in GraphFixtures.Disconnected())
        {
            var analysis = GraphFixtures.Analyze(spec);

            Assert.AreEqual(GraphMode.Pnfj, analysis.Mode, spec.Name);
            Assert.AreEqual(GraphShape.Chain, analysis.Shape, spec.Name);
        }
    }

    [TestMethod]
    public void BranchReconvergence_DetectsPnfj()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.BranchReconvergence());

        Assert.AreEqual(GraphMode.Pnfj, analysis.Mode);
        Assert.AreEqual(GraphShape.ForkJoin, analysis.Shape);
    }

    [TestMethod]
    public void FanOutThree_DetectsPnfj()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.FanOutThree());

        Assert.AreEqual(GraphMode.Pnfj, analysis.Mode);
        Assert.AreEqual(GraphShape.ForkJoin, analysis.Shape);
    }

    [TestMethod]
    public void ConditionalActivation_DetectsPnfj()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.ConditionalActivation());

        Assert.AreEqual(GraphMode.Pnfj, analysis.Mode);
        Assert.AreEqual(GraphShape.ForkJoin, analysis.Shape);
    }

    [TestMethod]
    public void WaitAnyFixture_IsStructurallyPnfj()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.WaitAny());

        Assert.AreEqual(GraphMode.Pnfj, analysis.Mode, "the join policy is a plan concern, not a shape one");
    }

    [TestMethod]
    public void TerminatingLoop_DetectsCyclic()
    {
        var analysis = GraphFixtures.Analyze(GraphFixtures.TerminatingLoop());

        Assert.AreEqual(GraphMode.Cyclic, analysis.Mode);
    }

    [TestMethod]
    public void ConditionalEdges_AreTaggedWithTheirRouteKey()
    {
        var spec = GraphFixtures.BranchReconvergence();
        var topology = GraphTopologyBuilder.Instance.BuildAsync(spec.Start, default).GetAwaiter().GetResult();

        var router = spec.Start;
        var edges = topology.OutgoingEdges[router];

        Assert.HasCount(2, edges);
        Assert.IsTrue(edges.All(e => e.IsConditional), "router edges must be conditional");
        CollectionAssert.AreEquivalent(
            new object[] { "K1", "K2" },
            edges.Select(e => e.RouteKey).ToArray());
    }

    [TestMethod]
    public void TopologyOrdering_IsDeterministic()
    {
        var first = GraphFixtures.Analyze(GraphFixtures.NestedBypass());
        var second = GraphFixtures.Analyze(GraphFixtures.NestedBypass());

        CollectionAssert.AreEqual(
            first.Topology.Nodes.Select(n => n.ToString()).ToArray(),
            second.Topology.Nodes.Select(n => n.ToString()).ToArray());
        CollectionAssert.AreEqual(
            first.Topology.Edges.Select(e => e.Sender + "->" + e.Receiver).ToArray(),
            second.Topology.Edges.Select(e => e.Sender + "->" + e.Receiver).ToArray());
    }

    [TestMethod]
    public void DefaultAnalyzer_DetectsAllFourModes()
    {
        Assert.AreEqual(GraphMode.Pnfj, GraphFixtures.Analyze(GraphFixtures.Linear()).Mode,
            "a linear chain is the PNFJ fast path");

        // 扇出到 a/b，同时 s 直接连 t：三条并行路径，PNFJ 解析器不接受，但二端子 SP 能消去。
        var s = new ProbeNode("s");
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        var t = new ProbeNode("t");
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(s, b);
        ProbeGraph.Wire(a, t);
        ProbeGraph.Wire(b, t);
        ProbeGraph.Wire(s, t);
        var parallel = new GraphSpec(
            "ParallelThree", s, [s, a, b, t], [(s, a), (s, b), (a, t), (b, t), (s, t)]);

        var seriesParallel = GraphFixtures.Analyze(parallel);
        Assert.AreEqual(GraphMode.SeriesParallel, seriesParallel.Mode,
            "three parallel paths are series-parallel but not properly nested");
        Assert.AreEqual(GraphShape.SeriesParallel, seriesParallel.Shape);

        Assert.AreEqual(GraphMode.Dag, GraphFixtures.Analyze(GraphFixtures.Wheatstone()).Mode,
            "the Wheatstone bridge is not series-parallel");
        Assert.AreEqual(GraphMode.Cyclic, GraphFixtures.Analyze(GraphFixtures.Cycle()).Mode,
            "an SCC makes the graph cyclic");
    }

    [TestMethod]
    public void SeriesParallelReducer_AcceptsADiamond()
    {
        var topology = GraphTopologyBuilder.Instance
            .BuildAsync(GraphFixtures.Diamond().Start, default)
            .GetAwaiter()
            .GetResult();

        Assert.IsTrue(SeriesParallelReducer.Reduce(topology).IsSeriesParallel);
    }

    [TestMethod]
    public void SeriesParallelReducer_RejectsAWheatstoneBridge()
    {
        var topology = GraphTopologyBuilder.Instance
            .BuildAsync(GraphFixtures.Wheatstone().Start, default)
            .GetAwaiter()
            .GetResult();

        Assert.IsFalse(SeriesParallelReducer.Reduce(topology).IsSeriesParallel);
    }
}
