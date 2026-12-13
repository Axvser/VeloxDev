using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.Layout;

/// <summary>
/// A long secondary edge owns a clear horizontal corridor: the source's next-layer branch is lifted above
/// its centre line, and a cross-layer merge sits one row from its deepest parent on the side the shallower
/// parents occupy. No long edge may pass through an intermediate card.
/// </summary>
[TestClass]
public class LongEdgeLaneTests
{
    private static WorkflowLayoutOptions Options() => new()
    {
        RowGap = 10,
        ColumnGap = 64,
        TileSize = 64,
        PositionTolerance = 0d,
    };

    [TestMethod]
    public void LongEdgeSource_LiftsThePrimaryChainAboveTheCorridor()
    {
        // source -> a -> b -> c -> merge, plus source -> merge (the long secondary input).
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

        var solution = LayoutTestKit.Solve(tree, out var problem, Options());

        Assert.IsTrue(solution.Placements[1].Y < solution.Placements[0].Y, "the primary chain is lifted");
        Assert.AreEqual(
            solution.Placements[3].Y + solution.Placements[3].Height + 10d,
            solution.Placements[4].Y, 1e-6,
            "the merge sits one row below its deepest parent");

        AssertNoLongEdgeCrossesACard(problem, solution);
    }

    [TestMethod]
    public void DeepSecondaryBranch_LeavesBothCorridorsClear()
    {
        // source -> hsv -> close -> cut -> chars -> charsInPlate -> open, and
        // source -> cut, close -> charsInPlate. Both long edges need an empty row.
        var tree = new TreeDefaultViewModel();
        var source = LayoutTestKit.AddNode(tree, 0, 0);
        var hsv = LayoutTestKit.AddNode(tree, 300, 0);
        var close = LayoutTestKit.AddNode(tree, 600, 0);
        var cut = LayoutTestKit.AddNode(tree, 900, 0);
        var chars = LayoutTestKit.AddNode(tree, 1200, 0);
        var charsInPlate = LayoutTestKit.AddNode(tree, 1500, 0);
        var open = LayoutTestKit.AddNode(tree, 1800, 0);
        LayoutTestKit.AddLink(tree, source, hsv);
        LayoutTestKit.AddLink(tree, hsv, close);
        LayoutTestKit.AddLink(tree, source, cut);
        LayoutTestKit.AddLink(tree, close, cut);
        LayoutTestKit.AddLink(tree, cut, chars);
        LayoutTestKit.AddLink(tree, chars, charsInPlate);
        LayoutTestKit.AddLink(tree, close, charsInPlate);
        LayoutTestKit.AddLink(tree, charsInPlate, open);

        var solution = LayoutTestKit.Solve(tree, out var problem, Options());

        Assert.IsTrue(solution.Placements[1].Y < solution.Placements[0].Y,
            "close's chain is lifted above the source corridor");
        Assert.AreEqual(
            solution.Placements[2].Y + solution.Placements[2].Height + 10d,
            solution.Placements[3].Y, 1e-6,
            "cut sits one row below close, toward the source");
        Assert.AreEqual(
            solution.Placements[4].Y - solution.Placements[5].Height - 10d,
            solution.Placements[5].Y, 1e-6,
            "charsInPlate sits one row above chars, toward close");

        AssertNoLongEdgeCrossesACard(problem, solution);
    }

    private static void AssertNoLongEdgeCrossesACard(
        WorkflowLayoutProblem problem, WorkflowLayoutSolution solution)
    {
        var rank = Ranks(problem);
        foreach (var edge in problem.Edges)
        {
            if (rank[edge.Receiver] - rank[edge.Sender] < 2) continue;

            var sender = solution.Placements[edge.Sender];
            var receiver = solution.Placements[edge.Receiver];
            var x1 = sender.X + sender.Width;
            var y1 = sender.Y + (sender.Height * 0.5d);
            var x2 = receiver.X;
            var y2 = receiver.Y + (receiver.Height * 0.5d);

            for (var i = 0; i < solution.Placements.Count; i++)
            {
                if (i == edge.Sender || i == edge.Receiver) continue;
                Assert.IsFalse(
                    SegmentHitsRect(x1, y1, x2, y2, solution.Placements[i]),
                    $"long edge {edge.Sender}->{edge.Receiver} crosses node {i}");
            }
        }
    }

    private static int[] Ranks(WorkflowLayoutProblem problem)
    {
        var rank = new int[problem.Nodes.Count];
        for (var pass = 0; pass < problem.Nodes.Count; pass++)
        {
            var changed = false;
            foreach (var edge in problem.Edges)
            {
                var next = rank[edge.Sender] + 1;
                if (next <= rank[edge.Receiver]) continue;
                rank[edge.Receiver] = next;
                changed = true;
            }

            if (!changed) break;
        }

        return rank;
    }

    private static bool SegmentHitsRect(
        double x1, double y1, double x2, double y2, WorkflowLayoutPlacement node)
    {
        var dx = x2 - x1;
        var dy = y2 - y1;
        var t0 = 0d;
        var t1 = 1d;

        if (!Clip(-dx, x1 - node.X)) return false;
        if (!Clip(dx, node.X + node.Width - x1)) return false;
        if (!Clip(-dy, y1 - node.Y)) return false;
        if (!Clip(dy, node.Y + node.Height - y1)) return false;
        return t1 - t0 > 1e-9;

        bool Clip(double denominator, double numerator)
        {
            if (Math.Abs(denominator) < 1e-12) return numerator >= 0;
            var t = numerator / denominator;
            if (denominator < 0)
            {
                if (t > t1) return false;
                if (t > t0) t0 = t;
            }
            else
            {
                if (t < t0) return false;
                if (t < t1) t1 = t;
            }

            return true;
        }
    }
}
