using Bunit;
using VeloxDev.AdapterTestKit;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;
using VeloxDev.WorkflowSystem.Input;

namespace VeloxDev.Razor.Headless.Tests.Tests;

// Stage 6: typed pointer packets, hover/capture/focus lifecycle, minimap Core pipeline + live
// viewport/metrics feed, and single-owner ruler transforms. Browser callbacks are invoked directly.
[TestClass]
public sealed class Stage6HeadlessTests
{
    // ── Surface input ──────────────────────────────────────────────────────

    [TestMethod]
    public async Task PointerInput_MoveRoutesLocalCoordsLayerModifiersAndNodeTarget()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        graph.Left.Anchor = new Anchor(40d, 40d, 3);
        var surface = RenderSurface(ctx, graph, includeDragBehavior: true);
        var events = (IInputEvents)graph.Left.GetHelper();
        PointerEventArgs? received = null;
        events.Input.PointerMoved += (_, e) => received = e.Snapshot();

        var layer = 3;
        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Moved,
            localX: 123.5, localY: 45.25, targetId: WorkflowRuntimeIds.Get(graph.Left), layer: layer,
            modifiers: (int)(InputModifiers.Control | InputModifiers.Shift)));

        Assert.IsNotNull(received);
        Assert.AreSame(graph.Left, received!.Target);
        Assert.AreEqual(123.5, received.Position.Horizontal, 1e-9);
        Assert.AreEqual(45.25, received.Position.Vertical, 1e-9);
        Assert.AreEqual(layer, received.Position.Layer);
        Assert.IsTrue(received.Modifiers.HasFlag(InputModifiers.Control));
        Assert.IsTrue(received.Modifiers.HasFlag(InputModifiers.Shift));

        // The wrapper stamps the layer the packet carries.
        var wrapper = surface.Find(".veloxdev-wf-node-drag");
        Assert.AreEqual("3", wrapper.GetAttribute("data-veloxdev-layer"));
    }

    [TestMethod]
    public async Task PointerInput_StaleEpochAndMinimapSourceAreIgnored()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var surface = RenderSurface(ctx, graph, includeDragBehavior: true);
        var events = (IInputEvents)graph.Left.GetHelper();
        var moves = 0;
        events.Input.PointerMoved += (_, _) => moves++;

        var nodeId = WorkflowRuntimeIds.Get(graph.Left);

        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch + 1, SurfacePointerKind.Moved, targetId: nodeId));
        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Moved, targetId: nodeId, fromMinimap: true));

        Assert.AreEqual(0, moves, "stale epochs and minimap-sourced packets stay out of the surface route");

        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Moved, targetId: nodeId));
        Assert.AreEqual(1, moves);
    }

    [TestMethod]
    public async Task PointerInput_ReleaseRoutesActualButtonAndTarget()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var surface = RenderSurface(ctx, graph, includeDragBehavior: true);
        var events = (IInputEvents)graph.Left.GetHelper();
        PointerEventArgs? received = null;
        events.Input.PointerReleased += (_, e) => received = e.Snapshot();

        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Released,
            localX: 70, localY: 80, button: 2, targetId: WorkflowRuntimeIds.Get(graph.Left), layer: 2));

        Assert.IsNotNull(received);
        Assert.AreEqual(MouseButton.Right, ((PointerReleasedEventArgs)received!).Button, "the packet's actual button is routed");
        Assert.AreSame(graph.Left, received.Target);
        Assert.AreEqual(70d, received.Position.Horizontal, 1e-9);
        Assert.AreEqual(80d, received.Position.Vertical, 1e-9);
        Assert.AreEqual(2, received.Position.Layer);
    }

    [TestMethod]
    public async Task PointerInput_ReleaseFallsBackToLinkCurveWhenNoNodeOrSlotTarget()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var link = graph.Link!;
        var curve = PublishStraightLink(graph);
        var (midX, midY) = curve.PointAtLength(curve.Length / 2d);
        var surface = RenderSurface(ctx, graph, includeDragBehavior: false);
        var events = (IInputEvents)link.GetHelper();
        PointerEventArgs? received = null;
        events.Input.PointerReleased += (_, e) => received = e.Snapshot();

        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Released,
            localX: midX, localY: midY, button: 0, targetId: null));

        Assert.IsNotNull(received);
        Assert.AreSame(link, received!.Target);
        Assert.AreEqual(MouseButton.Left, ((PointerReleasedEventArgs)received!).Button);
    }

    [TestMethod]
    public async Task PointerInput_HoverLifecycleRoutesEnteredAndExitedOnChangesAndLeave()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var link = graph.Link!;
        var curve = PublishStraightLink(graph);
        var (midX, midY) = curve.PointAtLength(curve.Length / 2d);
        var surface = RenderSurface(ctx, graph, includeDragBehavior: true);
        var nodeId = WorkflowRuntimeIds.Get(graph.Left);

        var nodeEvents = (IInputEvents)graph.Left.GetHelper();
        var entered = 0;
        var exited = 0;
        nodeEvents.Input.PointerEntered += (_, e) =>
        {
            if (ReferenceEquals(e.Target, graph.Left)) entered++;
        };
        nodeEvents.Input.PointerExited += (_, e) =>
        {
            if (ReferenceEquals(e.Target, graph.Left)) exited++;
        };

        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Entered, localX: 60, localY: 50, targetId: nodeId));
        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Moved, localX: 61, localY: 51, targetId: nodeId));
        Assert.AreEqual(1, entered);
        Assert.AreEqual(0, exited);

        // Leaving the surface sends Exited with no DOM id; C# routes it to the tracked target.
        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Exited, localX: 61, localY: 51, targetId: null));
        Assert.AreEqual(1, exited);

        var linkEvents = (IInputEvents)link.GetHelper();
        var linkEntered = 0;
        linkEvents.Input.PointerEntered += (_, e) =>
        {
            if (ReferenceEquals(e.Target, link)) linkEntered++;
        };
        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Moved, localX: midX, localY: midY, targetId: null));
        Assert.AreEqual(1, linkEntered, "moving onto a link synthesizes Entered through the shared route");
    }

    [TestMethod]
    public async Task PointerInput_FocusAsyncIsCoalescedToHoveredLinkChanges()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var link = graph.Link!;
        var curve = PublishStraightLink(graph);
        var (midX, midY) = curve.PointAtLength(curve.Length / 2d);
        var surface = RenderSurface(ctx, graph, includeDragBehavior: false);

        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Moved, localX: midX, localY: midY));
        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Moved, localX: midX + 1, localY: midY));
        Assert.AreEqual(1, surface.Instance.HoverFocusRequestCount, "repeated moves over the same link do not refocus");

        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Moved, localX: 10, localY: 10));
        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Moved, localX: midX, localY: midY));
        Assert.AreEqual(2, surface.Instance.HoverFocusRequestCount, "leave and re-enter focuses once more");
    }

    [TestMethod]
    public async Task ContextMenu_RightPressResolvesNodeAndLinkTargets()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var link = graph.Link!;
        var curve = PublishStraightLink(graph);
        var (midX, midY) = curve.PointAtLength(curve.Length / 2d);
        var surface = RenderSurface(ctx, graph, includeDragBehavior: true);

        var nodeEvents = (IInputEvents)graph.Left.GetHelper();
        PointerEventArgs? nodePressed = null;
        nodeEvents.Input.PointerPressed += (_, e) => nodePressed = e.Snapshot();
        await surface.Instance.RouteContextMenuAsync(120, 140, new PointerHitResult
        {
            LocalX = 60,
            LocalY = 70,
            TargetId = WorkflowRuntimeIds.Get(graph.Left),
            Layer = 4,
        }, InputModifiers.None);

        Assert.IsNotNull(nodePressed);
        Assert.AreSame(graph.Left, nodePressed!.Target);
        Assert.AreEqual(MouseButton.Right, ((PointerPressedEventArgs)nodePressed!).Button);
        Assert.AreEqual(60d, nodePressed.Position.Horizontal, 1e-9);
        Assert.AreEqual(4, nodePressed.Position.Layer);

        var linkEvents = (IInputEvents)link.GetHelper();
        PointerEventArgs? linkPressed = null;
        linkEvents.Input.PointerPressed += (_, e) => linkPressed = e.Snapshot();
        await surface.Instance.RouteContextMenuAsync(midX, midY, new PointerHitResult
        {
            LocalX = midX,
            LocalY = midY,
            TargetId = null,
            Layer = 0,
        }, InputModifiers.None);

        Assert.IsNotNull(linkPressed, "a right-click over a link falls back to the shared curve hit test");
        Assert.AreSame(link, linkPressed!.Target);
        Assert.AreEqual(MouseButton.Right, ((PointerPressedEventArgs)linkPressed!).Button);
    }

    [TestMethod]
    public async Task PointerInput_CaptureGainedLostAndReleaseSemantics()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var surface = RenderSurface(ctx, graph, includeDragBehavior: true);
        var input = WorkflowInput.For(graph.Tree);
        var nodeId = WorkflowRuntimeIds.Get(graph.Left);
        var nodeEvents = (IInputEvents)graph.Left.GetHelper();
        var nodeMoves = 0;
        nodeEvents.Input.PointerMoved += (_, _) => nodeMoves++;

        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.CaptureGained, targetId: nodeId));
        Assert.IsTrue(input.IsPointerCaptured, "the surface captures the route when no host owns it");

        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Moved, targetId: nodeId));
        Assert.AreEqual(0, nodeMoves, "captured moves route to the tree only");

        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.CaptureLost, targetId: nodeId));
        Assert.IsFalse(input.IsPointerCaptured);

        // Released releases the surface capture before routing so the real target hears it.
        PointerEventArgs? released = null;
        nodeEvents.Input.PointerReleased += (_, e) => released = e.Snapshot();
        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.CaptureGained, targetId: nodeId));
        await surface.Instance.OnPointerInput(Packet(
            surface.Instance.Epoch, SurfacePointerKind.Released, targetId: nodeId, button: 0));
        Assert.IsFalse(input.IsPointerCaptured);
        Assert.IsNotNull(released);
        Assert.AreSame(graph.Left, released!.Target);

        // A capture owned by the host is never taken over or released by the surface.
        var hostOwner = new object();
        input.CapturePointer(hostOwner);
        try
        {
            await surface.Instance.OnPointerInput(Packet(
                surface.Instance.Epoch, SurfacePointerKind.CaptureGained, targetId: nodeId));
            await surface.Instance.OnPointerInput(Packet(
                surface.Instance.Epoch, SurfacePointerKind.CaptureLost, targetId: nodeId));
            Assert.IsTrue(input.IsPointerCaptured, "the host's capture survives surface capture loss");
        }
        finally
        {
            input.ReleasePointerCapture(hostOwner);
        }
    }

    // ── Minimap pipeline & overlays ────────────────────────────────────────

    [TestMethod]
    public void SurfaceMetrics_FactsFromJsDriveFeedAndOverlayPlacement()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var surface = RenderSurface(ctx, graph, includeMinimap: true, includeGrid: true);
        var grid = surface.FindComponent<WorkflowGridDecorator>();
        var minimap = surface.FindComponent<WorkflowMinimapOverlay>();

        surface.Instance.OnSurfaceMetricsMeasured(1000d, 700d, 17d, 17d, 28d);
        surface.Instance.OnSurfaceScroll(120d, 80d, 800d, 600d);

        Assert.AreEqual(120d, grid.Instance.ScrollOffsetX, 1e-9);
        Assert.AreEqual(80d, grid.Instance.ScrollOffsetY, 1e-9);
        Assert.AreEqual(28d, grid.Instance.RulerBand, 1e-9);

        Assert.AreEqual(983d, minimap.Instance.AvailableRight, 1e-9);
        Assert.AreEqual(28d, minimap.Instance.AvailableTop, 1e-9);
        Assert.AreEqual(683d, minimap.Instance.AvailableBottom, 1e-9);
        Assert.AreEqual(120d, minimap.Instance.ScrollOffsetX, 1e-9);

        // Placement right = overlayWidth − (left + width) = 1000 − (983 − 12) = 29.
        minimap.WaitForAssertion(
            () =>
            {
                var style = minimap.Find(".veloxdev-wf-minimap-inner").GetAttribute("style");
                StringAssert.Contains(style, "top:40px");
                StringAssert.Contains(style, "right:29px");
            },
            TimeSpan.FromSeconds(2));
    }

    [TestMethod]
    public void Minimap_ViewportBlockMatchesCoreAndPointerNavigationAppliesSurfaceFrames()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        graph.Tree.Layout.NegativeOffset = new Offset(40d, 30d);
        var surface = RenderSurface(ctx, graph, includeMinimap: true);
        var minimap = surface.FindComponent<WorkflowMinimapOverlay>();

        surface.Instance.OnSurfaceMetricsMeasured(1000d, 700d, 17d, 17d, 28d);
        surface.Instance.OnSurfaceScroll(160d, 90d, 800d, 600d);

        var context = minimap.Instance.DrawContextForTest;
        Assert.IsNotNull(context);

        // Physical scroll 160 − reserve 28 − ActualOffset 40 = world viewport left 92; top 90 − 28 − 30 = 32.
        var expectedBlock = WorkflowSurfaceMath.MinimapViewportRect(
            context!.OriginX, context.OriginY, context.Scale,
            92d, 32d, 800d, 600d,
            context.ContentBounds.Left, context.ContentBounds.Top,
            context.MinimapWidth, context.MinimapHeight, 2d);
        var pushed = minimap.Instance.LastPushedMinimapViewport;
        Assert.IsNotNull(pushed, "C# computes the viewport block and pushes exact coordinates");
        Assert.AreEqual(expectedBlock.X, pushed!.Value.Left, 1e-9);
        Assert.AreEqual(expectedBlock.Y, pushed.Value.Top, 1e-9);
        Assert.AreEqual(expectedBlock.Width, pushed.Value.Width, 1e-9);
        Assert.AreEqual(expectedBlock.Height, pushed.Value.Height, 1e-9);

        // Press at the centre of the placed minimap (left 791, top 40, 180×120) -> overlay-local (881, 100).
        var rect = minimap.Instance.DrawContextForTest!.GetMinimapRect(20d);
        Assert.AreEqual(791d, rect.Left, 1e-9);
        Assert.AreEqual(40d, rect.Top, 1e-9);
        var pressX = rect.Left + 90d;
        var pressY = rect.Top + 60d;
        var (wcx, wcy) = WorkflowSurfaceMath.MinimapToCanvasLocal(
            90d, 60d, context.OriginX, context.OriginY, context.Scale,
            context.ContentBounds.Left, context.ContentBounds.Top);
        var (desiredX, desiredY) = WorkflowSurfaceMath.MinimapToScroll(wcx, wcy, 800d, 600d, 40d, 30d);
        var maxLogicalX = surface.Instance.HorizontalMaximum - surface.Instance.RulerReserve;
        var maxLogicalY = surface.Instance.VerticalMaximum - surface.Instance.RulerReserve;
        var expectedLogicalX = WorkflowSurfaceMath.ClampValue(desiredX, 0d, maxLogicalX);
        var expectedLogicalY = WorkflowSurfaceMath.ClampValue(desiredY, 0d, maxLogicalY);

        var started = minimap.Instance.OnMinimapPointerInput(MinimapPacket(SurfacePointerKind.Pressed, pressX, pressY));
        Assert.IsTrue(started);
        Assert.IsTrue(minimap.Instance.IsDraggingForTest);
        Assert.IsNotNull(surface.Instance.LastBuiltFrame);
        Assert.AreEqual(expectedLogicalX + surface.Instance.RulerReserve, surface.Instance.LastBuiltFrame!.ScrollX!.Value, 1e-6);
        Assert.AreEqual(expectedLogicalY + surface.Instance.RulerReserve, surface.Instance.LastBuiltFrame.ScrollY!.Value, 1e-6);

        var firstScrollX = surface.Instance.LastBuiltFrame.ScrollX!.Value;
        minimap.Instance.OnMinimapPointerInput(MinimapPacket(SurfacePointerKind.Moved, rect.Left + 120d, rect.Top + 90d));
        Assert.IsNotNull(surface.Instance.LastBuiltFrame);
        Assert.AreNotEqual(firstScrollX, surface.Instance.LastBuiltFrame!.ScrollX!.Value, "drag move navigates");

        // Drag far past the content edge: Core ClampScrollOffset writes model overscroll.
        minimap.Instance.OnMinimapPointerInput(MinimapPacket(SurfacePointerKind.Moved, rect.Left + 178d, rect.Top + 120d));
        Assert.IsTrue(
            graph.Tree.Layout.PositiveOffset.Horizontal > 0d || graph.Tree.Layout.PositiveOffset.Vertical > 0d,
            "overscroll persists into CanvasLayout");
        Assert.IsTrue(minimap.Instance.LastPushedMinimapViewport.HasValue);
        Assert.AreEqual(context.Scale, minimap.Instance.DrawContextForTest!.Scale, 1e-12);

        minimap.Instance.OnMinimapPointerInput(MinimapPacket(SurfacePointerKind.Released, rect.Left + 178d, rect.Top + 120d));
        Assert.IsFalse(minimap.Instance.IsDraggingForTest);
        Assert.IsFalse(minimap.Instance.OnMinimapPointerInput(MinimapPacket(SurfacePointerKind.Moved, rect.Left + 10d, rect.Top + 10d)),
            "moves after release are ignored");
    }

    [TestMethod]
    public void Minimap_CaptureLostEndsDragAndKeepsViewportBlockLive()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var surface = RenderSurface(ctx, graph, includeMinimap: true);
        var minimap = surface.FindComponent<WorkflowMinimapOverlay>();

        surface.Instance.OnSurfaceMetricsMeasured(1000d, 700d, 17d, 17d, 28d);
        surface.Instance.OnSurfaceScroll(0d, 0d, 800d, 600d);
        var rect = minimap.Instance.DrawContextForTest!.GetMinimapRect(20d);
        Assert.IsTrue(minimap.Instance.OnMinimapPointerInput(
            MinimapPacket(SurfacePointerKind.Pressed, rect.Left + 90d, rect.Top + 60d)));
        Assert.IsTrue(minimap.Instance.IsDraggingForTest);

        minimap.Instance.OnMinimapPointerInput(MinimapPacket(SurfacePointerKind.CaptureLost, rect.Left + 90d, rect.Top + 60d));
        Assert.IsFalse(minimap.Instance.IsDraggingForTest);

        // A live scroll after navigation updates the pushed viewport block without a rerender.
        var before = minimap.Instance.LastPushedMinimapViewport!.Value;
        surface.Instance.OnSurfaceScroll(
            surface.Instance.LastBuiltFrame!.ScrollX!.Value + 400d,
            surface.Instance.LastBuiltFrame.ScrollY!.Value + 300d,
            800d, 600d);
        var after = minimap.Instance.LastPushedMinimapViewport!.Value;
        Assert.IsTrue(
            Math.Abs(after.Left - before.Left) > 0.001 || Math.Abs(after.Top - before.Top) > 0.001,
            "the feed refreshes the viewport block from the live viewport");
    }

    [TestMethod]
    public void MinimapNodeLayer_ReactsToFillAndRadiusChanges()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var nodes = new INodeComponent[] { graph.Left, graph.Right };
        var rects = new[] { WorkflowBounds.FromNode(0, 0, 10, 10), WorkflowBounds.FromNode(20, 20, 12, 8) };

        var cut = ctx.Render<MinimapNodeLayer>(p => p
            .Add(x => x.Nodes, nodes)
            .Add(x => x.Rects, rects)
            .Add(x => x.Fill, "red")
            .Add(x => x.RadiusCss, "2"));

        Assert.AreEqual("red", cut.FindAll("rect")[0].GetAttribute("fill"));
        Assert.AreEqual("2", cut.FindAll("rect")[0].GetAttribute("rx"));

        cut.Render(p => p
            .Add(x => x.Nodes, nodes)
            .Add(x => x.Rects, rects)
            .Add(x => x.Fill, "blue")
            .Add(x => x.RadiusCss, "5"));

        Assert.AreEqual("blue", cut.FindAll("rect")[0].GetAttribute("fill"));
        Assert.AreEqual("5", cut.FindAll("rect")[0].GetAttribute("rx"));
    }

    [TestMethod]
    public void GridDecorator_LeavesRulerTransformToJs()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var surface = RenderSurface(ctx, graph, includeGrid: true);
        var inner = surface.FindAll(".veloxdev-wf-ruler-inner");
        Assert.IsTrue(inner.Count > 0);
        foreach (var element in inner)
        {
            var style = element.GetAttribute("style");
            Assert.IsTrue(style is null || !style.Contains("transform"),
                "Blazor renders no ruler transform; JS applyRulerPosition is the single live owner");
        }
    }

    // ── Tools ─────────────────────────────────────────────────────────────

    private static LinkCurve PublishStraightLink(TestGraph graph)
    {
        // Endpoints from TestGraph's slots: (200,85) -> (320,85), gap between the two node cards.
        var link = graph.Link!;
        var curve = LinkCurve.BuildCubic(200d, 85d, 320d, 85d, 40d);
        link.PublishCurve(curve);
        var visible = graph.Tree.GetHelper().VisibleItems;
        if (!visible.Contains(link))
        {
            visible.Add(link);
        }

        return curve;
    }

    private static PointerInputPacket Packet(
        int epoch, SurfacePointerKind kind,
        double localX = 0d, double localY = 0d,
        int button = 0, string? targetId = null, int layer = 0, int modifiers = 0, bool fromMinimap = false)
        => new()
        {
            Kind = kind,
            LocalX = localX,
            LocalY = localY,
            ClientX = localX + 10d,
            ClientY = localY + 10d,
            Button = button,
            ClickCount = 1,
            Modifiers = modifiers,
            TargetId = targetId,
            Layer = layer,
            Epoch = epoch,
            FromMinimap = fromMinimap,
        };

    private static PointerInputPacket MinimapPacket(SurfacePointerKind kind, double overlayX, double overlayY)
        => new()
        {
            Kind = kind,
            LocalX = overlayX,
            LocalY = overlayY,
            Button = kind == SurfacePointerKind.Pressed || kind == SurfacePointerKind.Released ? 0 : -1,
            ClickCount = 1,
            FromMinimap = true,
        };

    private static IRenderedComponent<WorkflowSurfaceBehavior> RenderSurface(
        Bunit.BunitContext ctx, TestGraph graph, bool includeDragBehavior = false,
        bool includeMinimap = false, bool includeGrid = false)
    {
        if (includeMinimap)
        {
            ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        }

        return ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false)
            .Add(x => x.ScrollViewerId, "test-scroll")
            .Add(x => x.RulerThickness, 28d)
            .Add(x => x.GridDecorator, includeGrid
                ? vp => builder =>
                {
                    builder.OpenComponent<WorkflowGridDecorator>(0);
                    builder.AddAttribute(1, nameof(WorkflowGridDecorator.Viewport), vp);
                    builder.AddAttribute(2, nameof(WorkflowGridDecorator.RulerThickness), 28d);
                    builder.CloseComponent();
                }
                : null)
            .Add(x => x.Minimap, includeMinimap
                ? vp => builder =>
                {
                    builder.OpenComponent<WorkflowMinimapOverlay>(0);
                    builder.AddAttribute(1, nameof(WorkflowMinimapOverlay.Viewport), vp);
                    builder.AddAttribute(2, nameof(WorkflowMinimapOverlay.Width), 180d);
                    builder.AddAttribute(3, nameof(WorkflowMinimapOverlay.Height), 120d);
                    builder.AddAttribute(4, nameof(WorkflowMinimapOverlay.ScrollViewerId), "test-scroll");
                    builder.CloseComponent();
                }
                : null)
            .Add(x => x.ChildContent, includeDragBehavior
                ? canvas => builder =>
                {
                    builder.OpenComponent<WorkflowNodeDragBehavior>(0);
                    builder.AddAttribute(1, nameof(WorkflowNodeDragBehavior.Node), graph.Left);
                    builder.AddAttribute(2, nameof(WorkflowNodeDragBehavior.IsEnabled), false);
                    builder.CloseComponent();
                }
                : null));
    }
}
