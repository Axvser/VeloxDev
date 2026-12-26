using Bunit;
using VeloxDev.AdapterTestKit;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.Razor.Headless.Tests.Tests;

// Fast wheel bursts advance the collapse scale several times before the browser's slot measurement
// returns. Link frames must predict each endpoint from that endpoint's own measured scale instead of
// assuming every slot anchor belongs to the previous zoom step.
[TestClass]
public sealed class ZoomLinkFrameTests
{
    [TestMethod]
    public async Task WheelZoom_TwoStepsWithoutSlotMeasurement_PredictsLinksFromRecordedAnchors()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var surface = RenderSurface(ctx, graph, out var leftLayout, out var rightLayout);

        // Both slots were measured at scale 1.
        Measure(surface, leftLayout, graph, graph.Left, graph.LeftOutput, 200d, 85d, frameId: 0);
        Measure(surface, rightLayout, graph, graph.Right, graph.RightInput, 320d, 85d, frameId: 0);

        await surface.Instance.OnWheelZoom(120, 0d, 0d, 800d, 600d, 8000d, 6000d);
        var first = surface.Instance.LastBuiltFrame!;
        Assert.AreEqual(200d * 1.1d, graph.LeftOutput.Anchor.Horizontal, 1e-6,
            "the model anchor moves with the frame so late template renders use the same geometry");
        Assert.AreEqual(320d * 1.1d, graph.RightInput.Anchor.Horizontal, 1e-6);
        Assert.AreEqual(200d * 1.1d, first.Links![0].X0, 1e-6);
        Assert.AreEqual(320d * 1.1d, first.Links[0].X3, 1e-6);

        // No measurement arrives between the two steps: both anchors were folded to the previous scale,
        // so the next step folds them again without double-scaling the old coordinates.
        await surface.Instance.OnWheelZoom(120, 0d, 0d, 800d, 600d, 8000d, 6000d);
        var second = surface.Instance.LastBuiltFrame!;
        Assert.AreEqual(200d * 1.21d, graph.LeftOutput.Anchor.Horizontal, 1e-6);
        Assert.AreEqual(320d * 1.21d, graph.RightInput.Anchor.Horizontal, 1e-6);
        Assert.AreEqual(200d * 1.21d, second.Links![0].X0, 1e-6);
        Assert.AreEqual(320d * 1.21d, second.Links[0].X3, 1e-6);
    }

    [TestMethod]
    public async Task SlotMeasurementAfterFirstZoom_PartialLinkFrameUsesCurrentScaleForUnmeasuredEndpoint()
    {
        using var ctx = new BunitContext();
        var graph = TestGraph.Create();
        var surface = RenderSurface(ctx, graph, out var leftLayout, out var rightLayout);

        Measure(surface, leftLayout, graph, graph.Left, graph.LeftOutput, 200d, 85d, frameId: 0);
        Measure(surface, rightLayout, graph, graph.Right, graph.RightInput, 320d, 85d, frameId: 0);

        await surface.Instance.OnWheelZoom(120, 0d, 0d, 800d, 600d, 8000d, 6000d);
        var zoomFrame = surface.Instance.LastBuiltFrame!;

        // Only the sender node has been re-measured at the new scale; the receiver anchor is still the
        // scale-1 value. The partial frame pushed by the sender's batch must predict the receiver at
        // the current scale instead of drawing the link endpoint at its old collapsed position.
        Measure(surface, leftLayout, graph, graph.Left, graph.LeftOutput, 220d, 93.5d, frameId: zoomFrame.FrameId);
        var partial = surface.Instance.LastBuiltFrame!;
        Assert.AreEqual(220d, partial.Links![0].X0, 1e-6);
        Assert.AreEqual(320d * 1.1d, partial.Links[0].X3, 1e-6);

        // A second zoom step without re-measuring the receiver keeps both endpoints exact: the sender
        // anchor is recorded at scale 1/1.1 and the receiver anchor at scale 1.
        await surface.Instance.OnWheelZoom(120, 0d, 0d, 800d, 600d, 8000d, 6000d);
        var second = surface.Instance.LastBuiltFrame!;
        Assert.AreEqual(220d * 1.1d, second.Links![0].X0, 1e-6);
        Assert.AreEqual(320d * 1.21d, second.Links[0].X3, 1e-6);
    }

    private static IRenderedComponent<WorkflowSurfaceBehavior> RenderSurface(
        BunitContext ctx, TestGraph graph,
        out IRenderedComponent<WorkflowSlotLayoutBehavior> leftLayout,
        out IRenderedComponent<WorkflowSlotLayoutBehavior> rightLayout)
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
                builder.OpenComponent<WorkflowSlotLayoutBehavior>(3);
                builder.AddAttribute(4, nameof(WorkflowSlotLayoutBehavior.Node), graph.Right);
                builder.AddAttribute(5, nameof(WorkflowSlotLayoutBehavior.IsEnabled), false);
                builder.CloseComponent();
            }));
        var layouts = surface.FindComponents<WorkflowSlotLayoutBehavior>();
        leftLayout = layouts[0];
        rightLayout = layouts[1];
        return surface;
    }

    private static void Measure(
        IRenderedComponent<WorkflowSurfaceBehavior> surface,
        IRenderedComponent<WorkflowSlotLayoutBehavior> layout,
        TestGraph graph,
        INodeComponent node,
        ISlotComponent slot,
        double x,
        double y,
        long frameId)
    {
        layout.Instance.OnSlotMeasurementBatch(new SlotMeasurementBatch
        {
            Epoch = surface.Instance.Epoch,
            FrameId = frameId,
            RequestId = 1,
            NodeId = WorkflowRuntimeIds.Get(node),
            ExpectedSlotCount = 1,
            HostWidth = 160d,
            HostHeight = 90d,
            Slots = new[]
            {
                new SlotMeasurementEntry
                {
                    SlotId = WorkflowRuntimeIds.Get(slot),
                    CanvasLocalX = x,
                    CanvasLocalY = y,
                    IsMeasured = true,
                    IsVisible = true,
                },
            },
        });
    }
}
