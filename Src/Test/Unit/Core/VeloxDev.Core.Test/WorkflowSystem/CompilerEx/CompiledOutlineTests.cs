using System.Linq;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx;

/// <summary>
/// The flat outline of a compiled graph: one row for the plan, the shape a list view binds when it wants the whole
/// structure visible at once.
/// </summary>
[TestClass]
public class CompiledOutlineTests
{
    [TestMethod]
    public void ACompiledPlan_IsOneRowWithEveryNode()
    {
        var first = new ProbeNode("first");
        var second = new ProbeNode("second");
        ProbeGraph.Wire(first, second);

        var graph = ProbeGraph.Compile(first);
        var rows = CompiledOutline.Of(graph);

        Assert.HasCount(1, rows);
        Assert.AreEqual(0, rows[0].Depth);
        Assert.AreEqual("Plan", rows[0].Kind);
        Assert.HasCount(2, rows[0].Nodes, "the plan row names every node");
        CollectionAssert.AreEqual(graph.Plan!.Nodes.ToArray(), rows[0].Nodes.ToArray());
    }

    [TestMethod]
    public void TheLabel_ReportsModeNodesEdgesAndLoops()
    {
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        ProbeGraph.Wire(a, b);

        var rows = CompiledOutline.Of(ProbeGraph.Compile(a));

        StringAssert.Contains(rows[0].Label, "Pnfj");
        StringAssert.Contains(rows[0].Label, "2 nodes");
        StringAssert.Contains(rows[0].Label, "1 edges");
        StringAssert.Contains(rows[0].Label, "0 loops");
    }

    /// <summary>An empty graph is an empty outline, not a throw.</summary>
    [TestMethod]
    public void AnEmptyGraph_HasNoRows()
    {
        Assert.IsEmpty(CompiledOutline.Of(new CompiledGraph()));
    }
}
