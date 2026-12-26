using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Test.WorkflowSystem;

[TestClass]
public class UndoStandardTests
{
    private static Exception Capture(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            return ex;
        }

        Assert.Fail("Expected an exception.");
        return null!;
    }

    private static NodeDefaultViewModel AddNode(TreeDefaultViewModel tree, double x = 0d, double y = 0d)
    {
        var node = new NodeDefaultViewModel { Anchor = new Anchor(x, y, 0), Size = new Size(100, 60) };
        tree.GetHelper().CreateNode(node);
        return node;
    }

    private static SlotDefaultViewModel AddSlot(NodeDefaultViewModel node, SlotChannel channel, double x = 0d)
    {
        var slot = new SlotDefaultViewModel { Parent = node, Channel = channel, Anchor = new Anchor(x, 0, 0) };
        node.Slots.Add(slot);
        return slot;
    }

    [TestMethod]
    public void Submit_AfterUndo_ClearsRedoBranch()
    {
        var tree = new TreeDefaultViewModel();
        var state = 0;
        tree.StandardSubmit(new ActionPair(() => state = 1, () => state = 0));
        tree.StandardSubmit(new ActionPair(() => state = 2, () => state = 1));
        tree.StandardUndo();
        Assert.AreEqual(1, state);

        tree.StandardSubmit(new ActionPair(() => state = 3, () => state = 1));
        Assert.AreEqual(3, state);

        tree.StandardRedo();
        Assert.AreEqual(3, state, "a new submitted action must discard the old redo branch");
        tree.StandardUndo();
        Assert.AreEqual(1, state);
    }

    [TestMethod]
    public void Submit_Failure_PropagatesAndLeavesBothStacksUnchanged()
    {
        var tree = new TreeDefaultViewModel();
        var state = 0;
        tree.StandardSubmit(new ActionPair(() => state = 1, () => state = 0));
        tree.StandardUndo();
        Assert.AreEqual(0, state);

        var failure = Capture(() =>
            tree.StandardSubmit(new ActionPair(
                () => throw new InvalidOperationException("redo failed"),
                () => state = -1)));
        Assert.IsInstanceOfType<InvalidOperationException>(failure);
        Assert.AreEqual("redo failed", failure.Message);
        Assert.AreEqual(0, state);

        tree.StandardRedo();
        Assert.AreEqual(1, state, "a failed submit must preserve the previous redo branch");
        tree.StandardUndo();
        Assert.AreEqual(0, state);
    }

    [TestMethod]
    public void UndoAndRedo_Failure_KeepThePairOnItsStackAndPropagate()
    {
        var tree = new TreeDefaultViewModel();
        var value = 0;
        var failUndo = true;
        var failRedo = false;
        tree.StandardSubmit(new ActionPair(
            () => { if (failRedo) throw new InvalidOperationException("redo failed"); value = 1; },
            () => { if (failUndo) throw new InvalidOperationException("undo failed"); value = 0; }));

        var undoFailure = Capture(() => tree.StandardUndo());
        Assert.IsInstanceOfType<InvalidOperationException>(undoFailure);
        Assert.AreEqual("undo failed", undoFailure.Message);
        Assert.AreEqual(1, value);

        failUndo = false;
        tree.StandardUndo();
        Assert.AreEqual(0, value);

        failRedo = true;
        var redoFailure = Capture(() => tree.StandardRedo());
        Assert.IsInstanceOfType<InvalidOperationException>(redoFailure);
        Assert.AreEqual("redo failed", redoFailure.Message);
        Assert.AreEqual(0, value);

        failRedo = false;
        tree.StandardRedo();
        Assert.AreEqual(1, value);
    }

    [TestMethod]
    public void EmptyStacks_AreNoOp()
    {
        var tree = new TreeDefaultViewModel();

        tree.StandardUndo();
        tree.StandardRedo();
    }

    [TestMethod]
    public void Connection_WithSameDirectionCleanup_IsOneUndoableStep()
    {
        var tree = new TreeDefaultViewModel();
        var a = AddNode(tree, 0, 0);
        var b = AddNode(tree, 200, 0);
        var aOut1 = AddSlot(a, SlotChannel.MultipleBoth, 10);
        var aOut2 = AddSlot(a, SlotChannel.MultipleBoth, 20);
        var bIn1 = AddSlot(b, SlotChannel.MultipleBoth, 110);
        var bIn2 = AddSlot(b, SlotChannel.MultipleBoth, 120);

        tree.GetHelper().SendConnection(aOut1);
        tree.GetHelper().ReceiveConnection(bIn1);
        Assert.AreEqual(1, tree.Links.Count);
        var oldLink = tree.Links[0];

        tree.GetHelper().SendConnection(aOut2);
        tree.GetHelper().ReceiveConnection(bIn2);
        Assert.AreEqual(1, tree.Links.Count);
        var newLink = tree.Links[0];
        Assert.AreNotSame(oldLink, newLink);

        tree.StandardUndo();
        Assert.AreEqual(1, tree.Links.Count, "one connect gesture must undo cleanup and the new link together");
        Assert.AreSame(oldLink, tree.Links[0]);

        tree.StandardRedo();
        Assert.AreEqual(1, tree.Links.Count);
        Assert.AreSame(newLink, tree.Links[0]);
    }

    [TestMethod]
    public void Connection_WithSenderChannelCleanup_IsOneUndoableStep()
    {
        var tree = new TreeDefaultViewModel();
        var a = AddNode(tree, 0, 0);
        var b = AddNode(tree, 200, 0);
        var c = AddNode(tree, 400, 0);
        var aOut = AddSlot(a, SlotChannel.OneTarget, 10);
        var bIn = AddSlot(b, SlotChannel.MultipleBoth, 110);
        var cIn = AddSlot(c, SlotChannel.MultipleBoth, 310);

        tree.GetHelper().SendConnection(aOut);
        tree.GetHelper().ReceiveConnection(bIn);
        Assert.AreEqual(1, tree.Links.Count);
        var oldLink = tree.Links[0];

        tree.GetHelper().SendConnection(aOut);
        tree.GetHelper().ReceiveConnection(cIn);
        Assert.AreEqual(1, tree.Links.Count);
        var newLink = tree.Links[0];
        Assert.AreNotSame(oldLink, newLink);

        tree.StandardUndo();
        Assert.AreEqual(1, tree.Links.Count);
        Assert.AreSame(oldLink, tree.Links[0]);

        tree.StandardRedo();
        Assert.AreEqual(1, tree.Links.Count);
        Assert.AreSame(newLink, tree.Links[0]);
    }

    [TestMethod]
    public void SetChannel_WithoutLinkRemoval_AddsNoHistory()
    {
        var tree = new TreeDefaultViewModel();
        var node = AddNode(tree);
        var slot = AddSlot(node, SlotChannel.MultipleBoth);

        tree.StandardClearHistory();
        slot.GetHelper().SetChannel(SlotChannel.OneSource);
        Assert.AreEqual(SlotChannel.OneSource, slot.Channel);

        tree.StandardUndo();
        Assert.AreEqual(SlotChannel.OneSource, slot.Channel, "a pure channel assignment is runtime state, not an undo entry");
    }

    [TestMethod]
    public void SetChannel_WithLinkRemoval_IsOneAtomicUndoableStep()
    {
        var tree = new TreeDefaultViewModel();
        var a = AddNode(tree, 0, 0);
        var b = AddNode(tree, 200, 0);
        var c = AddNode(tree, 400, 0);
        var aOut = AddSlot(a, SlotChannel.MultipleBoth, 10);
        var bIn = AddSlot(b, SlotChannel.MultipleBoth, 110);
        var cIn = AddSlot(c, SlotChannel.MultipleBoth, 310);

        tree.GetHelper().SendConnection(aOut);
        tree.GetHelper().ReceiveConnection(bIn);
        tree.GetHelper().SendConnection(aOut);
        tree.GetHelper().ReceiveConnection(cIn);
        Assert.AreEqual(2, tree.Links.Count);
        var links = new List<ILinkComponent>(tree.Links);

        tree.StandardClearHistory();
        aOut.GetHelper().SetChannel(SlotChannel.OneSource);

        Assert.AreEqual(SlotChannel.OneSource, aOut.Channel);
        Assert.AreEqual(0, tree.Links.Count);

        tree.StandardUndo();
        Assert.AreEqual(SlotChannel.MultipleBoth, aOut.Channel);
        Assert.AreEqual(2, tree.Links.Count);
        Assert.IsTrue(tree.Links.Contains(links[0]));
        Assert.IsTrue(tree.Links.Contains(links[1]));

        tree.StandardUndo();
        Assert.AreEqual(SlotChannel.MultipleBoth, aOut.Channel, "the channel change and both link removals are one step");
        Assert.AreEqual(2, tree.Links.Count);
    }

    [TestMethod]
    public void NodeMoveGesture_CommitsNetDisplacementAsOneStep()
    {
        var tree = new TreeDefaultViewModel();
        var node = AddNode(tree, 10, 20);
        tree.StandardClearHistory();

        var gesture = NodeMoveGesture.Begin(tree, node);
        Assert.IsNotNull(gesture);
        node.GetHelper().Move(new Offset(30, 40));
        Assert.IsTrue(gesture.Commit());

        Assert.AreEqual(40, node.GetWorldAnchor().Horizontal);
        Assert.AreEqual(60, node.GetWorldAnchor().Vertical);

        tree.StandardUndo();
        Assert.AreEqual(10, node.GetWorldAnchor().Horizontal);
        Assert.AreEqual(20, node.GetWorldAnchor().Vertical);

        tree.StandardRedo();
        Assert.AreEqual(40, node.GetWorldAnchor().Horizontal);
        Assert.AreEqual(60, node.GetWorldAnchor().Vertical);

        Assert.IsFalse(gesture.Commit(), "a closed gesture must not submit a second step");
    }

    [TestMethod]
    public void NodeMoveGesture_ZeroNetDisplacement_AddsNoHistory()
    {
        var tree = new TreeDefaultViewModel();
        var node = AddNode(tree, 10, 20);
        tree.StandardClearHistory();

        var gesture = NodeMoveGesture.Begin(tree, node);
        Assert.IsNotNull(gesture);
        node.GetHelper().Move(new Offset(30, 40));
        node.GetHelper().Move(new Offset(-30, -40));
        Assert.IsFalse(gesture.Commit());

        tree.StandardUndo();
        Assert.AreEqual(10, node.GetWorldAnchor().Horizontal);
        Assert.AreEqual(20, node.GetWorldAnchor().Vertical);
    }

    [TestMethod]
    public void NodeMoveGesture_Group_UndoesEveryMovedNodeTogether()
    {
        var tree = new TreeDefaultViewModel();
        var a = AddNode(tree, 10, 20);
        var b = AddNode(tree, 100, 200);
        tree.StandardClearHistory();

        var gesture = NodeMoveGesture.Begin(tree, new[] { a, b });
        a.GetHelper().Move(new Offset(15, 25));
        b.GetHelper().Move(new Offset(15, 25));
        Assert.IsTrue(gesture.Commit());

        tree.StandardUndo();
        Assert.AreEqual(10, a.GetWorldAnchor().Horizontal);
        Assert.AreEqual(20, a.GetWorldAnchor().Vertical);
        Assert.AreEqual(100, b.GetWorldAnchor().Horizontal);
        Assert.AreEqual(200, b.GetWorldAnchor().Vertical);
    }
}
