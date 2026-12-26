using Bunit;
using Microsoft.AspNetCore.Components;
using VeloxDev.AdapterTestKit;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;
using VeloxDev.WorkflowSystem.Input;

namespace VeloxDev.Razor.Headless.Tests.Tests;

// Stage 4 (node drag + connection gesture frames) and Stage 5 (stamped slot-measurement bridge) at the
// C# [JSInvokable] boundary: the browser callbacks are invoked directly, no JS module is imported.
[TestClass]
public sealed class Stage4Stage5HeadlessTests
{
    // ── Node drag ──────────────────────────────────────────────────────────

    [TestMethod]
    public void NodeDrag_RejectedMove_RollsBackAndClearsDragging()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var helper = (NodeHelper<INodeComponent>)graph.Left.Helper;
        var veto = true;
        helper.Moving += (_, e) =>
        {
            if (veto) e.Handle.PreventDefault = true;
        };

        var drag = RenderDrag(ctx, graph);
        var rejected = drag.Instance.OnNodeDrag(25d, 10d, null, 7L);

        Assert.AreEqual(40d, graph.Left.Anchor.Horizontal, 1e-9, "a vetoed move leaves the model where it was");
        Assert.AreEqual(40d, graph.Left.Anchor.Vertical, 1e-9);
        Assert.IsFalse(drag.Instance.IsDragging, "a rejected move must not wedge the dragging flag");
        Assert.IsNotNull(rejected);
        Assert.IsFalse(rejected!.Drag!.Accepted);
        Assert.IsFalse(rejected.Drag.Active);
        Assert.AreEqual(7L, rejected.Drag.SessionId);
        Assert.AreEqual(40d, rejected.Nodes![0].Left, 1e-9, "the frame carries the authoritative rollback geometry");
        Assert.AreEqual(40d, rejected.Nodes[0].Top, 1e-9);

        // A later move in the same rejected session does not touch the model.
        Assert.IsNull(drag.Instance.OnNodeDrag(25d, 10d, null, 7L));
        Assert.AreEqual(40d, graph.Left.Anchor.Horizontal, 1e-9);

        // A new session (after the veto lifts) works normally and ends cleanly.
        veto = false;
        var accepted = drag.Instance.OnNodeDrag(25d, 10d, null, 8L);
        Assert.IsNotNull(accepted);
        Assert.IsTrue(accepted!.Drag!.Accepted);
        Assert.IsTrue(accepted.Drag.Active);
        Assert.AreEqual(65d, graph.Left.Anchor.Horizontal, 1e-6);

        var ended = drag.Instance.OnNodeDragEnd(8L);
        Assert.IsNotNull(ended);
        Assert.IsFalse(ended!.Drag!.Active);
        Assert.AreEqual(8L, ended.Drag.SessionId);
        Assert.AreEqual(65d, ended.Nodes![0].Left, 1e-9);
        Assert.IsFalse(drag.Instance.IsDragging);
    }

    [TestMethod]
    public void NodeDrag_StaleSessionFramesAreIgnored()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var drag = RenderDrag(ctx, graph);

        Assert.IsNotNull(drag.Instance.OnNodeDrag(10d, 5d, null, 5L));
        Assert.AreEqual(50d, graph.Left.Anchor.Horizontal, 1e-6);

        Assert.IsNull(drag.Instance.OnNodeDrag(99d, 99d, null, 4L), "an older drag session cannot move the node");
        Assert.AreEqual(50d, graph.Left.Anchor.Horizontal, 1e-6);

        Assert.IsNotNull(drag.Instance.OnNodeDragEnd(5L));
        Assert.IsNull(drag.Instance.OnNodeDragEnd(4L), "an older session end is ignored");

        var next = drag.Instance.OnNodeDrag(1d, 1d, null, 6L);
        Assert.IsNotNull(next);
        Assert.AreEqual(51d, graph.Left.Anchor.Horizontal, 1e-6, "a newer session starts normally");
    }

    [TestMethod]
    public void NodeDrag_ForwardsMeasuredSlotsThroughTheLayoutPipeline()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        graph.LeftOutput.Anchor = new Anchor(200d, 85d, 2);

        var surface = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false)
            .Add(x => x.ChildContent, canvas => builder =>
            {
                builder.OpenComponent<WorkflowSlotLayoutBehavior>(0);
                builder.AddAttribute(1, nameof(WorkflowSlotLayoutBehavior.Node), graph.Left);
                builder.AddAttribute(2, nameof(WorkflowSlotLayoutBehavior.IsEnabled), false);
                builder.CloseComponent();
                builder.OpenComponent<WorkflowNodeDragBehavior>(3);
                builder.AddAttribute(4, nameof(WorkflowNodeDragBehavior.Node), graph.Left);
                builder.AddAttribute(5, nameof(WorkflowNodeDragBehavior.IsEnabled), false);
                builder.CloseComponent();
            }));

        var drag = surface.FindComponent<WorkflowNodeDragBehavior>();
        var slotId = WorkflowRuntimeIds.Get(graph.LeftOutput);
        var frame = drag.Instance.OnNodeDrag(25d, 10d, new[] { new[] { slotId, "225.50", "95.50" } }, 3L);

        Assert.IsNotNull(frame);
        Assert.AreEqual(225.5d, graph.LeftOutput.Anchor.Horizontal, 1e-9);
        Assert.AreEqual(95.5d, graph.LeftOutput.Anchor.Vertical, 1e-9);
        Assert.AreEqual(2, graph.LeftOutput.Anchor.Layer, "the drag measurement still preserves the slot layer");
        Assert.AreEqual(225.5d, frame!.Links![0].X0, 1e-9, "the drag frame uses the measured endpoint");
        Assert.AreEqual(95.5d, frame.Links[0].Y0, 1e-9);
        Assert.AreEqual(frame.FrameId, surface.Instance.LastBuiltFrame!.FrameId,
            "the drag forward must not push a newer link frame");
    }

    // ── Connection gesture ────────────────────────────────────────────────

    [TestMethod]
    public void SlotConnection_Start_KeepsMeasuredAnchorAndReturnsVirtualLinkFrame()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create(connect: false);
        graph.LeftOutput.Anchor = new Anchor(200d, 85d, 1);

        var surface = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false)
            .Add(x => x.ChildContent, canvas => builder =>
            {
                builder.OpenComponent<WorkflowSlotConnectionBehavior>(0);
                builder.AddAttribute(1, nameof(WorkflowSlotConnectionBehavior.Slot), graph.LeftOutput);
                builder.AddAttribute(2, nameof(WorkflowSlotConnectionBehavior.Tree), graph.Tree);
                builder.AddAttribute(3, nameof(WorkflowSlotConnectionBehavior.IsEnabled), false);
                builder.CloseComponent();
            }));

        var connection = surface.FindComponent<WorkflowSlotConnectionBehavior>();
        var frame = connection.Instance.OnSlotConnectionStart(999d, 999d);

        Assert.AreEqual(200d, graph.LeftOutput.Anchor.Horizontal, 1e-9,
            "a measured slot anchor is owned by the layout pipeline and must not be overwritten");
        Assert.AreEqual(85d, graph.LeftOutput.Anchor.Vertical, 1e-9);
        Assert.IsTrue(graph.Tree.VirtualLink.IsVisible);
        Assert.IsNotNull(frame);
        Assert.AreEqual(1, frame!.Links!.Count);
        Assert.AreEqual(200d, frame.Links[0].X0, 1e-9);
        Assert.AreEqual(85d, frame.Links[0].Y0, 1e-9);
    }

    [TestMethod]
    public void SlotConnection_Start_UnmeasuredAnchor_UsesCoreCoordinateRule()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create(connect: false);
        graph.LeftOutput.Anchor = new Anchor(double.NaN, double.NaN, 3);

        var cut = ctx.Render<WorkflowSlotConnectionBehavior>(p => p
            .Add(x => x.Slot, graph.LeftOutput)
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false));

        cut.Instance.OnSlotConnectionStart(210.5d, 95.5d);

        Assert.AreEqual(210.5d, graph.LeftOutput.Anchor.Horizontal, 1e-9);
        Assert.AreEqual(95.5d, graph.LeftOutput.Anchor.Vertical, 1e-9);
        Assert.AreEqual(3, graph.LeftOutput.Anchor.Layer);
    }

    [TestMethod]
    public void SlotConnection_Start_UnmeasuredAnchor_GoesThroughLayoutPipelineWhenMounted()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create(connect: false);
        graph.LeftOutput.Anchor = new Anchor(double.NaN, double.NaN, 2);

        var surface = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false)
            .Add(x => x.ChildContent, canvas => builder =>
            {
                builder.OpenComponent<WorkflowSlotLayoutBehavior>(0);
                builder.AddAttribute(1, nameof(WorkflowSlotLayoutBehavior.Node), graph.Left);
                builder.AddAttribute(2, nameof(WorkflowSlotLayoutBehavior.IsEnabled), false);
                builder.CloseComponent();
                builder.OpenComponent<WorkflowSlotConnectionBehavior>(3);
                builder.AddAttribute(4, nameof(WorkflowSlotConnectionBehavior.Slot), graph.LeftOutput);
                builder.AddAttribute(5, nameof(WorkflowSlotConnectionBehavior.Tree), graph.Tree);
                builder.AddAttribute(6, nameof(WorkflowSlotConnectionBehavior.IsEnabled), false);
                builder.CloseComponent();
            }));

        var connection = surface.FindComponent<WorkflowSlotConnectionBehavior>();
        var frame = connection.Instance.OnSlotConnectionStart(210.5d, 95.5d);

        Assert.AreEqual(210.5d, graph.LeftOutput.Anchor.Horizontal, 1e-9);
        Assert.AreEqual(95.5d, graph.LeftOutput.Anchor.Vertical, 1e-9);
        Assert.AreEqual(2, graph.LeftOutput.Anchor.Layer);
        Assert.IsNotNull(frame);
        Assert.AreEqual(210.5d, frame!.Links![0].X0, 1e-9);
    }

    [TestMethod]
    public void SlotConnection_PreviewAndReleaseShareTheCoreHitTest()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create(connect: false);
        var cut = RenderConnection(ctx, graph);

        cut.Instance.OnSlotConnectionStart(200d, 85d);

        // Preview candidate comes from SlotHitTestEx on the measured anchor.
        var preview = cut.Instance.OnSlotConnectionMove(323d, 87d, null, 0);
        Assert.IsNotNull(preview);
        Assert.AreSame(graph.RightInput, WorkflowInput.For(graph.Tree).PreviewReceiver);
        Assert.AreEqual(323d, preview!.Links![0].X3, 1e-9);
        Assert.AreEqual(87d, preview.Links[0].Y3, 1e-9);

        // A DOM id pointing at a measured slot far away must not override the Core hit test on release.
        cut.Instance.OnSlotConnectionRelease(900d, 900d, WorkflowRuntimeIds.Get(graph.RightInput), 0);
        Assert.AreEqual(0, graph.Tree.Links.Count, "Core hit test said no slot, so a measured DOM id cannot connect");
        Assert.IsFalse(graph.Tree.VirtualLink.IsVisible);

        // Same coordinates connect on release.
        cut.Instance.OnSlotConnectionStart(200d, 85d);
        cut.Instance.OnSlotConnectionMove(322d, 86d, null, 0);
        cut.Instance.OnSlotConnectionRelease(322d, 86d, null, 0);

        cut.WaitForAssertion(() => Assert.AreEqual(1, graph.Tree.Links.Count), TimeSpan.FromSeconds(2));
        Assert.IsFalse(graph.Tree.VirtualLink.IsVisible, "completion resets the virtual link");
    }

    [TestMethod]
    public void SlotConnection_UnmeasuredSlot_UsesDomIdFallbackForPreviewAndRelease()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create(connect: false);
        graph.RightInput.Anchor = new Anchor(double.NaN, double.NaN, 0);
        var cut = RenderConnection(ctx, graph);
        var receiverId = WorkflowRuntimeIds.Get(graph.RightInput);

        cut.Instance.OnSlotConnectionStart(200d, 85d);
        cut.Instance.OnSlotConnectionMove(500d, 500d, receiverId, 0);

        Assert.AreSame(graph.RightInput, WorkflowInput.For(graph.Tree).PreviewReceiver,
            "an unmeasured slot falls back to the DOM slot id for preview too");

        cut.Instance.OnSlotConnectionRelease(500d, 500d, receiverId, 0);

        cut.WaitForAssertion(() => Assert.AreEqual(1, graph.Tree.Links.Count), TimeSpan.FromSeconds(2));
    }

    [TestMethod]
    public void SlotConnection_CancelAndBlankRelease_ResetTheVirtualLink()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create(connect: false);
        var cut = RenderConnection(ctx, graph);

        cut.Instance.OnSlotConnectionStart(200d, 85d);
        Assert.IsTrue(graph.Tree.VirtualLink.IsVisible);

        cut.Instance.OnSlotConnectionCancel();
        Assert.IsFalse(graph.Tree.VirtualLink.IsVisible);
        Assert.IsNull(WorkflowInput.For(graph.Tree).ConnectionSender);
        Assert.IsNull(cut.Instance.OnSlotConnectionMove(250d, 85d, null, 0), "a late move after cancel returns no frame");

        cut.Instance.OnSlotConnectionStart(200d, 85d);
        cut.Instance.OnSlotConnectionRelease(900d, 900d, null, 0);
        Assert.IsFalse(graph.Tree.VirtualLink.IsVisible);
        Assert.AreEqual(0, graph.Tree.Links.Count);
    }

    [TestMethod]
    public void SlotConnection_Release_RoutesReleasedInputOnce()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create(connect: false);
        var cut = RenderConnection(ctx, graph);
        var events = (IInputEvents)graph.RightInput.GetHelper();
        var released = 0;
        IWorkflowComponent? releasedTarget = null;
        MouseButton releasedButton = MouseButton.None;
        events.Input.PointerReleased += (_, e) =>
        {
            released++;
            releasedTarget = e.Target;
            releasedButton = e.Button;
        };

        cut.Instance.OnSlotConnectionStart(200d, 85d);
        cut.Instance.OnSlotConnectionRelease(322d, 86d, WorkflowRuntimeIds.Get(graph.RightInput), 0);

        Assert.AreEqual(1, released, "the gesture release is routed exactly once");
        Assert.AreSame(graph.RightInput, releasedTarget, "the DOM slot id resolves the route target");
        Assert.AreEqual(MouseButton.Left, releasedButton);
        Assert.AreEqual(1, graph.Tree.Links.Count);
    }

    // ── Slot measurement bridge ────────────────────────────────────────────

    [TestMethod]
    public void SlotMeasurementBatch_WritesTrackedAnchorAndPushesLinkFrame()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        graph.LeftOutput.Anchor = new Anchor(double.NaN, double.NaN, 2);
        var surface = RenderSurfaceWithSlotLayout(ctx, graph, out var slotLayout);

        var batch = Batch(
            surface.Instance.Epoch, frameId: 5, requestId: 1,
            graph.Left, graph.LeftOutput, "210.50", "95.50",
            expectedSlotCount: 1, hostWidth: 160.5, hostHeight: 90.25);
        slotLayout.Instance.OnSlotMeasurementBatch(batch);

        Assert.AreEqual(210.5d, graph.LeftOutput.Anchor.Horizontal, 1e-9, "NaN anchor gets its first write");
        Assert.AreEqual(95.5d, graph.LeftOutput.Anchor.Vertical, 1e-9);
        Assert.AreEqual(2, graph.LeftOutput.Anchor.Layer);
        Assert.AreEqual(160.5d, slotLayout.Instance.LastMeasuredNodeSize.Width, 1e-9);
        Assert.AreEqual(90.25d, slotLayout.Instance.LastMeasuredNodeSize.Height, 1e-9);
        Assert.AreEqual(5L, slotLayout.Instance.LastAcceptedFrameId);

        var frame = surface.Instance.LastBuiltFrame;
        Assert.IsNotNull(frame, "a changed anchor pushes a typed link frame");
        Assert.IsNull(frame!.Nodes, "the link push carries no node geometry");
        Assert.AreEqual(1, frame.Links!.Count);
        Assert.AreEqual(210.5d, frame.Links[0].X0, 1e-9);
    }

    [TestMethod]
    public void SlotMeasurementBatch_RejectsStaleEpochFrameRequestAndNode()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        graph.LeftOutput.Anchor = new Anchor(1d, 2d, 0);
        var surface = RenderSurfaceWithSlotLayout(ctx, graph, out var slotLayout);
        var epoch = surface.Instance.Epoch;
        var id = WorkflowRuntimeIds.Get(graph.LeftOutput);

        slotLayout.Instance.OnSlotMeasurementBatch(new SlotMeasurementBatch
        {
            Epoch = epoch, FrameId = 5, RequestId = 2, NodeId = WorkflowRuntimeIds.Get(graph.Left),
            ExpectedSlotCount = 1, HostWidth = 160d, HostHeight = 90d,
            Slots = new[] { Entry(id, 210d, 95d) },
        });
        Assert.AreEqual(210d, graph.LeftOutput.Anchor.Horizontal, 1e-9);

        // Wrong epoch.
        slotLayout.Instance.OnSlotMeasurementBatch(new SlotMeasurementBatch
        {
            Epoch = epoch + 1, FrameId = 9, RequestId = 1, NodeId = WorkflowRuntimeIds.Get(graph.Left),
            ExpectedSlotCount = 1, Slots = new[] { Entry(id, 300d, 300d) },
        });
        Assert.AreEqual(210d, graph.LeftOutput.Anchor.Horizontal, 1e-9);

        // Wrong node id.
        slotLayout.Instance.OnSlotMeasurementBatch(new SlotMeasurementBatch
        {
            Epoch = epoch, FrameId = 9, RequestId = 1, NodeId = "someone-else",
            ExpectedSlotCount = 1, Slots = new[] { Entry(id, 300d, 300d) },
        });
        Assert.AreEqual(210d, graph.LeftOutput.Anchor.Horizontal, 1e-9);

        // Older frame and older request for the same frame.
        slotLayout.Instance.OnSlotMeasurementBatch(new SlotMeasurementBatch
        {
            Epoch = epoch, FrameId = 4, RequestId = 99, NodeId = WorkflowRuntimeIds.Get(graph.Left),
            ExpectedSlotCount = 1, Slots = new[] { Entry(id, 300d, 300d) },
        });
        slotLayout.Instance.OnSlotMeasurementBatch(new SlotMeasurementBatch
        {
            Epoch = epoch, FrameId = 5, RequestId = 1, NodeId = WorkflowRuntimeIds.Get(graph.Left),
            ExpectedSlotCount = 1, Slots = new[] { Entry(id, 300d, 300d) },
        });
        Assert.AreEqual(210d, graph.LeftOutput.Anchor.Horizontal, 1e-9);

        // A newer request for the same accepted frame is applied.
        slotLayout.Instance.OnSlotMeasurementBatch(new SlotMeasurementBatch
        {
            Epoch = epoch, FrameId = 5, RequestId = 3, NodeId = WorkflowRuntimeIds.Get(graph.Left),
            ExpectedSlotCount = 1, Slots = new[] { Entry(id, 220d, 100d) },
        });
        Assert.AreEqual(220d, graph.LeftOutput.Anchor.Horizontal, 1e-9);

        // A newer node frame of the same node also makes the batch stale.
        while (surface.Instance.LastBuiltFrame is null || surface.Instance.LastBuiltFrame.FrameId < 10)
        {
            surface.Instance.BuildNodeDragFrame(graph.Left);
        }

        var newerNodeFrame = surface.Instance.LastBuiltFrame!.FrameId;
        slotLayout.Instance.OnSlotMeasurementBatch(new SlotMeasurementBatch
        {
            Epoch = epoch, FrameId = newerNodeFrame - 1, RequestId = 50,
            NodeId = WorkflowRuntimeIds.Get(graph.Left), ExpectedSlotCount = 1,
            Slots = new[] { Entry(id, 400d, 400d) },
        });
        Assert.AreEqual(220d, graph.LeftOutput.Anchor.Horizontal, 1e-9);
        Assert.AreEqual(5L, slotLayout.Instance.LastAcceptedFrameId);
    }

    [TestMethod]
    public void SlotMeasurementBatch_HiddenPartCompletes_VisibleUnmeasuredPartRetries()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create(connect: false);
        graph.LeftOutput.Anchor = new Anchor(0d, 0d, 2);
        var hidden = new SlotDefaultViewModel { Anchor = new Anchor(double.NaN, double.NaN, 1) };
        graph.Left.GetHelper().CreateSlot(hidden);
        var outputId = WorkflowRuntimeIds.Get(graph.LeftOutput);
        var hiddenId = WorkflowRuntimeIds.Get(hidden);
        var surface = RenderSurfaceWithSlotLayout(ctx, graph, out var slotLayout);
        var epoch = surface.Instance.Epoch;
        var nodeId = WorkflowRuntimeIds.Get(graph.Left);

        // One visible measured slot + one hidden slot: hidden is a steady state, the pass certifies.
        slotLayout.Instance.OnSlotMeasurementBatch(new SlotMeasurementBatch
        {
            Epoch = epoch, FrameId = 2, RequestId = 1, NodeId = nodeId,
            ExpectedSlotCount = 2, HostWidth = 160d, HostHeight = 90d,
            Slots = new[]
            {
                Entry(outputId, 210d, 95d),
                new SlotMeasurementEntry { SlotId = hiddenId, IsMeasured = false, IsVisible = false },
            },
        });
        Assert.AreEqual(210d, graph.LeftOutput.Anchor.Horizontal, 1e-9);
        Assert.IsTrue(double.IsNaN(hidden.Anchor.Horizontal), "a hidden slot is not written");
        var passes = slotLayout.Instance.PipelinePassCount;
        var afterPass = slotLayout.Instance.LastAcceptedRequestId;

        slotLayout.Instance.OnSlotMeasurementBatch(new SlotMeasurementBatch
        {
            Epoch = epoch, FrameId = 2, RequestId = 2, NodeId = nodeId,
            ExpectedSlotCount = 2, HostWidth = 160d, HostHeight = 90d,
            Slots = new[]
            {
                Entry(outputId, 210d, 95d),
                new SlotMeasurementEntry { SlotId = hiddenId, IsMeasured = false, IsVisible = false },
            },
        });
        Assert.AreEqual(afterPass + 1, slotLayout.Instance.LastAcceptedRequestId);
        Assert.AreEqual(passes, slotLayout.Instance.PipelinePassCount,
            "an identical complete batch is certified and skipped by the Core stamp");

        // One visible slot that is not laid out yet: transient, so the stamp is not certified and retries.
        slotLayout.Instance.OnSlotMeasurementBatch(new SlotMeasurementBatch
        {
            Epoch = epoch, FrameId = 2, RequestId = 3, NodeId = nodeId,
            ExpectedSlotCount = 2, HostWidth = 160d, HostHeight = 90d,
            Slots = new[]
            {
                Entry(outputId, 210d, 95d),
                new SlotMeasurementEntry { SlotId = hiddenId, IsMeasured = false, IsVisible = true },
            },
        });
        passes = slotLayout.Instance.PipelinePassCount;

        slotLayout.Instance.OnSlotMeasurementBatch(new SlotMeasurementBatch
        {
            Epoch = epoch, FrameId = 2, RequestId = 4, NodeId = nodeId,
            ExpectedSlotCount = 2, HostWidth = 160d, HostHeight = 90d,
            Slots = new[]
            {
                Entry(outputId, 210d, 95d),
                new SlotMeasurementEntry { SlotId = hiddenId, IsMeasured = false, IsVisible = true },
            },
        });
        Assert.AreEqual(passes + 1, slotLayout.Instance.PipelinePassCount,
            "an incomplete pass leaves the stamp uncertified so the next measurement runs again");
    }

    [TestMethod]
    public void SlotMeasurementBatch_MissingExpectedPart_IsIncomplete()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create(connect: false);
        graph.LeftOutput.Anchor = new Anchor(0d, 0d, 0);
        var extra = new SlotDefaultViewModel { Anchor = new Anchor(double.NaN, double.NaN, 0) };
        graph.Left.GetHelper().CreateSlot(extra);
        var surface = RenderSurfaceWithSlotLayout(ctx, graph, out var slotLayout);
        var outputId = WorkflowRuntimeIds.Get(graph.LeftOutput);

        // Model expects two slots; the DOM only reported one => found < expected => incomplete.
        slotLayout.Instance.OnSlotMeasurementBatch(new SlotMeasurementBatch
        {
            Epoch = surface.Instance.Epoch, FrameId = 3, RequestId = 1,
            NodeId = WorkflowRuntimeIds.Get(graph.Left),
            ExpectedSlotCount = 1, HostWidth = 160d, HostHeight = 90d,
            Slots = new[] { Entry(outputId, 215d, 97d) },
        });
        Assert.AreEqual(215d, graph.LeftOutput.Anchor.Horizontal, 1e-9,
            "the measured part still writes even when the pass is incomplete");
        var passes = slotLayout.Instance.PipelinePassCount;

        slotLayout.Instance.OnSlotMeasurementBatch(new SlotMeasurementBatch
        {
            Epoch = surface.Instance.Epoch, FrameId = 3, RequestId = 2,
            NodeId = WorkflowRuntimeIds.Get(graph.Left),
            ExpectedSlotCount = 1, HostWidth = 160d, HostHeight = 90d,
            Slots = new[] { Entry(outputId, 215d, 97d) },
        });
        Assert.AreEqual(passes + 1, slotLayout.Instance.PipelinePassCount,
            "a missing expected slot keeps the stamp uncertified");
    }

    // ── Tools ─────────────────────────────────────────────────────────────

    private static IRenderedComponent<WorkflowNodeDragBehavior> RenderDrag(BunitContext ctx, TestGraph graph)
    {
        var surface = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false)
            .Add(x => x.ChildContent, canvas => builder =>
            {
                builder.OpenComponent<WorkflowNodeDragBehavior>(0);
                builder.AddAttribute(1, nameof(WorkflowNodeDragBehavior.Node), graph.Left);
                builder.AddAttribute(2, nameof(WorkflowNodeDragBehavior.IsEnabled), false);
                builder.CloseComponent();
            }));
        return surface.FindComponent<WorkflowNodeDragBehavior>();
    }

    private static IRenderedComponent<WorkflowSlotConnectionBehavior> RenderConnection(BunitContext ctx, TestGraph graph)
    {
        var surface = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, graph.Tree)
            .Add(x => x.IsEnabled, false)
            .Add(x => x.ChildContent, canvas => builder =>
            {
                builder.OpenComponent<WorkflowSlotConnectionBehavior>(0);
                builder.AddAttribute(1, nameof(WorkflowSlotConnectionBehavior.Slot), graph.LeftOutput);
                builder.AddAttribute(2, nameof(WorkflowSlotConnectionBehavior.Tree), graph.Tree);
                builder.AddAttribute(3, nameof(WorkflowSlotConnectionBehavior.IsEnabled), false);
                builder.CloseComponent();
            }));
        return surface.FindComponent<WorkflowSlotConnectionBehavior>();
    }

    private static IRenderedComponent<WorkflowSurfaceBehavior> RenderSurfaceWithSlotLayout(
        BunitContext ctx, TestGraph graph, out IRenderedComponent<WorkflowSlotLayoutBehavior> slotLayout)
    {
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
        slotLayout = surface.FindComponent<WorkflowSlotLayoutBehavior>();
        return surface;
    }

    private static SlotMeasurementEntry Entry(string slotId, double x, double y)
        => new() { SlotId = slotId, CanvasLocalX = x, CanvasLocalY = y, IsMeasured = true, IsVisible = true };

    private static SlotMeasurementBatch Batch(
        int epoch, long frameId, long requestId, INodeComponent node, ISlotComponent slot,
        string x, string y, int expectedSlotCount, double hostWidth, double hostHeight)
        => new()
        {
            Epoch = epoch,
            FrameId = frameId,
            RequestId = requestId,
            NodeId = WorkflowRuntimeIds.Get(node),
            ExpectedSlotCount = expectedSlotCount,
            HostWidth = hostWidth,
            HostHeight = hostHeight,
            Slots = new[]
            {
                new SlotMeasurementEntry
                {
                    SlotId = WorkflowRuntimeIds.Get(slot),
                    CanvasLocalX = double.Parse(x, System.Globalization.CultureInfo.InvariantCulture),
                    CanvasLocalY = double.Parse(y, System.Globalization.CultureInfo.InvariantCulture),
                    IsMeasured = true,
                    IsVisible = true,
                },
            },
        };
}
