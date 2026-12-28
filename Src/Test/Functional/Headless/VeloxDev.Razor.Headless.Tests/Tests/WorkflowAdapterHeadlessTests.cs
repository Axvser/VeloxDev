using Bunit;
using Microsoft.AspNetCore.Components;
using VeloxDev.AdapterTestKit;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.Razor.Headless.Tests.Tests;

// Razor 适配器的 C# 半边可以在 bUnit 里直接驱动：组件的 [JSInvokable] 方法就是浏览器回调的入口，
// 不需要真的 JS 模块。IsEnabled=false 保证 OnAfterRender 不 import 模块。
[TestClass]
public sealed class WorkflowAdapterHeadlessTests
{
    [TestMethod]
    public void Surface_RendersTheCanvasHost()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();

        var cut = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false)
            .Add(x => x.ChildContent, canvas => builder => builder.AddMarkupContent(0, "<div id='node'></div>")));

        Assert.IsNotNull(cut.Find(".veloxdev-wf-surface"));
        Assert.IsNotNull(cut.Find(".veloxdev-wf-canvas"));
    }

    [TestMethod]
    public void SurfaceScroll_WritesTheViewport()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();

        var cut = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false));

        cut.Instance.OnSurfaceScroll(120d, 80d, 800d, 600d);

        Assert.AreEqual(120d, graph.Tree.Helper.Viewport.Horizontal, 1e-9);
        Assert.AreEqual(80d, graph.Tree.Helper.Viewport.Vertical, 1e-9);
        Assert.AreEqual(
            graph.Tree.Helper.Viewport.Horizontal,
            graph.Tree.Layout.ViewportOffset.Horizontal,
            1e-9);
    }

    [TestMethod]
    public void SurfaceScroll_ContentOffsetIsModelActualOffset()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        graph.Tree.Layout.NegativeOffset = new Offset(40d, 30d);

        var cut = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false));

        cut.Instance.OnSurfaceScroll(120d, 80d, 800d, 600d);

        // ViewportOffset = scroll − ActualOffset, and the overscroll lives in the model offset.
        Assert.AreEqual(80d, graph.Tree.Helper.Viewport.Horizontal, 1e-9);
        Assert.AreEqual(50d, graph.Tree.Helper.Viewport.Vertical, 1e-9);
        Assert.AreEqual(80d, graph.Tree.Layout.ViewportOffset.Horizontal, 1e-9);
        Assert.AreEqual(50d, graph.Tree.Layout.ViewportOffset.Vertical, 1e-9);
    }

    [TestMethod]
    public void SurfacePan_NegativeOverscrollWritesModelOffsetAndReturnsFrame()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();

        var cut = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false));

        var frame = cut.Instance.OnSurfacePan(-50d, 0d);

        Assert.IsNotNull(frame);
        // Core pan quantum = 0.15 × default origin width 1920 = 288.
        Assert.AreEqual(288d, graph.Tree.Layout.NegativeOffset.Horizontal, 1e-9);
        Assert.AreEqual(288d, frame!.ScrollX);
        Assert.AreEqual(28d + 288d, frame.TranslateX, 1e-9);
        Assert.AreEqual(28d + frame.ContentWidth, frame.ExtentWidth, 1e-9);
        Assert.IsTrue(frame.ContentWidth >= graph.Tree.Layout.ActualSize.Width, "content extent covers the grown model");
        Assert.IsNull(frame.Nodes);
        Assert.IsNull(frame.Links);
    }

    [TestMethod]
    public void InitialFrame_AppliesThePendingViewportRestore()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        graph.Tree.Layout.NegativeOffset = new Offset(50d, 30d);
        graph.Tree.Layout.ViewportOffset = new Offset(200d, 120d);

        var cut = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false));

        var frame = cut.Instance.BuildInitialFrameForTest(800d, 600d);

        // Core restore target = ViewportOffset + ActualOffset (250, 150); the first frame uses it directly.
        Assert.AreEqual(250d, frame.ScrollX);
        Assert.AreEqual(150d, frame.ScrollY);
        Assert.AreEqual(28d + 50d, frame.TranslateX, 1e-9);
        Assert.AreEqual(28d + 30d, frame.TranslateY, 1e-9);
        Assert.AreEqual(28d + frame.ContentWidth, frame.ExtentWidth, 1e-9);
    }

    [TestMethod]
    public void SurfacePan_ZeroDelta_ReturnsNoFrame()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();

        var cut = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false));

        Assert.IsNull(cut.Instance.OnSurfacePan(0d, 0d));
        Assert.AreEqual(0d, graph.Tree.Layout.NegativeOffset.Horizontal);
    }

    [TestMethod]
    public async Task WheelZoom_ZoomsIn_AndClamps()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();

        var cut = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false));

        var before = graph.Tree.Layout.Scale.Horizontal;

        await cut.Instance.OnWheelZoom(120, 0d, 0d, 800d, 600d, 8000d, 6000d);

        Assert.AreEqual(before / 1.1, graph.Tree.Layout.Scale.Horizontal, 1e-9);

        for (var i = 0; i < 40; i++)
        {
            await cut.Instance.OnWheelZoom(120, 0d, 0d, 800d, 600d, 8000d, 6000d);
        }

        Assert.AreEqual(0.1d, graph.Tree.Layout.Scale.Horizontal, 1e-9);
    }

    [TestMethod]
    public async Task WheelZoom_ViewportCenter_CommitsTypedFrame()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();

        var cut = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false));

        await cut.Instance.OnWheelZoom(120, 0d, 0d, 800d, 600d, 8000d, 6000d);

        var frame = cut.Instance.LastBuiltFrame;
        Assert.IsNotNull(frame);
        Assert.AreEqual(1d / 1.1d, graph.Tree.Layout.Scale.Horizontal, 1e-9);
        Assert.AreEqual(graph.Tree.Layout.ActualOffset.Horizontal, frame!.LayoutX, 1e-9);
        Assert.AreEqual(28d + graph.Tree.Layout.ActualOffset.Horizontal, frame.TranslateX, 1e-9);
        Assert.AreEqual(graph.Tree.Nodes.Count, frame.Nodes!.Count);
        Assert.IsTrue(frame.Links!.Count >= graph.Tree.Links.Count);
        Assert.IsTrue(frame.ScrollX.HasValue && frame.ScrollY.HasValue);
        Assert.IsTrue(frame.Nodes[0].CardScale == 0d, "no design width registered means no backend card scale");
        Assert.IsFalse(string.IsNullOrEmpty(frame.Links![0].CubicPath));
        Assert.IsFalse(string.IsNullOrEmpty(frame.Links[0].PolylinePath));
    }

    [TestMethod]
    public async Task WheelZoom_AtClampBound_DoesNotSendAFrame()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();

        var cut = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false));

        for (var i = 0; i < 40; i++)
        {
            await cut.Instance.OnWheelZoom(120, 0d, 0d, 800d, 600d, 8000d, 6000d);
        }

        Assert.AreEqual(0.1d, graph.Tree.Layout.Scale.Horizontal, 1e-9);
        var frameIdAtClamp = cut.Instance.LastBuiltFrame!.FrameId;

        await cut.Instance.OnWheelZoom(120, 0d, 0d, 800d, 600d, 8000d, 6000d);

        Assert.AreEqual(0.1d, graph.Tree.Layout.Scale.Horizontal, 1e-9);
        Assert.AreEqual(frameIdAtClamp, cut.Instance.LastBuiltFrame!.FrameId, "a no-op notch must not build a frame");
    }

    [TestMethod]
    public async Task WheelZoom_WorldOrigin_AlsoCommitsAFrame()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        graph.Tree.Layout.ZoomCenter = ZoomCenter.WorldOrigin;

        var cut = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false));

        Assert.IsNull(cut.Instance.LastBuiltFrame);

        await cut.Instance.OnWheelZoom(120, 0d, 0d, 800d, 600d, 8000d, 6000d);

        var frame = cut.Instance.LastBuiltFrame;
        Assert.IsNotNull(frame);
        Assert.AreEqual(1d / 1.1d, graph.Tree.Layout.Scale.Horizontal, 1e-9);
        Assert.AreEqual(graph.Tree.Nodes.Count, frame!.Nodes!.Count);
        Assert.IsTrue(frame.ScrollX.HasValue && frame.ScrollY.HasValue);
    }

    [TestMethod]
    public void NodeDrag_ReturnsAuthoritativeFrameWithCardScale()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();

        // Rendered inside a surface so the module-wide DesignWidth and frame path are wired through
        // the cascading WorkflowSurfaceBehavior, exactly as templates do.
        var surface = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false)
            .Add(x => x.ChildContent, canvas => builder =>
            {
                builder.OpenComponent<WorkflowNodeDragBehavior>(0);
                builder.AddAttribute(1, nameof(WorkflowNodeDragBehavior.Node), graph.Left);
                builder.AddAttribute(2, nameof(WorkflowNodeDragBehavior.IsEnabled), false);
                builder.AddAttribute(3, nameof(WorkflowNodeDragBehavior.DesignWidth), 260d);
                builder.CloseComponent();
            }));

        var drag = surface.FindComponent<WorkflowNodeDragBehavior>();
        var frame = drag.Instance.OnNodeDrag(25d, 10d);

        Assert.AreEqual(65d, graph.Left.Anchor.Horizontal, 1e-6);
        Assert.AreEqual(50d, graph.Left.Anchor.Vertical, 1e-6);
        Assert.IsNotNull(frame);
        Assert.AreEqual(1, frame!.Nodes!.Count);
        Assert.AreEqual(65d, frame.Nodes[0].Left, 1e-9);
        Assert.AreEqual(50d, frame.Nodes[0].Top, 1e-9);
        Assert.AreEqual(160d, frame.Nodes[0].Width, 1e-9);
        Assert.AreEqual(260d, frame.Nodes[0].DesignWidth, 1e-9);
        Assert.AreEqual(160d / 260d, frame.Nodes[0].CardScale, 1e-9);
        Assert.AreEqual(1, frame.Links!.Count);
        Assert.IsNull(frame.ScrollX, "a drag frame must not move the viewport");
    }

    [TestMethod]
    public void NodeDrag_ExecutesMoveCommand()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();

        var cut = ctx.Render<WorkflowNodeDragBehavior>(p => p
            .Add(x => x.Node, graph.Left)
            .Add(x => x.IsEnabled, false));

        cut.Instance.OnNodeDrag(25d, 10d);

        cut.WaitForAssertion(
            () => Assert.AreEqual(65d, graph.Left.Anchor.Horizontal, 1e-6),
            TimeSpan.FromSeconds(2));
        Assert.AreEqual(50d, graph.Left.Anchor.Vertical, 1e-6);
    }

    [TestMethod]
    public void SlotLayoutBatch_PushesTypedPartialLinkFrame()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        graph.LeftOutput.Anchor = new Anchor(0d, 0d, 2);

        var surface = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false)
            .Add(x => x.ChildContent, canvas => builder =>
            {
                builder.OpenComponent<WorkflowSlotLayoutBehavior>(0);
                builder.AddAttribute(1, nameof(WorkflowSlotLayoutBehavior.Node), graph.Left);
                builder.AddAttribute(2, nameof(WorkflowSlotLayoutBehavior.IsEnabled), false);
                builder.CloseComponent();
            }));

        var slotLayout = surface.FindComponent<WorkflowSlotLayoutBehavior>();
        slotLayout.Instance.OnSlotLayoutBatch(new[]
        {
            new[] { WorkflowRuntimeIds.Get(graph.LeftOutput), "210.50", "95.50" },
        });

        var frame = surface.Instance.LastBuiltFrame;
        Assert.IsNotNull(frame, "slot layout must push a typed link frame through the surface");
        Assert.IsNull(frame!.Nodes, "a link-only frame must not rewrite node geometry");
        Assert.IsNull(frame.ScrollX, "a link-only frame must not move the viewport");
        Assert.AreEqual(1, frame.Links!.Count);
        Assert.AreEqual(210.5d, frame.Links[0].X0, 1e-9);
        Assert.AreEqual(95.5d, frame.Links[0].Y0, 1e-9);
        Assert.IsFalse(string.IsNullOrEmpty(frame.Links[0].CubicPath));
        Assert.IsFalse(string.IsNullOrEmpty(frame.Links[0].PolylinePath));
    }

    [TestMethod]
    public void SlotConnection_StartThenEnd_CreatesTheLink()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create(connect: false);

        var cut = ctx.Render<WorkflowSlotConnectionBehavior>(p => p
            .Add(x => x.Slot, graph.LeftOutput)
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false));

        cut.Instance.OnSlotConnectionStart(200d, 85d);

        cut.WaitForAssertion(
            () => Assert.IsTrue(graph.Tree.VirtualLink.IsVisible, "the sender must be armed before the release"),
            TimeSpan.FromSeconds(2));

        cut.Instance.OnSlotConnectionEnd(WorkflowRuntimeIds.Get(graph.RightInput));

        cut.WaitForAssertion(
            () => Assert.AreEqual(1, graph.Tree.Links.Count),
            TimeSpan.FromSeconds(2));
    }

    [TestMethod]
    public void ViewPool_RendersOneItemPerVisibleItem()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();

        var cut = ctx.Render<ViewPool>(p => p
            .Add(x => x.ItemsSource, graph.Tree.Helper.VisibleItems)
            .Add(x => x.ItemTemplate, item => builder =>
            {
                builder.OpenElement(0, "span");
                builder.AddAttribute(1, "class", "pool-item");
                builder.CloseElement();
            }));

        Assert.AreEqual(
            graph.Tree.Helper.VisibleItems.Count,
            cut.FindAll(".veloxdev-wf-pool-item").Count);
    }
}
