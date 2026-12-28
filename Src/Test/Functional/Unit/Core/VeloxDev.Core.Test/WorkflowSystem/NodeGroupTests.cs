using System.Collections.Generic;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Snapshots;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Test.WorkflowSystem;

[TestClass]
public class NodeGroupTests
{
    [TestMethod]
    public void SelectGroup_ViewportIsSnapshotAndIgnoresMarginForMembership()
    {
        var (tree, a, b, _, _, _, _, _, _, _) = BuildThreeNodeTree();

        var group = tree.SelectGroup(new Viewport(0, 0, 120, 80), margin: 100);

        Assert.AreEqual(1, group.Count);
        Assert.AreSame(a, group.Nodes[0]);
        Assert.AreEqual(100, group.Margin);
        Assert.AreEqual(new Viewport(-90, -80, 300, 250), group.Bounds);

        b.Anchor = new Anchor(20, 20, 0);
        Assert.AreEqual(1, group.Count);
        var result = group.Fork(new Offset(0, 0));
        Assert.AreEqual(1, result.Nodes.Count);
        Assert.AreEqual("a", ((SnapshotNode)result.Nodes[0]).Tag);
    }

    [TestMethod]
    public void DeleteNodes_DeletesAllAndUndoesInOneStep()
    {
        var (tree, a, b, c, aOut, bIn, link, bOut, cIn, external) = BuildThreeNodeTree();

        var group = tree.SelectGroup(new INodeComponent[] { a, b });
        var deleted = group.Delete();

        Assert.AreEqual(2, deleted);
        Assert.AreEqual(1, tree.Nodes.Count);
        Assert.AreSame(c, tree.Nodes[0]);
        Assert.AreEqual(0, tree.Links.Count);
        Assert.IsNull(a.Parent);
        Assert.IsNull(b.Parent);
        Assert.IsNull(aOut.Parent);
        Assert.IsNull(bIn.Parent);

        tree.StandardUndo();

        Assert.AreEqual(3, tree.Nodes.Count);
        Assert.AreSame(a, tree.Nodes[0]);
        Assert.AreSame(b, tree.Nodes[1]);
        Assert.AreSame(c, tree.Nodes[2]);
        Assert.AreEqual(2, tree.Links.Count);
        Assert.IsTrue(tree.Links.Contains(link));
        Assert.IsTrue(tree.Links.Contains(external));
        Assert.AreSame(a, aOut.Parent);
        Assert.AreSame(b, bIn.Parent);
        Assert.AreSame(b, bOut.Parent);
        Assert.AreSame(c, cIn.Parent);
        Assert.IsTrue(aOut.Targets.Contains(bIn));
        Assert.IsTrue(bOut.Targets.Contains(cIn));

        tree.StandardRedo();

        Assert.AreEqual(1, tree.Nodes.Count);
        Assert.AreSame(c, tree.Nodes[0]);
        Assert.AreEqual(0, tree.Links.Count);
    }

    [TestMethod]
    public void DeleteNodes_SkipsVetoedNodeAndStillDeletesTheRest()
    {
        var (tree, a, b, c, _, _, _, _, _, external) = BuildThreeNodeTree();
        ((INodeEvents)b.GetHelper()).Deleting += (_, e) => e.Handle.PreventDefault = true;

        var group = tree.SelectGroup(new INodeComponent[] { a, b });
        var deleted = group.Delete();

        Assert.AreEqual(1, deleted);
        Assert.AreEqual(2, tree.Nodes.Count);
        Assert.AreSame(b, tree.Nodes[0]);
        Assert.AreSame(c, tree.Nodes[1]);
        Assert.AreEqual(1, tree.Links.Count);
        Assert.IsTrue(tree.Links.Contains(external));

        tree.StandardUndo();

        Assert.AreEqual(3, tree.Nodes.Count);
        Assert.AreSame(a, tree.Nodes[0]);
        Assert.AreSame(b, tree.Nodes[1]);
        Assert.AreSame(c, tree.Nodes[2]);
        Assert.AreEqual(2, tree.Links.Count);
    }

    [TestMethod]
    public void Move_MovesAttachedNodesAndSkipsVetoes()
    {
        var (tree, a, b, _, _, _, _, _, _, _) = BuildThreeNodeTree();
        ((INodeEvents)b.GetHelper()).Moving += (_, e) => e.Handle.PreventDefault = true;

        var group = tree.SelectGroup(new INodeComponent[] { a, b });
        var moved = group.Move(new Offset(25, -10));

        Assert.AreEqual(1, moved);
        Assert.AreEqual(35, a.Anchor.Horizontal);
        Assert.AreEqual(10, a.Anchor.Vertical);
        Assert.AreEqual(150, b.Anchor.Horizontal);
        Assert.AreEqual(30, b.Anchor.Vertical);
        Assert.AreEqual(new Viewport(35, 10, 195, 60), group.Bounds);
    }

    [TestMethod]
    public void Move_TranslatesInCollapsedFrame_AtNonUnitScale()
    {
        var tree = new TreeDefaultViewModel();
        tree.Layout.Scale = new Scale(2, 2);
        var node = new NodeDefaultViewModel { Anchor = new Anchor(200, 400, 0), Size = new Size(100, 60) };
        node.Parent = tree;
        tree.Nodes.Add(node);

        var group = tree.SelectGroup(new INodeComponent[] { node });
        var moved = group.Move(new Offset(10, 5));

        Assert.AreEqual(1, moved);
        Assert.AreEqual(220, node.GetWorldAnchor().Horizontal);
        Assert.AreEqual(410, node.GetWorldAnchor().Vertical);
        Assert.AreEqual(110, node.Anchor.Horizontal);
        Assert.AreEqual(205, node.Anchor.Vertical);
    }

    [TestMethod]
    public void Move_AndBounds_AtNonUnitScale_StayWithinPerNodeAllocationBudget()
    {
        var tree = new TreeDefaultViewModel();
        tree.Layout.Scale = new Scale(2, 2);
        var nodes = new List<INodeComponent>();
        for (var index = 0; index < 32; index++)
        {
            var node = new NodeDefaultViewModel
            {
                Anchor = new Anchor(200 + (index * 10), 400, 0),
                Size = new Size(100, 60),
            };
            node.Parent = tree;
            tree.Nodes.Add(node);
            nodes.Add(node);
        }

        var group = tree.SelectGroup(nodes);
        group.Move(new Offset(1, 1));

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 10; index++) group.Move(new Offset(1, 1));
        var moveBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 100; index++) _ = group.Bounds;
        var boundsBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.IsTrue(
            moveBytes / 10 <= nodes.Count * 160L,
            $"moving 32 nodes allocated {moveBytes / 10} bytes per tick");
        Assert.IsTrue(
            boundsBytes <= 256,
            $"reading group bounds 100 times allocated {boundsBytes} bytes");
        Assert.AreEqual(111, group.Bounds.Horizontal, 0.001, "collapsed bounds follow the world move");
    }

    [TestMethod]
    public void Fork_OffsetKeepsMarginCancelled_AndUsesCanvasLocalCoordinates()
    {
        var (tree, a, b, _, _, _, _, _, _, _) = BuildThreeNodeTree();
        a.Anchor = new Anchor(10, 20, 3);
        b.Anchor = new Anchor(150, 30, 5);
        var group = tree.SelectGroup(new INodeComponent[] { a, b }, margin: 8);

        var result = group.Fork(new Offset(80, 40));

        Assert.AreEqual(2, result.Nodes.Count);
        Assert.AreEqual(1, result.Links.Count);
        Assert.AreEqual(90, result.Nodes[0].Anchor.Horizontal);
        Assert.AreEqual(60, result.Nodes[0].Anchor.Vertical);
        Assert.AreEqual(3, result.Nodes[0].Anchor.Layer);
        Assert.AreEqual(230, result.Nodes[1].Anchor.Horizontal);
        Assert.AreEqual(70, result.Nodes[1].Anchor.Vertical);
        Assert.AreEqual(5, result.Nodes[1].Anchor.Layer);
    }

    [TestMethod]
    public void Fork_AnchorPlacesExpandedBoundsAndIgnoresAnchorLayer()
    {
        var (tree, a, b, _, _, _, _, _, _, _) = BuildThreeNodeTree();
        a.Anchor = new Anchor(10, 20, 3);
        b.Anchor = new Anchor(150, 30, 5);
        var group = tree.SelectGroup(new INodeComponent[] { a, b }, margin: 8);

        var result = group.Fork(new Anchor(1000, 500, 7));

        Assert.AreEqual(1008, result.Nodes[0].Anchor.Horizontal);
        Assert.AreEqual(508, result.Nodes[0].Anchor.Vertical);
        Assert.AreEqual(3, result.Nodes[0].Anchor.Layer);
        Assert.AreEqual(1148, result.Nodes[1].Anchor.Horizontal);
        Assert.AreEqual(518, result.Nodes[1].Anchor.Vertical);
        Assert.AreEqual(5, result.Nodes[1].Anchor.Layer);
    }

    [TestMethod]
    public void Fork_AnchorTranslatesInCollapsedFrame_AtNonUnitScale()
    {
        var tree = new TreeDefaultViewModel();
        tree.Layout.Scale = new Scale(2, 2);
        var node = new NodeDefaultViewModel { Anchor = new Anchor(200, 400, 4), Size = new Size(100, 60) };
        node.Parent = tree;
        tree.Nodes.Add(node);
        var group = tree.SelectGroup(new INodeComponent[] { node }, margin: 10);

        var offsetResult = group.Fork(new Offset(30, 15));
        Assert.AreEqual(260, offsetResult.Nodes[0].GetWorldAnchor().Horizontal);
        Assert.AreEqual(430, offsetResult.Nodes[0].GetWorldAnchor().Vertical);
        Assert.AreEqual(4, offsetResult.Nodes[0].GetWorldAnchor().Layer);

        var anchorResult = group.Fork(new Anchor(50, 60, 9));
        Assert.AreEqual(120, anchorResult.Nodes[0].GetWorldAnchor().Horizontal);
        Assert.AreEqual(140, anchorResult.Nodes[0].GetWorldAnchor().Vertical);
        Assert.AreEqual(4, anchorResult.Nodes[0].GetWorldAnchor().Layer);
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
