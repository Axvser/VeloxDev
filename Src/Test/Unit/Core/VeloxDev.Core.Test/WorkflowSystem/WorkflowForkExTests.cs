using System.Collections.Generic;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Snapshots;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Test.WorkflowSystem;

[TestClass]
public class WorkflowForkExTests
{
    [TestMethod]
    public void Fork_CopiesIntersectingNodesAndInternalLinks_Only()
    {
        var (tree, a, b, c, aOut, bIn, link, bOut, cIn, external) = BuildThreeNodeTree();

        var result = tree.Fork(new Viewport(0, 0, 300, 200), new Viewport(1000, 500, 300, 200));

        Assert.AreEqual(2, result.Nodes.Count);
        Assert.AreEqual(1, result.Links.Count);
        Assert.AreEqual(5, tree.Nodes.Count);
        Assert.AreEqual(3, tree.Links.Count);

        var clonedA = (SnapshotNode)result.Nodes[0];
        var clonedB = (SnapshotNode)result.Nodes[1];
        Assert.AreEqual("a", clonedA.Tag);
        Assert.AreEqual("b", clonedB.Tag);
        Assert.AreSame(tree, clonedA.Parent);
        Assert.AreSame(tree, clonedB.Parent);
        Assert.AreEqual(1010, clonedA.Anchor.Horizontal);
        Assert.AreEqual(520, clonedA.Anchor.Vertical);
        Assert.AreEqual(100, clonedA.Size.Width);
        Assert.AreEqual(50, clonedA.Size.Height);
        Assert.AreEqual(1150, clonedB.Anchor.Horizontal);
        Assert.AreEqual(530, clonedB.Anchor.Vertical);

        Assert.AreEqual(1, clonedA.Slots.Count);
        Assert.AreEqual(2, clonedB.Slots.Count);
        Assert.AreEqual(SlotChannel.OneTarget, clonedA.Slots[0].Channel);
        Assert.AreEqual(SlotChannel.OneSource, clonedB.Slots[0].Channel);

        var clonedLink = result.Links[0];
        Assert.AreSame(clonedA.Slots[0], clonedLink.Sender);
        Assert.AreSame(clonedB.Slots[0], clonedLink.Receiver);
        Assert.AreSame(clonedLink, tree.LinksMap[clonedLink.Sender][clonedLink.Receiver]);
        Assert.IsTrue(clonedLink.Sender.Targets.Contains(clonedLink.Receiver));
        Assert.IsTrue(clonedLink.Receiver.Sources.Contains(clonedLink.Sender));
        Assert.IsFalse(result.Nodes.Contains(c));
        Assert.IsFalse(result.Links.Contains(external));
    }

    [TestMethod]
    public void Fork_ExplicitNodes_IgnoresOtherNodesInsideTheirBounds()
    {
        var (tree, a, b, c, _, _, _, _, _, _) = BuildThreeNodeTree();
        c.Anchor = new Anchor(60, 30, 0);
        c.Size = new Size(40, 30);

        var group = tree.SelectGroup(new INodeComponent[] { a, b });
        var result = group.Fork(new Anchor(1000, 500));

        Assert.AreEqual(2, result.Nodes.Count);
        Assert.AreEqual(1, result.Links.Count);
        Assert.AreEqual("a", ((SnapshotNode)result.Nodes[0]).Tag);
        Assert.AreEqual("b", ((SnapshotNode)result.Nodes[1]).Tag);
        Assert.AreEqual(1000, result.Nodes[0].Anchor.Horizontal);
        Assert.AreEqual(500, result.Nodes[0].Anchor.Vertical);
        Assert.AreEqual(1140, result.Nodes[1].Anchor.Horizontal);
        Assert.AreEqual(510, result.Nodes[1].Anchor.Vertical);
        Assert.IsFalse(result.Nodes.Contains(c));
    }

    [TestMethod]
    public void Fork_IsOneUndoableStep()
    {
        var (tree, _, _, _, _, _, _, _, _, _) = BuildThreeNodeTree();
        var result = tree.Fork(new Viewport(0, 0, 300, 200), new Viewport(1000, 500, 300, 200));

        tree.StandardUndo();

        Assert.AreEqual(3, tree.Nodes.Count);
        Assert.AreEqual(2, tree.Links.Count);
        Assert.IsFalse(tree.Nodes.Contains(result.Nodes[0]));
        Assert.IsFalse(tree.Links.Contains(result.Links[0]));
        Assert.IsNull(result.Nodes[0].Parent);

        tree.StandardRedo();

        Assert.AreEqual(5, tree.Nodes.Count);
        Assert.AreEqual(3, tree.Links.Count);
        Assert.IsTrue(tree.Nodes.Contains(result.Nodes[0]));
        Assert.IsTrue(tree.Links.Contains(result.Links[0]));
        Assert.AreSame(tree, result.Nodes[0].Parent);
    }

    [TestMethod]
    public void Fork_EmptySource_ReturnsNothing()
    {
        var (tree, _, _, _, _, _, _, _, _, _) = BuildThreeNodeTree();

        var result = tree.Fork(new Viewport(1000, 1000, 50, 50), new Viewport(2000, 2000, 50, 50));

        Assert.AreEqual(0, result.Nodes.Count);
        Assert.AreEqual(0, result.Links.Count);
        Assert.AreEqual(3, tree.Nodes.Count);
        Assert.AreEqual(2, tree.Links.Count);
    }

    [TestMethod]
    public void Fork_TranslatesInCollapsedFrame_AtNonUnitScale()
    {
        var tree = new TreeDefaultViewModel();
        tree.Layout.Scale = new Scale(2, 2);
        var node = new NodeDefaultViewModel { Anchor = new Anchor(200, 400, 0), Size = new Size(100, 60) };
        node.Parent = tree;
        tree.Nodes.Add(node);

        var result = tree.Fork(new Viewport(90, 190, 100, 80), new Viewport(140, 215, 100, 80));

        Assert.AreEqual(1, result.Nodes.Count);
        Assert.AreEqual(300, result.Nodes[0].GetWorldAnchor().Horizontal);
        Assert.AreEqual(450, result.Nodes[0].GetWorldAnchor().Vertical);
        Assert.AreEqual(150, result.Nodes[0].Anchor.Horizontal);
        Assert.AreEqual(225, result.Nodes[0].Anchor.Vertical);
    }

    private static (
        TreeDefaultViewModel Tree,
        SnapshotNode A,
        SnapshotNode B,
        SnapshotNode C,
        SlotDefaultViewModel AOut,
        SlotDefaultViewModel BIn,
        LinkDefaultViewModel Link,
        SlotDefaultViewModel BOut,
        SlotDefaultViewModel CIn,
        LinkDefaultViewModel External) BuildThreeNodeTree()
    {
        var tree = new TreeDefaultViewModel();
        var a = new SnapshotNode { Tag = "a", Anchor = new Anchor(10, 20, 0), Size = new Size(100, 50) };
        var b = new SnapshotNode { Tag = "b", Anchor = new Anchor(150, 30, 0), Size = new Size(80, 40) };
        var c = new SnapshotNode { Tag = "c", Anchor = new Anchor(500, 500, 0), Size = new Size(100, 100) };
        a.Parent = tree;
        b.Parent = tree;
        c.Parent = tree;
        tree.Nodes.Add(a);
        tree.Nodes.Add(b);
        tree.Nodes.Add(c);

        var aOut = new SlotDefaultViewModel { Parent = a, Channel = SlotChannel.OneTarget };
        a.Slots.Add(aOut);
        var bIn = new SlotDefaultViewModel { Parent = b, Channel = SlotChannel.OneSource };
        b.Slots.Add(bIn);
        var bOut = new SlotDefaultViewModel { Parent = b, Channel = SlotChannel.OneTarget };
        b.Slots.Add(bOut);
        var cIn = new SlotDefaultViewModel { Parent = c, Channel = SlotChannel.OneSource };
        c.Slots.Add(cIn);

        var link = new LinkDefaultViewModel { Sender = aOut, Receiver = bIn, IsVisible = true };
        AddLink(tree, link);
        var external = new LinkDefaultViewModel { Sender = bOut, Receiver = cIn, IsVisible = true };
        AddLink(tree, external);

        return (tree, a, b, c, aOut, bIn, link, bOut, cIn, external);
    }

    private static void AddLink(ITreeComponent tree, ILinkComponent link)
    {
        tree.Links.Add(link);
        if (!tree.LinksMap.TryGetValue(link.Sender, out var targets))
        {
            targets = new Dictionary<ISlotComponent, ILinkComponent>();
            tree.LinksMap[link.Sender] = targets;
        }
        targets[link.Receiver] = link;
        link.Sender.Targets.Add(link.Receiver);
        link.Receiver.Sources.Add(link.Sender);
    }
}
