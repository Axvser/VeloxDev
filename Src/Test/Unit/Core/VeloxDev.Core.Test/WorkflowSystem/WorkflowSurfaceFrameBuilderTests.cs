using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem;

/// <summary>
/// Contracts of the shared surface frame: collapsed node geometry, Core control points and final SVG
/// paths, frame translate/extent with the fixed ruler reserve, content extents, and the serialized shape
/// the client reads.
/// </summary>
[TestClass]
public sealed class WorkflowSurfaceFrameBuilderTests
{
    private const double Pull = 40d;

    // ── Node geometry ───────────────────────────────────────────────────────

    [TestMethod]
    public void BuildNode_AtScaleOne_ReportsAnchorAndSizeWithCardScale()
    {
        var node = Node(40d, 40d, 160d, 90d);

        var geometry = WorkflowSurfaceFrameBuilder.BuildNode(node, "n1", designWidth: 260d);

        Assert.IsNotNull(geometry);
        Assert.AreEqual("n1", geometry!.Id);
        Assert.AreEqual(40d, geometry.Left, 1e-9);
        Assert.AreEqual(40d, geometry.Top, 1e-9);
        Assert.AreEqual(160d, geometry.Width, 1e-9);
        Assert.AreEqual(90d, geometry.Height, 1e-9);
        Assert.AreEqual(260d, geometry.DesignWidth, 1e-9);
        Assert.AreEqual(160d / 260d, geometry.CardScale, 1e-9);
    }

    [TestMethod]
    public void BuildNode_AtHigherCollapseScale_CollapsesTowardOrigin()
    {
        var tree = Tree();
        var node = Node(80d, 60d, 160d, 90d);
        tree.GetHelper().CreateNode(node);
        tree.Layout.Scale = new Scale(2d, 2d);

        var geometry = WorkflowSurfaceFrameBuilder.BuildNode(node, "n1");

        Assert.IsNotNull(geometry);
        Assert.AreEqual(40d, geometry!.Left, 1e-9);
        Assert.AreEqual(30d, geometry.Top, 1e-9);
        Assert.AreEqual(80d, geometry.Width, 1e-9);
        Assert.AreEqual(45d, geometry.Height, 1e-9);
        Assert.AreEqual(0d, geometry.CardScale, "no design width means no backend card scale");
    }

    [TestMethod]
    public void BuildNode_AtLowerCollapseScale_ExpandsCollapsedBounds()
    {
        var tree = Tree();
        var node = Node(40d, 40d, 80d, 50d);
        tree.GetHelper().CreateNode(node);
        tree.Layout.Scale = new Scale(0.5d, 0.5d);

        var geometry = WorkflowSurfaceFrameBuilder.BuildNode(node, "n1");

        Assert.IsNotNull(geometry);
        Assert.AreEqual(80d, geometry!.Left, 1e-9);
        Assert.AreEqual(80d, geometry.Top, 1e-9);
        Assert.AreEqual(160d, geometry.Width, 1e-9);
        Assert.AreEqual(100d, geometry.Height, 1e-9);
    }

    [TestMethod]
    public void BuildNode_NegativeQuadrant_StaysNegative()
    {
        var tree = Tree();
        var node = Node(-120d, -80d, 160d, 90d);
        tree.GetHelper().CreateNode(node);
        tree.Layout.Scale = new Scale(2d, 2d);

        var geometry = WorkflowSurfaceFrameBuilder.BuildNode(node, "n1");

        Assert.IsNotNull(geometry);
        Assert.AreEqual(-60d, geometry!.Left, 1e-9);
        Assert.AreEqual(-40d, geometry.Top, 1e-9);
    }

    [TestMethod]
    public void BuildNode_ZeroSizeOrNonFiniteAnchor_IsSkipped()
    {
        Assert.IsNull(WorkflowSurfaceFrameBuilder.BuildNode(Node(0d, 0d, 0d, 10d), "zero"));
        Assert.IsNull(WorkflowSurfaceFrameBuilder.BuildNode(Node(double.NaN, 0d, 10d, 10d), "nan"));
        Assert.IsNull(WorkflowSurfaceFrameBuilder.BuildNode(null, "none"));
    }

    [TestMethod]
    public void BuildNodes_IsDeterministicInEnumerationOrderAndSkipsUnusableNodes()
    {
        var good = Node(10d, 20d, 160d, 90d);
        var bad = Node(0d, 0d, 0d, 0d);
        var ids = new Dictionary<object, string> { [good] = "good", [bad] = "bad" };

        var first = WorkflowSurfaceFrameBuilder.BuildNodes(new INodeComponent[] { good, bad }, idSelector: o => ids[o], designWidth: _ => 260d);
        var second = WorkflowSurfaceFrameBuilder.BuildNodes(new INodeComponent[] { good, bad }, idSelector: o => ids[o], designWidth: _ => 260d);

        Assert.AreEqual(1, first.Count);
        Assert.AreEqual(first[0].Id, second[0].Id);
        Assert.AreEqual(first[0].Left, second[0].Left);
        Assert.AreEqual(first[0].CardScale, second[0].CardScale);
    }

    // ── Link geometry & path formatting ────────────────────────────────────

    [TestMethod]
    public void BuildLink_ControlPointsComeFromCoreAndPathsAreFinal()
    {
        var (link, sender, receiver) = ConnectedPair();

        var geometry = WorkflowSurfaceFrameBuilder.BuildLink(link, "l1", pullMinimum: Pull);

        Assert.IsNotNull(geometry);
        var points = LinkCurve.LinkCurvePoints(
            link, sender.Anchor.Horizontal, sender.Anchor.Vertical,
            receiver.Anchor.Horizontal, receiver.Anchor.Vertical, Pull);

        Assert.AreEqual(points[0].X, geometry!.X0, 1e-9);
        Assert.AreEqual(points[0].Y, geometry.Y0, 1e-9);
        Assert.AreEqual(points[1].X, geometry.X1, 1e-9);
        Assert.AreEqual(points[1].Y, geometry.Y1, 1e-9);
        Assert.AreEqual(points[2].X, geometry.X2, 1e-9);
        Assert.AreEqual(points[2].Y, geometry.Y2, 1e-9);
        Assert.AreEqual(points[3].X, geometry.X3, 1e-9);
        Assert.AreEqual(points[3].Y, geometry.Y3, 1e-9);

        var expectedCubic = FormattableString.Invariant(
            $"M {points[0].X:F1},{points[0].Y:F1} C {points[1].X:F1},{points[1].Y:F1} {points[2].X:F1},{points[2].Y:F1} {points[3].X:F1},{points[3].Y:F1}");
        Assert.AreEqual(expectedCubic, geometry.CubicPath);
        Assert.AreEqual(
            WorkflowLinkPathFormatter.PolylinePath(
                LinkCurve.FromCubic(
                    points[0].X, points[0].Y, points[1].X, points[1].Y,
                    points[2].X, points[2].Y, points[3].X, points[3].Y)),
            geometry.PolylinePath);
    }

    [TestMethod]
    public void BuildLink_IsDeterministicAcrossRepeatedCalls()
    {
        var (link, _, _) = ConnectedPair();

        var first = WorkflowSurfaceFrameBuilder.BuildLink(link, "l1");
        var second = WorkflowSurfaceFrameBuilder.BuildLink(link, "l1");

        Assert.AreEqual(first!.CubicPath, second!.CubicPath);
        Assert.AreEqual(first.PolylinePath, second.PolylinePath);
    }

    [TestMethod]
    public void BuildLink_ScaleFactorPredictsCollapsedEndpoints()
    {
        var (link, sender, receiver) = ConnectedPair();

        var geometry = WorkflowSurfaceFrameBuilder.BuildLink(link, "l1", scaleFactor: 0.5d, pullMinimum: Pull);

        Assert.IsNotNull(geometry);
        Assert.AreEqual(sender.Anchor.Horizontal * 0.5d, geometry!.X0, 1e-9);
        Assert.AreEqual(sender.Anchor.Vertical * 0.5d, geometry.Y0, 1e-9);
        Assert.AreEqual(receiver.Anchor.Horizontal * 0.5d, geometry.X3, 1e-9);
        Assert.AreEqual(receiver.Anchor.Vertical * 0.5d, geometry.Y3, 1e-9);
    }

    [TestMethod]
    public void BuildLink_SlotOverridesReplaceAnchorWithoutScaling()
    {
        var (link, _, _) = ConnectedPair();
        var overrides = new Dictionary<ISlotComponent, (double X, double Y)>
        {
            [link.Sender!] = (210d, 95d),
            [link.Receiver!] = (330d, 95d),
        };

        var geometry = WorkflowSurfaceFrameBuilder.BuildLink(link, "l1", scaleFactor: 0.5d, slotOverrides: overrides);

        Assert.IsNotNull(geometry);
        Assert.AreEqual(210d, geometry!.X0, 1e-9);
        Assert.AreEqual(95d, geometry.Y0, 1e-9);
        Assert.AreEqual(330d, geometry.X3, 1e-9);
        Assert.AreEqual(95d, geometry.Y3, 1e-9);
    }

    [TestMethod]
    public void BuildLink_SlotScaleSelectorPredictsEachEndpointFromItsMeasuredScale()
    {
        var (link, sender, receiver) = ConnectedPair();

        // Sender was last measured at scale 1, receiver at scale 2; the surface is now at scale 4.
        double ScaleOf(ISlotComponent slot)
            => ReferenceEquals(slot, sender) ? 1d : ReferenceEquals(slot, receiver) ? 2d : 0d;

        var geometry = WorkflowSurfaceFrameBuilder.BuildLink(
            link, "l1", scaleFactor: 0.25d, pullMinimum: Pull,
            slotScaleSelector: ScaleOf, currentScale: 4d);

        Assert.IsNotNull(geometry);
        Assert.AreEqual(sender.Anchor.Horizontal / 4d, geometry!.X0, 1e-9);
        Assert.AreEqual(sender.Anchor.Vertical / 4d, geometry.Y0, 1e-9);
        Assert.AreEqual(receiver.Anchor.Horizontal * 2d / 4d, geometry.X3, 1e-9);
        Assert.AreEqual(receiver.Anchor.Vertical * 2d / 4d, geometry.Y3, 1e-9);
    }

    [TestMethod]
    public void BuildLink_UnknownSlotScaleFallsBackToScaleFactor()
    {
        var (link, _, _) = ConnectedPair();

        var geometry = WorkflowSurfaceFrameBuilder.BuildLink(
            link, "l1", scaleFactor: 0.5d, pullMinimum: Pull,
            slotScaleSelector: _ => 0d, currentScale: 4d);

        Assert.IsNotNull(geometry);
        Assert.AreEqual(100d, geometry!.X0, 1e-9);
        Assert.AreEqual(150d, geometry.X3, 1e-9);
    }

    [TestMethod]
    public void BuildLinks_PassesSlotScaleSelectorAndCurrentScaleToEachLink()
    {
        var (link, sender, receiver) = ConnectedPair();

        var links = WorkflowSurfaceFrameBuilder.BuildLinks(
            new[] { link }, _ => "l1",
            scaleFactor: 0.25d,
            pullMinimum: Pull,
            slotScaleSelector: slot => ReferenceEquals(slot, sender) ? 1d : 2d,
            currentScale: 4d);

        Assert.AreEqual(1, links.Count);
        Assert.AreEqual(sender.Anchor.Horizontal / 4d, links[0].X0, 1e-9);
        Assert.AreEqual(receiver.Anchor.Horizontal * 2d / 4d, links[0].X3, 1e-9);
    }

    [TestMethod]
    public void BuildLink_NonFiniteSlotAnchor_IsSkipped()
    {
        var (link, sender, _) = ConnectedPair();
        sender.Anchor = new Anchor(double.NaN, double.NaN, 0);

        Assert.IsNull(WorkflowSurfaceFrameBuilder.BuildLink(link, "l1"));
    }

    [TestMethod]
    public void PolylinePath_EmptyCurve_IsEmpty()
    {
        Assert.AreEqual(string.Empty, WorkflowLinkPathFormatter.PolylinePath(null));
        var degenerate = LinkCurve.FromPoints(new[] { 1d, 1d }, new[] { 2d, 2d });
        Assert.AreEqual(string.Empty, WorkflowLinkPathFormatter.PolylinePath(degenerate));
    }

    [TestMethod]
    public void PolylinePath_StartsWithMoveThenLinePerSample()
    {
        var curve = LinkCurve.FromCubic(0d, 0d, 10d, 0d, 20d, 0d, 30d, 0d, 4);
        var path = WorkflowLinkPathFormatter.PolylinePath(curve);

        Assert.AreEqual(
            "M0,0L10,0L20,0L30,0",
            path);
    }

    // ── Frame assembly ────────────────────────────────────────────────────

    [TestMethod]
    public void BuildFrame_WithRulerReserve_AddsReserveToTranslateAndExtent()
    {
        var tree = Tree();
        tree.Layout.NegativeOffset = new Offset(50d, 30d);

        var frame = WorkflowSurfaceFrameBuilder.BuildFrame(
            tree, viewportWidth: 800d, viewportHeight: 600d,
            rulerReserve: 28d, contentWidth: 2000d, contentHeight: 1500d,
            scrollX: 120d, scrollY: 80d, frameId: 7, epoch: 3);

        Assert.AreEqual(7, frame.FrameId);
        Assert.AreEqual(3, frame.Epoch);
        Assert.AreEqual(50d, frame.LayoutX, 1e-9);
        Assert.AreEqual(30d, frame.LayoutY, 1e-9);
        Assert.AreEqual(78d, frame.TranslateX, 1e-9);
        Assert.AreEqual(58d, frame.TranslateY, 1e-9);
        Assert.AreEqual(2028d, frame.ExtentWidth, 1e-9);
        Assert.AreEqual(1528d, frame.ExtentHeight, 1e-9);
        Assert.AreEqual(120d, frame.ScrollX);
        Assert.AreEqual(80d, frame.ScrollY);
        Assert.AreEqual(28d, frame.RulerReserve, 1e-9);
        Assert.IsNull(frame.Nodes);
        Assert.IsNull(frame.Links);
    }

    [TestMethod]
    public void BuildFrame_NullScroll_LeavesViewportUntouched()
    {
        var tree = Tree();

        var frame = WorkflowSurfaceFrameBuilder.BuildFrame(
            tree, 800d, 600d, 28d, 2000d, 1500d, null, null, 1, 1);

        Assert.IsNull(frame.ScrollX);
        Assert.IsNull(frame.ScrollY);
    }

    [TestMethod]
    public void BuildFrame_SerializesCamelCaseContractFields()
    {
        var tree = Tree();
        var frame = WorkflowSurfaceFrameBuilder.BuildFrame(
            tree, 800d, 600d, 28d, 2000d, 1500d, 10d, 20d, 9, 2,
            nodes: new[] { WorkflowSurfaceFrameBuilder.BuildNode(Node(1d, 2d, 30d, 40d), "n1", 30d)! });

        var json = JsonSerializer.Serialize(frame, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        StringAssert.Contains(json, "\"frameId\":9");
        StringAssert.Contains(json, "\"epoch\":2");
        StringAssert.Contains(json, "\"layoutX\":");
        StringAssert.Contains(json, "\"translateX\":28");
        StringAssert.Contains(json, "\"extentWidth\":2028");
        StringAssert.Contains(json, "\"scrollX\":10");
        StringAssert.Contains(json, "\"scrollY\":20");
        StringAssert.Contains(json, "\"rulerReserve\":28");
        StringAssert.Contains(json, "\"nodes\":[");
        StringAssert.Contains(json, "\"id\":\"n1\"");
        StringAssert.Contains(json, "\"cardScale\":1");
        StringAssert.Contains(json, "\"links\":null");
    }

    [TestMethod]
    public void BuildFrame_CarriesDragMetadataAndSerializesItCamelCase()
    {
        var tree = Tree();
        var drag = new WorkflowNodeDragFrame
        {
            SessionId = 7,
            NodeId = "n1",
            Accepted = false,
            Active = false,
        };
        var frame = WorkflowSurfaceFrameBuilder.BuildFrame(
            tree, 800d, 600d, 28d, 2000d, 1500d, null, null, 12, 4,
            nodes: new[] { WorkflowSurfaceFrameBuilder.BuildNode(Node(1d, 2d, 30d, 40d), "n1")! },
            drag: drag);

        Assert.AreSame(drag, frame.Drag);
        var json = JsonSerializer.Serialize(frame, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        StringAssert.Contains(json, "\"drag\":{");
        StringAssert.Contains(json, "\"sessionId\":7");
        StringAssert.Contains(json, "\"nodeId\":\"n1\"");
        StringAssert.Contains(json, "\"accepted\":false");
        StringAssert.Contains(json, "\"active\":false");
    }

    // ── Content extent ────────────────────────────────────────────────────

    [TestMethod]
    public void ComputeContentExtent_UsesModelSizeWhenItDominates()
    {
        var layout = new CanvasLayout(); // default ActualSize 1920×1080
        var (w, h) = WorkflowSurfaceFrameBuilder.ComputeContentExtent(
            layout, maxNodeRight: 300d, maxNodeBottom: 200d, viewportWidth: 800d, viewportHeight: 400d);

        Assert.AreEqual(1920d, w, 1e-9);
        Assert.AreEqual(1080d, h, 1e-9);
    }

    [TestMethod]
    public void ComputeContentExtent_UsesNodeAndViewportMarginsWhenTheyDominate()
    {
        var layout = new CanvasLayout { OriginSize = new Size(100d, 100d) };

        var (w, h) = WorkflowSurfaceFrameBuilder.ComputeContentExtent(
            layout, maxNodeRight: 1200d, maxNodeBottom: 900d, viewportWidth: 2000d, viewportHeight: 500d);

        Assert.AreEqual(2600d, w, 1e-9); // viewport 2000 + 600 > node 1200 + 200
        Assert.AreEqual(1100d, h, 1e-9); // node 900 + 200 > viewport 500 + 600
    }

    [TestMethod]
    public void ComputeContentExtent_ModelActualSizeIncludesOverscrollGrowth()
    {
        var layout = new CanvasLayout { NegativeOffset = new Offset(300d, 150d) };

        var (w, h) = WorkflowSurfaceFrameBuilder.ComputeContentExtent(
            layout, 0d, 0d, 800d, 600d);

        Assert.AreEqual(2220d, w, 1e-9); // 1920 + 300
        Assert.AreEqual(1230d, h, 1e-9); // 1080 + 150
    }

    // ── Tools ─────────────────────────────────────────────────────────────

    private static TreeDefaultViewModel Tree()
    {
        var tree = new TreeDefaultViewModel();
        tree.SetHelper(new TreeHelper(200d));
        return tree;
    }

    private static NodeDefaultViewModel Node(double x, double y, double width, double height)
        => new()
        {
            Anchor = new Anchor(x, y, 0),
            Size = new Size(width, height),
        };

    private static (LinkDefaultViewModel Link, SlotDefaultViewModel Sender, SlotDefaultViewModel Receiver) ConnectedPair()
    {
        var tree = Tree();
        var senderNode = Node(40d, 40d, 160d, 90d);
        var receiverNode = Node(300d, 60d, 160d, 90d);
        var sender = new SlotDefaultViewModel { Anchor = new Anchor(200d, 85d, 0) };
        var receiver = new SlotDefaultViewModel { Anchor = new Anchor(300d, 105d, 0) };
        senderNode.GetHelper().CreateSlot(sender);
        receiverNode.GetHelper().CreateSlot(receiver);
        tree.GetHelper().CreateNode(senderNode);
        tree.GetHelper().CreateNode(receiverNode);
        tree.GetHelper().SendConnection(sender);
        tree.GetHelper().ReceiveConnection(receiver);

        var link = tree.Links[0];
        return (link as LinkDefaultViewModel ?? new LinkDefaultViewModel { Sender = sender, Receiver = receiver },
            sender, receiver);
    }
}
