using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using Easel.Visuals;
using Easel.Controls;
using VeloxDev.AdapterTestKit;
using VeloxDev.WinForms.Headless.Tests.Infrastructure;
using VeloxDev.WorkflowSystem;
using DrawingPointF = System.Drawing.PointF;
using VeloxDev.WorkflowSystem.AttachedBehaviors;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WinForms.Headless.Tests.Tests;

// The surface is a single VisualHost whose named parts are visual elements. Zoom is the shared collapse factor on
// the tree's layout; ViewPool materializes Helper.VisibleItems; input is routed to Core in collapsed canvas-local
// coordinates.
[STATestClass]
public sealed class WorkflowSurfaceHeadlessTests
{
    [TestMethod]
    public void Attach_PublishesTheLayoutAndTheDecoratorOffsets()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        Assert.AreEqual(1d, WorkflowSurfaceBehavior.GetZoom(surface.View.SurfaceView), 1e-9);
        Assert.AreEqual(
            graph.Tree.Layout.ActualOffset.Horizontal,
            surface.View.GridDecorator.ContentOffsetX,
            1e-9,
            "the decorator must receive the canvas content offset");
        Assert.AreEqual(
            graph.Tree.Layout.ActualOffset.Vertical,
            surface.View.GridDecorator.ContentOffsetY,
            1e-9);
    }

    [TestMethod]
    public void CtrlWheelZoom_KeepsTheWorldPointUnderTheViewportCenter()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);
        var viewer = surface.View.ScrollViewer;
        var center = new PointF(viewer.ViewportWidth / 2f, viewer.ViewportHeight / 2f);

        var before = WorkflowSurfaceBehavior.SurfaceToWorld(surface.View.SurfaceView, center);
        WorkflowSurfaceBehavior.ProcessWheel(surface.View.SurfaceView, center, 120, Keys.Control);
        surface.Render();
        var after = WorkflowSurfaceBehavior.SurfaceToWorld(surface.View.SurfaceView, center);

        Assert.AreEqual(1d / 1.1d, graph.Tree.Layout.Scale.Horizontal, 1e-6, "wheel-up zooms in through Scale");
        Assert.AreEqual(1.1d, WorkflowSurfaceBehavior.GetZoom(surface.View.SurfaceView), 1e-6);
        Assert.AreEqual(before.X, after.X, 1e-3, "the point under the viewport center must stay fixed");
        Assert.AreEqual(before.Y, after.Y, 1e-3);
    }

    [TestMethod]
    public void WorldToSurface_RoundTripsThroughSurfaceToWorld()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        var world = new PointF(123.5f, 67.25f);
        var surfacePoint = WorkflowSurfaceBehavior.WorldToSurface(surface.View.SurfaceView, world);
        var back = WorkflowSurfaceBehavior.SurfaceToWorld(surface.View.SurfaceView, surfacePoint);

        Assert.AreEqual(world.X, back.X, 1e-3);
        Assert.AreEqual(world.Y, back.Y, 1e-3);
    }

    [TestMethod]
    public void SetWorldViewport_RoundTripsThroughTheHelper()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        WorkflowSurfaceBehavior.SetWorldViewport(surface.View.SurfaceView, new Offset(150d, 90d));

        var world = WorkflowSurfaceBehavior.GetWorldViewport(surface.View.SurfaceView);
        Assert.AreEqual(150d, world.Horizontal, 1e-3);
        Assert.AreEqual(90d, world.Vertical, 1e-3);
        Assert.AreEqual(150d, graph.Tree.Helper.Viewport.Horizontal, 1e-3);
        Assert.AreEqual(90d, graph.Tree.Helper.Viewport.Vertical, 1e-3);
    }

    [TestMethod]
    public void FirstCanvasDrag_ScrollsBeforeTheRelease()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);
        var before = surface.View.ScrollViewer.HorizontalOffset;

        surface.Press(new PointF(780f, 580f));
        surface.View.RaiseHostMouseMove(700, 580);

        var during = surface.View.ScrollViewer.HorizontalOffset;
        Assert.AreNotEqual(before, during,
            "the first canvas drag must move the scroll offset before the mouse is released");

        surface.View.RaiseHostMouseUp(700, 580);
    }

    [TestMethod]
    public void SetWorldViewport_UpdatesTheScrollOffsetAndWorldViewport()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        WorkflowSurfaceBehavior.SetWorldViewport(surface.View.SurfaceView, new Offset(24d, 36d));

        Assert.AreEqual(24d, surface.View.ScrollViewer.HorizontalOffset, 1e-3);
        Assert.AreEqual(36d, surface.View.ScrollViewer.VerticalOffset, 1e-3);
        Assert.AreEqual(24d, WorkflowSurfaceBehavior.GetWorldViewport(surface.View.SurfaceView).Horizontal, 1e-3);
    }

    [TestMethod]
    public void Refresh_WritesTheViewport()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        WorkflowSurfaceBehavior.Refresh(surface.View.SurfaceView);

        Assert.IsTrue(graph.Tree.Helper.Viewport.Width > 0d);
        Assert.IsTrue(graph.Tree.Helper.Viewport.Height > 0d);
        var world = WorkflowSurfaceBehavior.GetWorldViewport(surface.View.SurfaceView);
        Assert.AreEqual(world.Horizontal, graph.Tree.Helper.Viewport.Horizontal, 1e-9);
        Assert.AreEqual(world.Vertical, graph.Tree.Helper.Viewport.Vertical, 1e-9);
    }

    [TestMethod]
    public void Scroll_WritesTheViewport()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        var before = graph.Tree.Helper.Viewport.Vertical;
        surface.ScrollBy(0d, -120d);

        Assert.IsTrue(
            graph.Tree.Helper.Viewport.Vertical > before,
            "a wheel notch down must move the viewport down the world");
    }

    [TestMethod]
    public void Disabling_ClearsTheScroller()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        Assert.IsNotNull(WorkflowInput.For(graph.Tree).Scroller);

        WorkflowSurfaceBehavior.SetIsEnabled(surface.View.SurfaceView, false);

        Assert.IsNull(WorkflowInput.For(graph.Tree).Scroller);
    }

    [TestMethod]
    public void Disabling_PersistsTheWorldViewport()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        WorkflowSurfaceBehavior.SetWorldViewport(surface.View.SurfaceView, new Offset(120d, 80d));
        WorkflowSurfaceBehavior.SetIsEnabled(surface.View.SurfaceView, false);

        Assert.AreEqual(120d, graph.Tree.Layout.ViewportOffset.Horizontal, 1e-3);
        Assert.AreEqual(80d, graph.Tree.Layout.ViewportOffset.Vertical, 1e-3);
    }

    [TestMethod]
    public void ViewportRestore_IsAppliedAfterAttach()
    {
        var graph = TestGraph.Create();
        graph.Tree.Layout.ViewportOffset = new Offset(150d, 90d);

        using var surface = new WinFormsHeadlessSurface(graph);
        surface.Render();

        var world = WorkflowSurfaceBehavior.GetWorldViewport(surface.View.SurfaceView);
        Assert.AreEqual(150d, world.Horizontal, 1d);
        Assert.AreEqual(90d, world.Vertical, 1d);
        Assert.AreEqual(150d, graph.Tree.Helper.Viewport.Horizontal, 1d);
        Assert.AreEqual(90d, graph.Tree.Helper.Viewport.Vertical, 1d);
    }

    [TestMethod]
    public void DataContextSwap_RebindsTheTreeAfterAttach()
    {
        var first = TestGraph.Create();
        var second = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(first);

        // The host's data context is the tree's only source; swapping it must rebind the pooled views after the
        // queued flush.
        surface.View.DataContext = second.Tree;
        Application.DoEvents();
        surface.Render();
        surface.Render();

        Assert.IsNotNull(surface.View.ViewFor(second.Left), "the new tree's nodes must be pooled");
        Assert.IsNull(surface.View.ViewFor(first.Left), "the old tree's views must leave the canvas");
    }

    [TestMethod]
    public void DataContextNull_DetachesTheTree()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        surface.View.DataContext = null;
        Application.DoEvents();
        surface.Render();

        Assert.IsNull(surface.View.ViewFor(graph.Left), "clearing the data context must detach the tree");
    }

    [TestMethod]
    public void Refresh_KeepsTheDataContextAndTheViewport()
    {
        var graph = TestGraph.Create();
        graph.Tree.Layout.ViewportOffset = new Offset(150d, 90d);

        using var surface = new WinFormsHeadlessSurface(graph);
        surface.Render();
        WorkflowSurfaceBehavior.Refresh(surface.View.SurfaceView);
        Application.DoEvents();
        surface.Render();

        Assert.AreSame(
            graph.Tree,
            surface.View.DataContext,
            "the engine must not clear or rewrite the host's data context");
        var world = WorkflowSurfaceBehavior.GetWorldViewport(surface.View.SurfaceView);
        Assert.AreEqual(150d, world.Horizontal, 1d);
        Assert.AreEqual(90d, world.Vertical, 1d);
    }

    [TestMethod]
    public void Virtualization_ExcludesNodesOutsideTheViewport()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        Assert.IsTrue(graph.Tree.Helper.VisibleItems.Contains(graph.Left));
        Assert.IsTrue(graph.Tree.Helper.VisibleItems.Contains(graph.Right));
        Assert.IsFalse(
            graph.Tree.Helper.VisibleItems.Contains(graph.Far),
            "the far node is outside the 800x600 viewport and must not be visible");

        WorkflowSurfaceBehavior.SetWorldViewport(surface.View.SurfaceView, new Offset(6000d, 4000d));
        surface.Render();

        Assert.IsTrue(
            graph.Tree.Helper.VisibleItems.Contains(graph.Far),
            "scrolling onto the far node must bring it into the visible set");
        Assert.IsFalse(
            graph.Tree.Helper.VisibleItems.Contains(graph.Left),
            "the near nodes must leave the visible set once the viewport moves away");
    }

    [TestMethod]
    public void ViewPool_MaterializesExactlyTheVisibleItems()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        var visible = graph.Tree.GetHelper().VisibleItems;
        Assert.IsTrue(visible.Count > 0);
        Assert.AreEqual(
            visible.Count,
            surface.View.Canvas.Children.Count,
            "the pool must materialize exactly one view for each visible item");

        var nodeView = surface.View.ViewFor(graph.Left);
        Assert.IsNotNull(nodeView, "the left node must have a pooled view");
        Assert.AreSame(graph.Left, nodeView!.DataContext);

        var linkView = surface.View.ViewFor(graph.Link!);
        Assert.IsNotNull(linkView, "the link must have its own pooled view");
        Assert.IsTrue(
            surface.View.Canvas.Children.IndexOf(linkView!) < surface.View.Canvas.Children.IndexOf(nodeView),
            "links sit below the node cards");
    }


    [TestMethod]
    public void LinkView_KeepsTheCanvasSizeAfterANodeMoves()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);
        var linkView = surface.View.ViewFor(graph.Link!);
        Assert.IsNotNull(linkView);
        Assert.AreEqual(surface.View.Canvas.Bounds.Width, linkView!.Bounds.Width, 1d,
            "the link uses the canvas width, not a fixed box");

        var anchor = graph.Left.Anchor;
        graph.Left.Anchor = new Anchor(anchor.Horizontal + 80d, anchor.Vertical + 40d, anchor.Layer);
        surface.Render();

        Assert.AreSame(graph.Link, linkView.DataContext, "moving a node keeps the pooled link view");
        Assert.AreEqual(surface.View.Canvas.Bounds.Width, linkView.Bounds.Width, 1d,
            "the link keeps the canvas width after a node move");
        Assert.IsTrue(linkView.Visibility == Easel.Controls.Visibility.Visible);
    }

    [TestMethod]
    public void LinkView_PublishesTheCurveTheSurfaceHitTests()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);
        var link = graph.Link!;

        var curve = link.HitTarget()?.Curve;
        Assert.IsNotNull(curve, "the per-link view must publish the curve it drew");

        Assert.AreEqual(graph.LeftOutput.Anchor.Horizontal, curve!.XAt(0), 1d);
        Assert.AreEqual(graph.LeftOutput.Anchor.Vertical, curve.YAt(0), 1d);
        Assert.AreEqual(graph.RightInput.Anchor.Horizontal, curve.XAt(curve.Count - 1), 1d);
        Assert.AreEqual(graph.RightInput.Anchor.Vertical, curve.YAt(curve.Count - 1), 1d);

        var mid = curve.PointAtLength(curve.Length / 2d);
        Assert.AreSame(
            link,
            graph.Tree.HitTestVisibleLinks(mid.X, mid.Y),
            "a point on the published curve must resolve to that link");
    }

    [TestMethod]
    public void LinkCurve_FollowsANodeAnchorChange()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);
        var link = graph.Link!;

        var before = link.HitTarget()?.Curve;
        Assert.IsNotNull(before);

        var anchor = graph.Left.Anchor;
        graph.Left.Anchor = new Anchor(anchor.Horizontal + 50d, anchor.Vertical, anchor.Layer);

        // The node view moves through its binding; the slot anchors are re-measured during layout, which also
        // republishes the curves.
        surface.Render();

        var after = link.HitTarget()?.Curve;
        Assert.IsNotNull(after);
        Assert.AreEqual(before!.XAt(0) + 50d, after!.XAt(0), 1d);
        Assert.AreEqual(before.YAt(0), after.YAt(0), 1d);
    }


    [TestMethod]
    public void HorizontalWheel_MovesXNotY_AndShiftWheelUsesTheSameAxis()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);
        var point = new DrawingPointF(400f, 300f);
        var beforeX = surface.View.ScrollViewer.HorizontalOffset;
        var beforeY = surface.View.ScrollViewer.VerticalOffset;

        surface.View.ProcessPointerHWheel(point, -120);
        surface.Render();
        var afterHorizontalX = surface.View.ScrollViewer.HorizontalOffset;
        var afterHorizontalY = surface.View.ScrollViewer.VerticalOffset;
        Assert.AreNotEqual(beforeX, afterHorizontalX, "a horizontal wheel scrolls horizontally");
        Assert.AreEqual(beforeY, afterHorizontalY, 1d, "a horizontal wheel does not scroll vertically");

        WorkflowSurfaceBehavior.ProcessWheel(surface.View.SurfaceView, point, 120, Keys.Shift);
        surface.Render();
        Assert.AreNotEqual(afterHorizontalX, surface.View.ScrollViewer.HorizontalOffset,
            "Shift+wheel moves the same horizontal axis");
        Assert.AreEqual(afterHorizontalY, surface.View.ScrollViewer.VerticalOffset, 1d);
    }

    [TestMethod]
    public void CorePressAndRelease_ReachTheNodeUnderThePointer()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        var leftCenter = NodeCenter(graph.Left);
        surface.Press(surface.WorldToSurface(leftCenter));
        Assert.AreSame(graph.Left, WorkflowInput.For(graph.Tree).PointerTarget,
            "the press must reach Core with the node under it");

        var rightCenter = NodeCenter(graph.Right);
        surface.Release(surface.WorldToSurface(rightCenter));
        Assert.AreSame(graph.Right, WorkflowInput.For(graph.Tree).PointerTarget,
            "the release must be resolved at its own position, not the press's");
    }

    [TestMethod]
    public void Locate_MovesTheViewport()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        var node = graph.Far;
        var viewer = surface.View.ScrollViewer;
        var expectedX = node.Anchor.Horizontal + (node.Size.Width / 2d) - (viewer.ViewportWidth / 2d);
        var expectedY = node.Anchor.Vertical + (node.Size.Height / 2d) - (viewer.ViewportHeight / 2d);

        Assert.IsNotNull(WorkflowInput.For(graph.Tree).Navigator, "an attached surface registers a navigator");
        Assert.IsTrue(node.Locate());
        surface.Render();

        var world = WorkflowSurfaceBehavior.GetWorldViewport(surface.View.SurfaceView);
        Assert.AreEqual(expectedX, world.Horizontal, 1d,
            "the far node's center must land at the viewport center");
        Assert.AreEqual(expectedY, world.Vertical, 1d);
        Assert.AreEqual(expectedX, graph.Tree.Helper.Viewport.Horizontal, 1d);
        Assert.AreEqual(expectedY, graph.Tree.Helper.Viewport.Vertical, 1d);
    }

    [TestMethod]
    public void ScrollBars_AppearOnlyOnTheAxisWhoseCanvasOverflows()
    {
        var graph = TestGraph.CreateLoad(4, 1);
        graph.Tree.Layout.OriginSize = new VeloxDev.WorkflowSystem.Size(1200, 100);
        graph.Tree.Layout.ActualSize = new VeloxDev.WorkflowSystem.Size(1200, 100);

        using var surface = new WinFormsHeadlessSurface(graph);
        surface.Render();

        var viewer = surface.View.ScrollViewer;
        Assert.AreEqual(Visibility.Visible, viewer.HorizontalScrollBar!.Visibility,
            "the canvas is wider than the viewport");
        Assert.AreEqual(Visibility.Collapsed, viewer.VerticalScrollBar!.Visibility,
            "the canvas fits vertically; only the horizontal bar takes its 12 px strip");
        Assert.AreEqual(0d, viewer.MaxVerticalOffset, 0.5d);
    }

    [TestMethod]
    public void ScrollBars_FollowTheCanvasExtentAndStopAtTheContentEdge()
    {
        var graph = TestGraph.CreateLoad(4, 1);
        graph.Tree.Layout.OriginSize = new VeloxDev.WorkflowSystem.Size(1920, 1080);
        graph.Tree.Layout.ActualSize = new VeloxDev.WorkflowSystem.Size(1920, 1080);

        using var surface = new WinFormsHeadlessSurface(graph);
        surface.View.GridDecorator.RulerBand = 28d;
        WorkflowSurfaceBehavior.Refresh(surface.View.SurfaceView);
        surface.Render();

        var viewer = surface.View.ScrollViewer;
        var vertical = viewer.VerticalScrollBar!;
        var horizontal = viewer.HorizontalScrollBar!;
        Assert.AreEqual(1920f, viewer.ExtentWidth, 0.5f, "the canvas extent is the layout's ActualSize");
        Assert.AreEqual(1080f, viewer.ExtentHeight, 0.5f);
        Assert.AreEqual(0f, viewer.HorizontalOffset, 0.1f, "the initial offset matches the bar at zero");
        Assert.AreEqual(0f, viewer.VerticalOffset, 0.1f);
        var verticalMaximum = vertical.Maximum;
        var horizontalMaximum = horizontal.Maximum;
        var canvasHeight = surface.View.Canvas.Height;
        var canvasWidth = surface.View.Canvas.Width;

        // 轨道按下跳到条尾后，按住连发不能把内容范围再撑大。
        var verticalPress = vertical.PointToSurface(
            new DrawingPointF(vertical.Bounds.Width - 4f, vertical.Bounds.Height - 20f));
        surface.Press(verticalPress);
        surface.Render();
        var repeat = typeof(Easel.Visuals.Controls.ScrollBar).GetMethod(
            "RepeatPageForTest",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        for (var tick = 0; tick < 3; tick++)
        {
            repeat.Invoke(vertical, null);
            surface.Render();
        }

        Assert.AreEqual(verticalMaximum, viewer.MaxVerticalOffset, 0.5d,
            "the page press reaches the content end instead of growing the world bounds");
        Assert.AreEqual(verticalMaximum, vertical.Maximum, 0.5d);
        Assert.AreEqual(verticalMaximum, vertical.Value, 0.5d);
        Assert.AreEqual(canvasHeight, surface.View.Canvas.Height, 0.5d);
        surface.Release(vertical.PointToSurface(new DrawingPointF(-40f, -40f)));

        var horizontalPress = horizontal.PointToSurface(
            new DrawingPointF(horizontal.Bounds.Width - 20f, horizontal.Bounds.Height - 4f));
        surface.Press(horizontalPress);
        surface.Render();
        for (var tick = 0; tick < 3; tick++)
        {
            repeat.Invoke(horizontal, null);
            surface.Render();
        }

        Assert.AreEqual(horizontalMaximum, viewer.MaxHorizontalOffset, 0.5d);
        Assert.AreEqual(horizontalMaximum, horizontal.Maximum, 0.5d);
        Assert.AreEqual(horizontalMaximum, horizontal.Value, 0.5d);
        Assert.AreEqual(canvasWidth, surface.View.Canvas.Width, 0.5d);
        surface.Release(horizontal.PointToSurface(new DrawingPointF(-40f, -40f)));
    }

    [TestMethod]
    public void ScrollBarTrackPress_JumpsToThePointerAndStaysPutWhileHeld()
    {
        var graph = TestGraph.CreateLoad(4, 1);
        graph.Tree.Layout.ActualSize = new VeloxDev.WorkflowSystem.Size(1920, 1080);
        graph.Tree.Layout.OriginSize = new VeloxDev.WorkflowSystem.Size(1920, 1080);

        using var surface = new WinFormsHeadlessSurface(graph);
        surface.View.GridDecorator.RulerBand = 28d;
        WorkflowSurfaceBehavior.Refresh(surface.View.SurfaceView);
        surface.Render();

        var viewer = surface.View.ScrollViewer;
        var bar = viewer.VerticalScrollBar!;
        const float ArrowLength = 12f;
        var trackLength = bar.Bounds.Height - (2f * ArrowLength);
        var thumbLength = (float)(trackLength * viewer.ViewportHeight / (bar.Maximum + viewer.ViewportHeight));
        var travel = trackLength - thumbLength;
        var pressY = ArrowLength + thumbLength + 10f;
        Assert.IsTrue(pressY < bar.Bounds.Height - ArrowLength, "the test point is on the track below the thumb");
        var expected = Math.Clamp(((pressY - ArrowLength) - (thumbLength / 2f)) / travel * bar.Maximum, 0d, bar.Maximum);
        var canvasHeight = surface.View.Canvas.Height;

        var press = bar.PointToSurface(new DrawingPointF(bar.Bounds.Width - 5f, pressY));
        Assert.IsTrue(surface.Press(press), "the press lands on the track");
        surface.Render();

        Assert.AreEqual(expected, (double)viewer.VerticalOffset, Math.Max(1.5d, bar.Maximum * 0.02),
            "the press centers the thumb on the pointer");
        Assert.AreEqual(canvasHeight, surface.View.Canvas.Height, 0.5f, "the press does not grow the content");

        var held = bar.Value;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 450)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }

        surface.Render();
        Assert.AreEqual(held, bar.Value, 0.01d, "holding still does not repeat the jump");
        Assert.AreEqual(expected, (double)viewer.VerticalOffset, Math.Max(1.5d, bar.Maximum * 0.02));
        surface.Release(bar.PointToSurface(new DrawingPointF(-40f, -40f)));
    }

    [TestMethod]
    public void ScrollBarThumbDrag_FollowsThePointerWithTheRulerBand()
    {
        var graph = TestGraph.CreateLoad(4, 1);
        graph.Tree.Layout.ActualSize = new VeloxDev.WorkflowSystem.Size(1920, 1080);
        graph.Tree.Layout.OriginSize = new VeloxDev.WorkflowSystem.Size(1920, 1080);

        using var surface = new WinFormsHeadlessSurface(graph);
        surface.View.GridDecorator.RulerBand = 28d;
        WorkflowSurfaceBehavior.Refresh(surface.View.SurfaceView);
        surface.Render();

        var viewer = surface.View.ScrollViewer;
        var bar = viewer.VerticalScrollBar!;
        const float ArrowLength = 12f;
        var trackLength = bar.Bounds.Height - (2f * ArrowLength);
        var thumbLength = (float)(trackLength * viewer.ViewportHeight / (bar.Maximum + viewer.ViewportHeight));
        var travel = trackLength - thumbLength;
        Assert.IsGreaterThan(0f, travel, "the thumb leaves travel room");
        var canvasHeight = surface.View.Canvas.Height;
        var maximum = bar.Maximum;
        var startY = ArrowLength + (thumbLength / 2f);

        surface.Press(bar.PointToSurface(new DrawingPointF(bar.Bounds.Width - 4f, startY)));
        surface.MoveTo(bar.PointToSurface(new DrawingPointF(bar.Bounds.Width - 4f, startY + (travel / 2f))));
        surface.Render();

        Assert.AreEqual(maximum / 2d, (double)viewer.VerticalOffset, Math.Max(2d, maximum * 0.03),
            "dragging half of the thumb travel scrolls half of the range");
        Assert.AreEqual(canvasHeight, surface.View.Canvas.Height, 0.5f,
            "dragging inside the range does not grow the content");

        Thread.Sleep(25);
        surface.MoveTo(bar.PointToSurface(new DrawingPointF(bar.Bounds.Width - 4f, startY + travel)));
        surface.Render();
        Assert.AreEqual(maximum, (double)viewer.VerticalOffset, Math.Max(2d, maximum * 0.03),
            "the drag reaches the content end");
        Assert.AreEqual(canvasHeight, surface.View.Canvas.Height, 0.5f,
            "reaching the content end does not extend the world bounds");
        surface.Release(bar.PointToSurface(new DrawingPointF(-40f, -40f)));
    }

    [TestMethod]
    public void ScrollBarDrag_ReleasedOutsideThroughHostMouseUp_EndsTheDrag()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);
        surface.Render();

        var bar = surface.View.ScrollViewer.VerticalScrollBar;
        Assert.IsNotNull(bar, "the default chrome must expose the vertical scrollbar");
        Assert.AreEqual(Visibility.Visible, bar.Visibility);

        // 拇指顶部按下再沿条带拖动：值开始跟随，拖动已经建立（顶端 12px 是箭头区）。
        var press = bar.PointToSurface(new DrawingPointF(bar.Bounds.Width - 5f, 20f));
        Assert.IsTrue(surface.Press(press), "the press must land on the thumb");
        surface.MoveTo(new DrawingPointF(press.X, press.Y + 24f));
        var dragged = bar.Value;
        Assert.IsTrue(dragged > 0d, "dragging the thumb must scroll");

        // 条带外松开：宿主的 MouseUp 订阅先于 ProcessPointerUp 运行。
        var outside = bar.PointToSurface(new DrawingPointF(-40f, 20f));
        surface.View.RaiseHostMouseUp((int)outside.X, (int)outside.Y);

        // 松开后只剩悬停；值不能再被后续移动事件带着走。
        surface.MoveTo(bar.PointToSurface(new DrawingPointF(bar.Bounds.Width - 5f, 40f)));
        Assert.AreEqual(dragged, bar.Value, 1e-9, "releasing outside the bar must end the drag");
    }

    [TestMethod]
    public void CoordinateHelpers_RoundTripAtNonUnitScale()
    {
        var graph = TestGraph.Create();
        graph.Tree.Layout.Scale = new Scale(0.5, 0.5);
        using var surface = new WinFormsHeadlessSurface(graph);
        surface.Render();

        var world = new PointF(123.5f, 67.25f);
        var surfacePoint = WorkflowSurfaceBehavior.WorldToSurface(surface.View.SurfaceView, world);
        var back = WorkflowSurfaceBehavior.SurfaceToWorld(surface.View.SurfaceView, surfacePoint);
        Assert.AreEqual(world.X, back.X, 1e-2);
        Assert.AreEqual(world.Y, back.Y, 1e-2);

        var transform = surface.View.Canvas.Transform!;
        Assert.AreEqual(1f, transform.Elements[0], 1e-4, "the canvas transform is a pure translation");
        Assert.AreEqual(0f, transform.Elements[1], 1e-4, "zoom lives in Layout.Scale, not in the canvas matrix");
    }

    [TestMethod]
    public void SetWorldViewport_AtNonUnitScale_ScrollsInCollapsedSpace()
    {
        var graph = TestGraph.Create();
        graph.Tree.Layout.Scale = new Scale(2d, 2d);
        using var surface = new WinFormsHeadlessSurface(graph);
        surface.Render();

        WorkflowSurfaceBehavior.SetWorldViewport(surface.View.SurfaceView, new Offset(1000d, 500d));
        surface.Render();

        var layout = graph.Tree.Layout;
        Assert.AreEqual(500d + layout.ActualOffset.Horizontal, surface.View.ScrollViewer.HorizontalOffset, 1d,
            "world 1000 at Scale 2 is collapsed 500; scroll = collapsed + ActualOffset");
        Assert.AreEqual(250d + layout.ActualOffset.Vertical, surface.View.ScrollViewer.VerticalOffset, 1d);
        var world = WorkflowSurfaceBehavior.GetWorldViewport(surface.View.SurfaceView);
        Assert.AreEqual(1000d, world.Horizontal, 1d, "reads convert the collapsed viewport back to world");
        Assert.AreEqual(500d, world.Vertical, 1d);
        Assert.AreEqual(500d, graph.Tree.Helper.Viewport.Horizontal, 1d,
            "Core's viewport is the collapsed canvas-local frame");
    }

    [TestMethod]
    public void NodeDrag_AtNonUnitScale_ConvertsTheCollapsedDeltaThroughScale()
    {
        var graph = TestGraph.Create();
        graph.Tree.Layout.Scale = new Scale(0.5, 0.5);
        using var surface = new WinFormsHeadlessSurface(graph);
        surface.Render();

        var worldBefore = graph.Left.GetWorldAnchor();
        var collapsed = graph.Left.Anchor;
        var press = surface.View.Canvas.PointToSurface(new PointF(
            (float)(collapsed.Horizontal + 20d), (float)(collapsed.Vertical + 8d)));
        var move = new PointF(press.X + 35f, press.Y + 25f);

        Assert.IsTrue(surface.Press(press), "the press must land on the collapsed node's drag band");
        Assert.IsTrue(surface.MoveTo(move));
        Assert.IsTrue(surface.Release(move));

        var worldAfter = graph.Left.GetWorldAnchor();
        Assert.AreEqual(worldBefore.Horizontal + 17.5d, worldAfter.Horizontal, 1d,
            "a 35 px collapsed delta moves the world by 35 * Scale");
        Assert.AreEqual(worldBefore.Vertical + 12.5d, worldAfter.Vertical, 1d);
    }

    [TestMethod]
    public void MovingANode_KeepsPaintDamageLocalInsteadOfRepaintingTheCanvas()
    {
        var graph = TestGraph.Create(connect: false);
        using var surface = new WinFormsHeadlessSurface(graph);
        surface.Render();
        var canvasWidth = surface.View.Canvas.Bounds.Width;
        var host = (VisualHost)surface.View;
        var damageFullField = typeof(VisualHost)
            .GetField("_damageFull", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var damageField = typeof(VisualHost)
            .GetField("_damage", BindingFlags.Instance | BindingFlags.NonPublic)!;
        damageFullField.SetValue(host, false);
        damageField.SetValue(host, Rectangle.Empty);

        var anchor = graph.Left.Anchor;
        graph.Left.Anchor = new Anchor(anchor.Horizontal + 30d, anchor.Vertical, anchor.Layer);
        surface.View.FindElementAt(new PointF(1f, 1f));

        var damageFull = (bool)damageFullField.GetValue(host)!;
        var damage = (Rectangle)damageField.GetValue(host)!;

        Assert.IsFalse(damageFull, "moving a node must not flag a full-window repaint");
        Assert.IsTrue(canvasWidth > 800f, "the test canvas is wider than the viewport");
        Assert.IsTrue(damage.Width < canvasWidth * 0.5f,
            $"the move damage stays around the moved node, not the whole canvas (damage={damage.Width}, canvas={canvasWidth})");
    }

    [TestMethod]
    public void RapidCtrlWheel_CoalescesScaleCommitsWithoutLosingTheTotalZoom()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);
        var viewer = surface.View.ScrollViewer;
        var center = new PointF(viewer.ViewportWidth / 2f, viewer.ViewportHeight / 2f);
        var scaleCommits = 0;
        graph.Tree.Layout.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CanvasLayout.Scale)) scaleCommits++;
        };

        for (var index = 0; index < 8; index++)
        {
            WorkflowSurfaceBehavior.ProcessWheel(surface.View.SurfaceView, center, 120, Keys.Control);
        }

        var expected = Math.Pow(1d / 1.1d, 8);
        var deadline = Environment.TickCount64 + 2000;
        while (Math.Abs(graph.Tree.Layout.Scale.Horizontal - expected) > 1e-6
               && Environment.TickCount64 < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(1);
        }

        Assert.AreEqual(expected, graph.Tree.Layout.Scale.Horizontal, 1e-4,
            "coalesced wheel factors multiply to the same total zoom");
        Assert.IsTrue(scaleCommits <= 2, $"rapid wheels must coalesce into at most one deferred commit; got {scaleCommits}");
    }

    [TestMethod]
    public void CtrlWheelZoom_AtTheClampLimitDoesNotCommitAnotherScaleChange()
    {
        var graph = TestGraph.Create();
        graph.Tree.Layout.Scale = new Scale(0.1, 0.1);
        using var surface = new WinFormsHeadlessSurface(graph);
        var viewer = surface.View.ScrollViewer;
        var center = new PointF(viewer.ViewportWidth / 2f, viewer.ViewportHeight / 2f);
        var commits = 0;
        graph.Tree.Layout.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CanvasLayout.Scale)) commits++;
        };

        WorkflowSurfaceBehavior.ProcessWheel(surface.View.SurfaceView, center, 120, Keys.Control);

        Assert.AreEqual(0.1, graph.Tree.Layout.Scale.Horizontal, 1e-9);
        Assert.AreEqual(0, commits, "a wheel turn that clamps to the current scale must not re-commit");
    }

    private static PointF NodeCenter(INodeComponent node)
        => new(
            (float)(node.Anchor.Horizontal + (node.Size.Width / 2d)),
            (float)(node.Anchor.Vertical + (node.Size.Height / 2d)));
}
