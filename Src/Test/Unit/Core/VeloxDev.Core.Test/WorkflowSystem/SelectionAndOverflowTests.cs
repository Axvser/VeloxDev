using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Test.WorkflowSystem;

[TestClass]
public class SelectionAndOverflowTests
{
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
    public void Selection_SingleChannel_StoresAttachedNodesAndStaysActiveForOneNode()
    {
        var tree = new TreeDefaultViewModel();
        var a = AddNode(tree);
        var b = AddNode(tree, 200, 0);
        var detached = new NodeDefaultViewModel { Anchor = new Anchor(0, 0, 0), Size = new Size(10, 10) };
        var selection = WorkflowSelection.For(tree);

        Assert.AreEqual(2, selection.Set(new[] { a, detached, a, b }));
        Assert.AreEqual(2, selection.Count);
        Assert.IsTrue(selection.IsActive);
        Assert.IsTrue(selection.IsSelected(a));
        Assert.IsFalse(selection.IsSelected(detached));
        Assert.AreSame(selection, WorkflowSelection.For(tree));

        var changed = 0;
        selection.Changed += (_, _) => changed++;
        Assert.AreEqual(1, selection.Set(new[] { a }));
        Assert.AreEqual(1, selection.Count);
        Assert.IsTrue(selection.IsActive, "one selected node is still an active group selection");
        Assert.AreEqual(1, changed);
        Assert.AreEqual(1, selection.Set(new[] { a }), "same membership returns the unchanged count");
        Assert.AreEqual(1, changed, "same membership does not raise Changed");
    }

    [TestMethod]
    public void Selection_ReconcilesRemovalResetParentChangeAndDelete()
    {
        var tree = new TreeDefaultViewModel();
        var a = AddNode(tree);
        var b = AddNode(tree, 200, 0);
        var c = AddNode(tree, 400, 0);
        var selection = WorkflowSelection.For(tree);
        var removed = new List<INodeComponent>();
        selection.MemberRemoved += (_, node) => removed.Add(node);

        selection.Set(new[] { a, b });
        tree.Nodes.Remove(b);
        Assert.AreEqual(1, selection.Count);
        Assert.IsTrue(selection.IsSelected(a));
        CollectionAssert.Contains(removed, b);

        // Replacing Nodes resets the channel.
        selection.Set(new[] { a });
        tree.Nodes = new System.Collections.ObjectModel.ObservableCollection<INodeComponent> { c };
        Assert.AreEqual(0, selection.Count);

        // Parent leaving the tree removes the member.
        c.Parent = tree;
        tree.Nodes.Add(c);
        selection.Set(new[] { c });
        c.Parent = null;
        Assert.AreEqual(0, selection.Count);

        // Deleted event removes the member even before the collection changes.
        var d = AddNode(tree, 600, 0);
        selection.Set(new[] { d });
        d.StandardDelete();
        Assert.IsFalse(selection.IsSelected(d));
    }

    [TestMethod]
    public void Selection_BoundsFollowAnchorSizeAndScale()
    {
        var tree = new TreeDefaultViewModel();
        var a = AddNode(tree, 10, 20);
        var b = AddNode(tree, 100, 200);
        var selection = WorkflowSelection.For(tree);
        selection.Set(new[] { a, b });

        var bounds = selection.GetBounds(5);
        Assert.AreEqual(5, bounds.Horizontal);
        Assert.AreEqual(15, bounds.Vertical);
        Assert.AreEqual(200, bounds.Width);
        Assert.AreEqual(250, bounds.Height);

        var boundsChanged = 0;
        selection.BoundsChanged += (_, _) => boundsChanged++;
        var before = boundsChanged;
        a.Anchor = new Anchor(20, 20, 0);
        Assert.IsTrue(boundsChanged > before);
        before = boundsChanged;
        a.Size = new Size(150, 60);
        Assert.IsTrue(boundsChanged > before);
        before = boundsChanged;
        tree.Layout.Scale = new Scale(0.5, 0.5);
        Assert.IsTrue(boundsChanged > before);
    }

    [TestMethod]
    public void Selection_RemoveFromAny_ClearsAcrossTrees()
    {
        var first = new TreeDefaultViewModel();
        var second = new TreeDefaultViewModel();
        var a = AddNode(first);
        var b = AddNode(second, 100, 0);
        WorkflowSelection.For(first).Set(new[] { a });
        WorkflowSelection.For(second).Set(new[] { b });

        Assert.AreEqual(2, WorkflowSelection.RemoveFromAny(new[] { a, b }));
        Assert.AreEqual(0, WorkflowSelection.For(first).Count);
        Assert.AreEqual(0, WorkflowSelection.For(second).Count);
    }

    [TestMethod]
    public void EscapePreset_CancelsActiveStepFirstThenClearsSelection()
    {
        var tree = new TreeDefaultViewModel();
        var a = AddNode(tree);
        var b = AddNode(tree, 200, 0);
        var selection = WorkflowSelection.For(tree);
        selection.Set(new[] { a, b });
        var input = WorkflowInput.For(tree);
        input.EnableEscapePreset();

        var stepActive = true;
        var steps = 0;
        using var scope = input.PushCancelScope(() =>
        {
            if (!stepActive) return false;
            steps++;
            stepActive = false;
            return true;
        });

        Assert.AreEqual(EscapePresetAction.CancelledStep, input.ApplyEscapePreset());
        Assert.AreEqual(1, steps);
        Assert.AreEqual(2, selection.Count, "cancelling the current step does not clear the selection");

        Assert.AreEqual(EscapePresetAction.ClearedSelection, input.ApplyEscapePreset());
        Assert.AreEqual(0, selection.Count);
        Assert.AreEqual(EscapePresetAction.None, input.ApplyEscapePreset());
    }

    [TestMethod]
    public void EscapePreset_RoutesEscapeKeyOnlyOnceAndSkipsRepeats()
    {
        var tree = new TreeDefaultViewModel();
        var a = AddNode(tree);
        var selection = WorkflowSelection.For(tree);
        selection.Set(new[] { a });
        var input = WorkflowInput.For(tree);
        input.EnableEscapePreset();

        var repeat = new KeyDownEventArgs(InputKey.Escape, 27, InputModifiers.None, isRepeat: true, null, tree, new WorkflowEventHandle());
        input.Route(repeat);
        Assert.AreEqual(1, selection.Count, "auto-repeat must not consume the preset");

        var down = new KeyDownEventArgs(InputKey.Escape, 27, InputModifiers.None, isRepeat: false, null, tree, new WorkflowEventHandle());
        input.Route(down);
        Assert.AreEqual(0, selection.Count);
    }

    [TestMethod]
    public void EscapePreset_CancelsAnInFlightConnectionDrag()
    {
        var tree = new TreeDefaultViewModel();
        var a = AddNode(tree);
        var b = AddNode(tree, 200, 0);
        var outSlot = AddSlot(a, SlotChannel.MultipleBoth, 10);
        AddSlot(b, SlotChannel.MultipleBoth, 110);
        var input = WorkflowInput.For(tree);
        input.EnableEscapePreset();

        tree.GetHelper().SendConnection(outSlot);
        Assert.AreSame(outSlot, input.ConnectionSender);

        Assert.AreEqual(EscapePresetAction.CancelledStep, input.ApplyEscapePreset());
        Assert.IsNull(input.ConnectionSender);
        Assert.AreEqual(0, tree.Links.Count);
    }

    [TestMethod]
    public void Overflow_DefaultDetector_DrivesOnlyWhenElementEntersEdgeRegion()
    {
        var tree = new TreeDefaultViewModel();
        var layout = tree.Layout;
        layout.OriginSize = new Size(1920, 1080);
        var host = new FakeScrollHost(layout);
        var input = WorkflowInput.For(tree);
        input.ScrollHost = host;

        // Element in the middle of the [0, 200] viewport: no region hit, no scroll or expansion.
        var result = input.RequestOverflow(new SurfaceOverflowContext
        {
            ExpectedViewport = new Viewport(70, 70, 50, 50),
            Actions = SurfaceOverflowActions.ExpandCanvas | SurfaceOverflowActions.Scroll,
        });
        Assert.IsFalse(result.Changed);
        Assert.AreEqual(0d, host.HorizontalOffset, 1e-6);
        Assert.AreEqual(0d, host.VerticalOffset, 1e-6);
        Assert.AreEqual(0, host.ExpandCalls);

        // Element overflows the right edge by a full 10% (20px) band: first smoothed drive is 0.25,
        // so the 0.25 × 200 × 0.02 = 1 step moves one whole unit on X only.
        input.ResetOverflowDrive();
        var right = new SurfaceOverflowContext
        {
            ExpectedViewport = new Viewport(200, 70, 20, 20),
            Actions = SurfaceOverflowActions.ExpandCanvas | SurfaceOverflowActions.Scroll,
        };
        result = input.RequestOverflow(right);
        Assert.IsTrue(result.Changed);
        Assert.AreEqual(1d, host.HorizontalOffset, 1e-6);
        Assert.AreEqual(0d, host.VerticalOffset, 1e-6);

        // Staying in the region accelerates smoothly across signals.
        result = input.RequestOverflow(right);
        Assert.IsTrue(result.Changed);
        Assert.AreEqual(3d, host.HorizontalOffset, 1e-6);
        Assert.AreEqual(0d, host.VerticalOffset, 1e-6);
    }

    [TestMethod]
    public void Overflow_QuantizedHost_SnapsScrollAndViewportToOffsetGrid()
    {
        var tree = new TreeDefaultViewModel();
        var layout = tree.Layout;
        layout.OriginSize = new Size(1920, 1080);
        var host = new FakeScrollHost(layout);
        var input = WorkflowInput.For(tree);
        input.ScrollHost = host;
        input.ResetOverflowDrive();

        var context = new SurfaceOverflowContext
        {
            ExpectedViewport = new Viewport(200, 70, 20, 20),
            Actions = SurfaceOverflowActions.ExpandCanvas | SurfaceOverflowActions.Scroll,
        };
        var first = input.RequestOverflow(context);
        Assert.IsTrue(first.Changed);
        Assert.AreEqual(1d, host.HorizontalOffset, 1e-9, "the 1px first step lands on the default 1-unit offset grid");
        Assert.AreEqual(host.HorizontalOffset, first.ScrollX, 1e-9);
        Assert.AreEqual(first.ScrollX - layout.ActualOffset.Horizontal, first.Viewport.Horizontal, 1e-9);

        var second = input.AdvanceOverflow();
        Assert.IsTrue(second.Changed);
        Assert.AreEqual(3d, host.HorizontalOffset, 1e-9, "the next 1.75px step advances the host offset to 3");
        Assert.AreEqual(host.HorizontalOffset, second.ScrollX, 1e-9);
        Assert.AreEqual(host.HorizontalOffset - first.ScrollX,
            second.Viewport.Horizontal - first.Viewport.Horizontal, 1e-9,
            "viewport delta used by followers equals the real quantized scroll delta");
        input.ClearOverflowRequest();
    }

    [TestMethod]
    public void Overflow_RegionDrive_ExpandsCanvasBeforeScrolling()
    {
        var tree = new TreeDefaultViewModel();
        var layout = tree.Layout;
        layout.OriginSize = new Size(1920, 1080);
        var host = new FakeScrollHost(layout) { HorizontalOffset = 1720d };
        var input = WorkflowInput.For(tree);
        input.ScrollHost = host;
        input.ResetOverflowDrive();

        var result = input.RequestOverflow(new SurfaceOverflowContext
        {
            ExpectedViewport = new Viewport(1920, 70, 20, 20),
            Actions = SurfaceOverflowActions.ExpandCanvas | SurfaceOverflowActions.Scroll,
        });
        Assert.IsTrue(result.Changed);
        Assert.IsTrue(result.Expanded);
        Assert.AreEqual(1, host.ExpandCalls);
        Assert.AreEqual(0.15d * 1920d, layout.PositiveOffset.Horizontal, 1e-6);
        Assert.AreEqual(1721d, host.HorizontalOffset, 1e-6);
    }

    [TestMethod]
    public void Overflow_RegionDrive_ExpandsNegativeCoverBeforeScrolling()
    {
        var tree = new TreeDefaultViewModel();
        var layout = tree.Layout;
        layout.OriginSize = new Size(1920, 1080);
        var host = new FakeScrollHost(layout);
        var input = WorkflowInput.For(tree);
        input.ScrollHost = host;
        input.ResetOverflowDrive();

        var result = input.RequestOverflow(new SurfaceOverflowContext
        {
            ExpectedViewport = new Viewport(-20, 70, 20, 20),
            Actions = SurfaceOverflowActions.ExpandCanvas | SurfaceOverflowActions.Scroll,
        });
        Assert.IsTrue(result.Expanded);
        Assert.AreEqual(0.15d * 1920d, layout.NegativeOffset.Horizontal, 1e-6);
        Assert.AreEqual(1, host.ExpandCalls);
        Assert.AreEqual(287d, host.HorizontalOffset, 1e-6);
    }

    [TestMethod]
    public void Overflow_CustomRegionDetector_ControlsDriveAndReceivesCoreObjects()
    {
        var tree = new TreeDefaultViewModel();
        var layout = tree.Layout;
        layout.OriginSize = new Size(1920, 1080);
        var host = new FakeScrollHost(layout) { HorizontalOffset = 100d, VerticalOffset = 50d };
        var input = WorkflowInput.For(tree);
        input.ScrollHost = host;
        var detector = new DelegateDetector((context, target) => new SurfaceOverflowRegion(-1d, 0d));
        input.OverflowRegionDetector = detector;
        input.ResetOverflowDrive();

        var context = new SurfaceOverflowContext
        {
            ExpectedViewport = new Viewport(70, 70, 50, 50),
            Actions = SurfaceOverflowActions.ExpandCanvas | SurfaceOverflowActions.Scroll,
        };
        var result = input.RequestOverflow(context);
        Assert.IsTrue(result.Changed);
        Assert.IsNotNull(detector.LastContext);
        Assert.AreEqual(context.ExpectedViewport, detector.LastContext!.ExpectedViewport);
        Assert.AreSame(context.Context, detector.LastContext.Context);
        Assert.AreSame(tree, detector.LastTarget.Tree);
        Assert.AreSame(host, detector.LastTarget.ScrollHost);
        Assert.AreSame(input, detector.LastTarget.Input);
        Assert.AreEqual(99d, host.HorizontalOffset, 1e-6);
        Assert.AreEqual(50d, host.VerticalOffset, 1e-6, "undriven axis keeps its offset");

        // Resetting clears the smoothed drive: the next signal starts from the same first-step amount.
        input.ResetOverflowDrive();
        result = input.RequestOverflow(context);
        Assert.IsTrue(result.Changed);
        Assert.AreEqual(98d, host.HorizontalOffset, 1e-6);
    }

    [TestMethod]
    public void Overflow_ActiveRequest_ContinuesOnAdvanceUntilCleared()
    {
        var tree = new TreeDefaultViewModel();
        var layout = tree.Layout;
        layout.OriginSize = new Size(1920, 1080);
        var host = new FakeScrollHost(layout);
        var input = WorkflowInput.For(tree);
        input.ScrollHost = host;
        input.ResetOverflowDrive();
        var stepped = 0;
        input.OverflowStepped += (_, _) => stepped++;

        var result = input.RequestOverflow(new SurfaceOverflowContext
        {
            ExpectedViewport = new Viewport(200, 70, 20, 20),
            Actions = SurfaceOverflowActions.ExpandCanvas | SurfaceOverflowActions.Scroll,
        });
        Assert.IsTrue(result.Changed);
        Assert.AreEqual(1, stepped);
        var first = host.HorizontalOffset;

        result = input.AdvanceOverflow();
        Assert.IsTrue(result.Changed);
        Assert.IsTrue(host.HorizontalOffset > first, "the active request keeps detecting and driving on later ticks");
        Assert.AreEqual(2, stepped);

        input.ClearOverflowRequest();
        var afterClear = host.HorizontalOffset;
        result = input.AdvanceOverflow();
        Assert.IsFalse(result.Changed);
        Assert.AreEqual(afterClear, host.HorizontalOffset, 1e-6);
    }

    [TestMethod]
    public void Overflow_CustomHandler_ReceivesContextAndCoreObjects()
    {
        var tree = new TreeDefaultViewModel();
        var host = new FakeScrollHost(tree.Layout);
        var input = WorkflowInput.For(tree);
        input.ScrollHost = host;
        var context = new SurfaceOverflowContext
        {
            Context = "group",
            ExpectedViewport = new Viewport(10, 20, 30, 40),
            Actions = SurfaceOverflowActions.Scroll,
        };

        SurfaceOverflowContext? seenContext = null;
        SurfaceOverflowTarget seenTarget = default;
        var handler = new DelegateHandler((ctx, target) =>
        {
            seenContext = ctx;
            seenTarget = target;
            return SurfaceOverflowResult.None;
        });

        var result = input.RequestOverflow(context, handler);
        Assert.IsFalse(result.Changed);
        Assert.AreSame(context, seenContext);
        Assert.AreSame(tree, seenTarget.Tree);
        Assert.AreSame(tree.Layout, seenTarget.Layout);
        Assert.AreSame(host, seenTarget.ScrollHost);
        Assert.AreSame(input, seenTarget.Input);
        Assert.AreSame(input.Scroller, seenTarget.Scroller);
        Assert.AreSame(input.Surface, seenTarget.Surface);
    }
}
