using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.Layout;

/// <summary>
/// A fan-out group may only claim children that sit in its own next layer. A long secondary edge must not
/// drag a deep merge back into the source column and reverse the primary chain.
/// </summary>
[TestClass]
public class RankedFanOutTests
{
    private static WorkflowLayoutOptions Options() => new()
    {
        RowGap = 10,
        ColumnGap = 64,
        TileSize = 64,
        PositionTolerance = 0d,
    };

    [TestMethod]
    public void LongSecondaryEdge_DoesNotPullTheMergeIntoTheSourceColumn()
    {
        // source fans out to a (next layer) and merge (four layers down). The fan-out group may only claim a.
        var tree = new TreeDefaultViewModel();
        var source = LayoutTestKit.AddNode(tree, 0, 0);
        var a = LayoutTestKit.AddNode(tree, 300, 0);
        var b = LayoutTestKit.AddNode(tree, 600, 0);
        var c = LayoutTestKit.AddNode(tree, 900, 0);
        var merge = LayoutTestKit.AddNode(tree, 1200, 0);
        LayoutTestKit.AddLink(tree, source, a);
        LayoutTestKit.AddLink(tree, a, b);
        LayoutTestKit.AddLink(tree, b, c);
        LayoutTestKit.AddLink(tree, c, merge);
        LayoutTestKit.AddLink(tree, source, merge);

        var solution = LayoutTestKit.Solve(tree, out _, Options());

        Assert.AreEqual(0d, solution.Placements[0].X, 1e-6);
        Assert.AreEqual(164d, solution.Placements[1].X, 1e-6);
        Assert.AreEqual(328d, solution.Placements[2].X, 1e-6);
        Assert.AreEqual(492d, solution.Placements[3].X, 1e-6);
        Assert.AreEqual(656d, solution.Placements[4].X, 1e-6,
            "the merge follows its deepest parent, not the source it shares with a");
    }

    [TestMethod]
    public void FanOut_DoesNotClaimAChildOnALaterLayer()
    {
        // inspected fans out to diff (next layer) and defect (four layers down); diff also has a second
        // parent at the source layer. Neither fan-out child may jump back to the inspected column.
        var tree = new TreeDefaultViewModel();
        var inspected = LayoutTestKit.AddNode(tree, 0, 0);
        var reference = LayoutTestKit.AddNode(tree, 0, 200);
        var diff = LayoutTestKit.AddNode(tree, 300, 0);
        var threshold = LayoutTestKit.AddNode(tree, 600, 0);
        var morph = LayoutTestKit.AddNode(tree, 900, 0);
        var defect = LayoutTestKit.AddNode(tree, 1200, 0);
        LayoutTestKit.AddLink(tree, inspected, diff);
        LayoutTestKit.AddLink(tree, reference, diff);
        LayoutTestKit.AddLink(tree, diff, threshold);
        LayoutTestKit.AddLink(tree, threshold, morph);
        LayoutTestKit.AddLink(tree, morph, defect);
        LayoutTestKit.AddLink(tree, inspected, defect);

        var solution = LayoutTestKit.Solve(tree, out _, Options());

        Assert.AreEqual(164d, solution.Placements[2].X, 1e-6,
            "diff merges the two sources one column to their right");
        Assert.AreEqual(328d, solution.Placements[3].X, 1e-6);
        Assert.AreEqual(492d, solution.Placements[4].X, 1e-6);
        Assert.AreEqual(656d, solution.Placements[5].X, 1e-6,
            "defect follows the primary chain, not the source's fan-out");
    }

    [TestMethod]
    public void DeepSecondaryBranch_DoesNotReverseTheMergeColumn()
    {
        // maskClose fans out to cut (next layer) and charsInPlate (two layers down through chars).
        // charsInPlate must sit after chars, its deepest parent.
        var tree = new TreeDefaultViewModel();
        var source = LayoutTestKit.AddNode(tree, 0, 0);
        var maskClose = LayoutTestKit.AddNode(tree, 300, 0);
        var cut = LayoutTestKit.AddNode(tree, 600, 0);
        var chars = LayoutTestKit.AddNode(tree, 900, 0);
        var charsInPlate = LayoutTestKit.AddNode(tree, 1200, 0);
        LayoutTestKit.AddLink(tree, source, cut);
        LayoutTestKit.AddLink(tree, maskClose, cut);
        LayoutTestKit.AddLink(tree, cut, chars);
        LayoutTestKit.AddLink(tree, chars, charsInPlate);
        LayoutTestKit.AddLink(tree, maskClose, charsInPlate);

        LayoutTestKit.AddLink(tree, source, maskClose);

        var solution = LayoutTestKit.Solve(tree, out _, Options());

        Assert.AreEqual(164d, solution.Placements[1].X, 1e-6);
        Assert.AreEqual(328d, solution.Placements[2].X, 1e-6);
        Assert.AreEqual(492d, solution.Placements[3].X, 1e-6);
        Assert.AreEqual(656d, solution.Placements[4].X, 1e-6,
            "the merge follows chars instead of returning to maskClose's fan-out column");
    }

    [TestMethod]
    public void FanOut_DoesNotStackAChildLeftOfAnotherParent()
    {
        // first fans out to a and merge; merge also takes second, which sits further right. Stacking merge
        // under first would place it left of second, so it must leave the group and align after both.
        var tree = new TreeDefaultViewModel();
        var first = LayoutTestKit.AddNode(tree, 0, 0);
        var second = LayoutTestKit.AddNode(tree, 500, 200);
        var a = LayoutTestKit.AddNode(tree, 300, 0);
        var merge = LayoutTestKit.AddNode(tree, 300, 300);
        LayoutTestKit.AddLink(tree, first, a);
        LayoutTestKit.AddLink(tree, first, merge);
        LayoutTestKit.AddLink(tree, second, merge);

        var solution = LayoutTestKit.Solve(tree, out _, Options());

        Assert.AreEqual(164d, solution.Placements[2].X, 1e-6, "a stays in first's fan-out column");
        Assert.AreEqual(664d, solution.Placements[3].X, 1e-6,
            "merge is one column right of second, its rightmost parent");
    }

    [TestMethod]
    public void EveryEdgeFlowsRightOnASecondaryInputGraph()
    {
        var tree = new TreeDefaultViewModel();
        var source = LayoutTestKit.AddNode(tree, 0, 0);
        var first = LayoutTestKit.AddNode(tree, 300, 0);
        var second = LayoutTestKit.AddNode(tree, 600, 0);
        var third = LayoutTestKit.AddNode(tree, 900, 0);
        var merge = LayoutTestKit.AddNode(tree, 1200, 0);
        LayoutTestKit.AddLink(tree, source, first);
        LayoutTestKit.AddLink(tree, first, second);
        LayoutTestKit.AddLink(tree, second, third);
        LayoutTestKit.AddLink(tree, third, merge);
        LayoutTestKit.AddLink(tree, source, merge);

        var solution = LayoutTestKit.Solve(tree, out var problem, Options());

        foreach (var edge in problem.Edges)
        {
            var senderRight = solution.Placements[edge.Sender].X + solution.Placements[edge.Sender].Width;
            Assert.IsTrue(
                solution.Placements[edge.Receiver].X >= senderRight,
                $"edge {edge.Sender}->{edge.Receiver} flows left");
        }
    }
}
