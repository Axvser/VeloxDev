using System.Drawing;
using System.Windows.Forms;
using Easel.Controls;
using VeloxDev.AdapterTestKit;
using VeloxDev.WinForms.Headless.Tests.Infrastructure;
using VeloxDev.WorkflowSystem;
using DrawingPointF = System.Drawing.PointF;
using VeloxDev.WorkflowSystem.AttachedBehaviors;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WinForms.Headless.Tests.Tests;

// The surface is a single VisualHost whose named parts are visual elements. The camera lives on the surface
// behavior; ViewPool materializes Helper.VisibleItems; input is routed to Core through the visual hit test.
[STATestClass]
public sealed class WorkflowSurfaceHeadlessTests
{
    [TestMethod]
    public void Attach_PublishesTheCameraAndTheDecoratorOffsets()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        Assert.AreEqual(1d, WorkflowSurfaceBehavior.GetZoom(surface.View.SurfaceView), 1e-9);
        Assert.AreEqual(
            graph.Tree.Layout.ActualOffset.Horizontal,
            surface.View.GridDecorator.ContentOffsetX,
            1e-9,
            "the decorator must receive the same content offset the camera uses");
        Assert.AreEqual(
            graph.Tree.Layout.ActualOffset.Vertical,
            surface.View.GridDecorator.ContentOffsetY,
            1e-9);
    }

    [TestMethod]
    public void Zoom_KeepsTheWorldPointUnderThePointer()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);
        var point = new PointF(320f, 240f);

        var before = WorkflowSurfaceBehavior.SurfaceToWorld(surface.View.SurfaceView, point);
        WorkflowSurfaceBehavior.ZoomAt(surface.View.SurfaceView, point, 2d);
        var after = WorkflowSurfaceBehavior.SurfaceToWorld(surface.View.SurfaceView, point);

        Assert.AreEqual(2d, WorkflowSurfaceBehavior.GetZoom(surface.View.SurfaceView), 1e-6);
        Assert.AreEqual(before.X, after.X, 1e-3, "the point under the cursor must stay fixed");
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
    public void FirstCanvasDrag_AppliesTheCameraBeforeTheRelease()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);
        var before = surface.View.Canvas.Transform?.Elements[4] ?? 0f;

        surface.Press(new PointF(780f, 580f));
        surface.View.RaiseHostMouseMove(700, 580);

        var during = surface.View.Canvas.Transform?.Elements[4] ?? 0f;
        Assert.AreNotEqual(before, during,
            "the first canvas drag must apply the camera before the mouse is released");

        surface.View.RaiseHostMouseUp(700, 580);
    }

    [TestMethod]
    public void SetPan_IsReportedByTheCamera()
    {
        var graph = TestGraph.Create();
        using var surface = new WinFormsHeadlessSurface(graph);

        WorkflowSurfaceBehavior.SetPan(surface.View.SurfaceView, new PointF(24f, -36f));

        var pan = WorkflowSurfaceBehavior.GetPan(surface.View.SurfaceView);
        Assert.AreEqual(24f, pan.X, 1e-3);
        Assert.AreEqual(-36f, pan.Y, 1e-3);
        Assert.AreEqual(-24d, WorkflowSurfaceBehavior.GetWorldViewport(surface.View.SurfaceView).Horizontal, 1e-3);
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
        var before = WorkflowSurfaceBehavior.GetPan(surface.View.SurfaceView);

        surface.View.ProcessPointerHWheel(point, -120);
        surface.Render();
        var afterHorizontal = WorkflowSurfaceBehavior.GetPan(surface.View.SurfaceView);
        Assert.AreNotEqual(before.X, afterHorizontal.X, "a horizontal wheel moves the camera horizontally");
        Assert.AreEqual(before.Y, afterHorizontal.Y, 1d, "a horizontal wheel does not move vertically");

        WorkflowSurfaceBehavior.ProcessWheel(surface.View.SurfaceView, point, 120, Keys.Shift);
        surface.Render();
        var afterShift = WorkflowSurfaceBehavior.GetPan(surface.View.SurfaceView);
        Assert.AreNotEqual(afterHorizontal.X, afterShift.X, "Shift+wheel moves the same horizontal axis");
        Assert.AreEqual(afterHorizontal.Y, afterShift.Y, 1d);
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
        var client = surface.View.LogicalClientSize;
        var expectedX = node.Anchor.Horizontal + (node.Size.Width / 2d) - (client.Width / 2d);
        var expectedY = node.Anchor.Vertical + (node.Size.Height / 2d) - (client.Height / 2d);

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
    public void ScrollBars_AppearOnlyOnTheAxisWhoseWorldOverflows()
    {
        var graph = TestGraph.CreateLoad(4, 1);
        graph.Tree.Layout.ActualSize = new VeloxDev.WorkflowSystem.Size(200, 100);
        graph.Tree.Layout.OriginSize = new VeloxDev.WorkflowSystem.Size(200, 100);
        graph.Left.Anchor = new Anchor(1000, 40, 0);

        using var surface = new WinFormsHeadlessSurface(graph);
        surface.Render();

        var viewer = surface.View.ScrollViewer;
        Assert.AreEqual(Visibility.Visible, viewer.HorizontalScrollBar!.Visibility,
            "the world is wider than the viewport");
        Assert.AreEqual(Visibility.Collapsed, viewer.VerticalScrollBar!.Visibility,
            "the world fits vertically; only the horizontal bar takes its 12 px strip");
        Assert.AreEqual(0d, viewer.MaxVerticalOffset, 0.5d);
    }

    [TestMethod]
    public void ScrollBars_IncludeTheRulerBandAndStopAtTheContentEdge()
    {
        var graph = TestGraph.CreateLoad(4, 1);
        graph.Tree.Layout.ActualSize = new VeloxDev.WorkflowSystem.Size(1920, 1080);
        graph.Tree.Layout.OriginSize = new VeloxDev.WorkflowSystem.Size(1920, 1080);

        using var surface = new WinFormsHeadlessSurface(graph);
        surface.View.GridDecorator.RulerBand = 28d;
        WorkflowSurfaceBehavior.Refresh(surface.View.SurfaceView);
        surface.Render();

        var viewer = surface.View.ScrollViewer;
        var vertical = viewer.VerticalScrollBar!;
        var horizontal = viewer.HorizontalScrollBar!;
        Assert.AreEqual(1920f + 28f, viewer.ExtentWidth, 0.5f, "the ruler band is part of the scrollable extent");
        Assert.AreEqual(1080f + 28f, viewer.ExtentHeight, 0.5f);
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

    private static PointF NodeCenter(INodeComponent node)
        => new(
            (float)(node.Anchor.Horizontal + (node.Size.Width / 2d)),
            (float)(node.Anchor.Vertical + (node.Size.Height / 2d)));
}
