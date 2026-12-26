using System.Linq;
using System.Text.Json;
using VeloxDev.WebAssembly;

namespace VeloxDev.Core.WebAssembly.Test;

[TestClass]
public sealed class SurfaceBackendTests
{
    private static readonly WebAssemblySurfaceService Service = new(null!);

    private static string Json(object value) => JsonSerializer.Serialize(value, WebAssemblyRuntime.JsonOptions);

    private static string SyncSample(double scale = 1d)
    {
        var sync = new
        {
            sessionId = "test",
            viewportWidth = 800d,
            viewportHeight = 600d,
            rulerReserve = 28d,
            layout = new
            {
                originWidth = 1920d,
                originHeight = 1080d,
                positiveX = 0d,
                positiveY = 0d,
                negativeX = 320d,
                negativeY = 260d,
                scaleX = scale,
                scaleY = scale,
                zoomCenter = 1,
            },
            nodes = new[]
            {
                new
                {
                    id = "n1", anchorX = 100d, anchorY = 80d, layer = 0, width = 200d, height = 120d, designWidth = 260d,
                    slots = new[] { new { id = "s1", anchorX = 200d, anchorY = 140d, layer = 0, measuredScale = scale } },
                },
                new
                {
                    id = "n2", anchorX = 420d, anchorY = 220d, layer = 0, width = 180d, height = 100d, designWidth = 0d,
                    slots = new[] { new { id = "s2", anchorX = 420d, anchorY = 220d, layer = 0, measuredScale = scale } },
                },
            },
            links = new[]
            {
                new { id = "l1", senderId = "s1", receiverId = "s2", isVisible = true },
            },
        };
        return Json(sync);
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [TestMethod]
    public void Sync_ComputesContentExtentAndLayoutFacts()
    {
        var result = Parse(Service.Sync(SyncSample()));
        Assert.AreEqual(2240d, result.GetProperty("actualWidth").GetDouble());
        Assert.IsTrue(result.GetProperty("contentWidth").GetDouble() > 0d);
        Assert.AreEqual(1d, result.GetProperty("scaleX").GetDouble());
    }

    [TestMethod]
    public void Frame_CarriesNodeAndLinkGeometryFromCoreBuilders()
    {
        Service.Sync(SyncSample());
        var frame = Parse(Service.Frame(Json(new
        {
            sessionId = "test",
            frameId = 1L,
            epoch = 1,
            viewportWidth = 800d,
            viewportHeight = 600d,
            rulerReserve = 28d,
            scrollX = 10d,
            scrollY = 20d,
            includeNodes = true,
            includeLinks = true,
        })));

        var nodes = frame.GetProperty("nodes");
        Assert.AreEqual(2, nodes.GetArrayLength());
        Assert.AreEqual("n1", nodes[0].GetProperty("id").GetString());
        Assert.AreEqual(100d, nodes[0].GetProperty("left").GetDouble());
        Assert.AreEqual(120d, nodes[0].GetProperty("height").GetDouble());

        var links = frame.GetProperty("links");
        Assert.AreEqual(1, links.GetArrayLength());
        Assert.AreEqual("l1", links[0].GetProperty("linkId").GetString());
        Assert.IsFalse(string.IsNullOrWhiteSpace(links[0].GetProperty("cubicPath").GetString()));
        Assert.IsFalse(string.IsNullOrWhiteSpace(links[0].GetProperty("polylinePath").GetString()));
        Assert.AreEqual(10d, frame.GetProperty("scrollX").GetDouble());
        Assert.AreEqual(20d, frame.GetProperty("scrollY").GetDouble());
    }

    [TestMethod]
    public void Zoom_ChangesScaleReturnsFrameAndPredictsSlotAnchors()
    {
        Service.Sync(SyncSample());
        var result = Parse(Service.Zoom(Json(new
        {
            sessionId = "test",
            wheelDelta = 120,
            scrollX = 100d,
            scrollY = 100d,
            viewportWidth = 800d,
            viewportHeight = 600d,
            reachWidth = 800d,
            reachHeight = 600d,
            rulerReserve = 28d,
            frameId = 5L,
            epoch = 1,
        })));

        Assert.IsTrue(result.GetProperty("changed").GetBoolean());
        Assert.IsTrue(result.GetProperty("scaleX").GetDouble() < 1d);
        Assert.AreEqual(2, result.GetProperty("slotAnchors").GetArrayLength());
        Assert.AreEqual(5, result.GetProperty("frame").GetProperty("frameId").GetInt64());
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.GetProperty("frame").GetProperty("nodes")[0].GetProperty("id").GetString()));
    }

    [TestMethod]
    public void Scroll_AndPan_AdvanceViewportAndReturnFrame()
    {
        Service.Sync(SyncSample());
        var scroll = Parse(Service.Scroll(Json(new
        {
            sessionId = "test",
            deltaX = 0d,
            deltaY = -120d,
            scrollX = 0d,
            scrollY = 0d,
            viewportWidth = 800d,
            viewportHeight = 600d,
            rulerReserve = 28d,
            frameId = 2L,
            epoch = 1,
        }), wheel: true));

        var scrollY = scroll.GetProperty("scrollY").GetDouble();
        Assert.IsTrue(scrollY > 0d);
        Assert.AreEqual(scrollY, scroll.GetProperty("frame").GetProperty("scrollY").GetDouble());

        var pan = Parse(Service.Scroll(Json(new
        {
            sessionId = "test",
            deltaX = 30d,
            deltaY = 0d,
            scrollX = scroll.GetProperty("scrollX").GetDouble(),
            scrollY = scrollY,
            viewportWidth = 800d,
            viewportHeight = 600d,
            rulerReserve = 28d,
            frameId = 3L,
            epoch = 1,
        }), wheel: false));
        Assert.AreEqual(30d, pan.GetProperty("scrollX").GetDouble());
    }

    [TestMethod]
    public void ModelProxy_UnchangedGeometrySetterAllocatesNothing()
    {
        var node = new WebNode { Id = "n" };
        var anchor = new NodeAnchorProbe().Value;
        node.Anchor = anchor;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            node.Anchor = anchor;
        }

        Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    // Reads the exact same Anchor instance so the equality guard is exercised without constructing new values.

    [TestMethod]
    public void Arrange_ReturnsSolvedPlacementsWithoutMutatingProxy()
    {
        Service.Sync(SyncSample());
        var result = Parse(Service.Arrange(Json(new
        {
            sessionId = "test",
            nodeId = "n1",
            traversal = "Downstream",
            pinStartNode = true,
            positionTolerance = 0d,
        })));

        Assert.IsTrue(result.GetProperty("movedCount").GetInt32() >= 1);
        var moved = new System.Collections.Generic.List<string>();
        foreach (var placement in result.GetProperty("placements").EnumerateArray())
        {
            if (placement.GetProperty("moved").GetBoolean()) moved.Add(placement.GetProperty("nodeId").GetString()!);
        }
        Assert.IsFalse(moved.Contains("n1"), "the start node is pinned by default");
        Assert.IsTrue(moved.Contains("n2"), "the downstream node must be solved to a new position");
        Assert.AreEqual(moved.Count, result.GetProperty("movedCount").GetInt32());

        var frame = Parse(Service.Frame(Json(new
        {
            sessionId = "test",
            frameId = 2L,
            epoch = 1,
            viewportWidth = 800d,
            viewportHeight = 600d,
            rulerReserve = 28d,
            includeNodes = true,
            includeLinks = false,
        })));
        Assert.AreEqual(420d, frame.GetProperty("nodes")[1].GetProperty("left").GetDouble(),
            "arrange is solve-only; the proxy keeps its synced anchors until the TS surface writes them back");
    }

    [TestMethod]
    public void Selection_IsSharedAcrossSyncsAndReconcilesRemovedNodes()
    {
        Service.Sync(SyncSample());
        var state = Parse(Service.SelectionSet(Json(new { sessionId = "test", nodeIds = new[] { "n1", "n2", "unknown" } })));
        CollectionAssert.AreEqual(new[] { "n1", "n2" }, state.GetProperty("nodeIds").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.IsTrue(state.GetProperty("revision").GetInt64() >= 1);
        Assert.IsTrue(state.GetProperty("boundsWidth").GetDouble() > 0d);

        var add = Parse(Service.SelectionAdd(Json(new { sessionId = "test", nodeIds = new[] { "n1" } })));
        Assert.AreEqual(2, add.GetProperty("nodeIds").GetArrayLength());

        // A normal geometry sync keeps the proxy node identities, so selection survives.
        Service.Sync(SyncSample());
        var afterSync = Parse(Service.SelectionState(Json(new { sessionId = "test" })));
        CollectionAssert.AreEqual(new[] { "n1", "n2" }, afterSync.GetProperty("nodeIds").EnumerateArray().Select(e => e.GetString()).ToArray());

        var remove = Parse(Service.SelectionRemove(Json(new { sessionId = "test", nodeIds = new[] { "n1" } })));
        CollectionAssert.AreEqual(new[] { "n2" }, remove.GetProperty("nodeIds").EnumerateArray().Select(e => e.GetString()).ToArray());

        // Removing n2 from the synced tree makes the Core channel drop it.
        var single = Json(new
        {
            sessionId = "test",
            viewportWidth = 800d,
            viewportHeight = 600d,
            rulerReserve = 28d,
            nodes = new[]
            {
                new
                {
                    id = "n1", anchorX = 100d, anchorY = 80d, layer = 0, width = 200d, height = 120d, designWidth = 260d,
                    slots = new[] { new { id = "s1", anchorX = 200d, anchorY = 140d, layer = 0, measuredScale = 1d } },
                },
            },
            links = Array.Empty<object>(),
        });
        Service.Sync(single);
        var afterRemove = Parse(Service.SelectionState(Json(new { sessionId = "test" })));
        Assert.AreEqual(0, afterRemove.GetProperty("nodeIds").GetArrayLength());

        var clear = Parse(Service.SelectionClear(Json(new { sessionId = "test" })));
        Assert.AreEqual(0, clear.GetProperty("nodeIds").GetArrayLength());
    }

    [TestMethod]
    public void Escape_AppliesCorePresetAndReturnsClearedSelection()
    {
        Service.Sync(SyncSample());
        Service.SelectionSet(Json(new { sessionId = "test", nodeIds = new[] { "n1", "n2" } }));

        var result = Parse(Service.Escape(Json(new { sessionId = "test" })));
        Assert.AreEqual(2, result.GetProperty("action").GetInt32());
        Assert.AreEqual(0, result.GetProperty("selection").GetProperty("nodeIds").GetArrayLength());

        var again = Parse(Service.Escape(Json(new { sessionId = "test" })));
        Assert.AreEqual(0, again.GetProperty("action").GetInt32());
    }

    [TestMethod]
    public void Overflow_ExpandsCanvasBeforeApplyingRegionScroll()
    {
        Service.Sync(SyncSample());
        Service.OverflowClear(Json(new { sessionId = "test" }));
        var result = Parse(Service.Overflow(Json(new
        {
            sessionId = "test",
            expected = new { x = 1900d, y = 0d, width = 100d, height = 50d },
            actions = 3,
            scrollX = 1468d,
            scrollY = 0d,
            viewportWidth = 800d,
            viewportHeight = 600d,
            rulerReserve = 28d,
            frameId = 7L,
            epoch = 1,
        })));

        Assert.IsTrue(result.GetProperty("changed").GetBoolean());
        Assert.IsTrue(result.GetProperty("expanded").GetBoolean());
        // Axis base extent = origin 1920 + negative 320 = 2240; one proportional step = 15% = 336.
        Assert.AreEqual(336d, result.GetProperty("layout").GetProperty("positiveX").GetDouble(), 1e-6);
        // First smoothed drive 0.25 × 800 viewport × 0.02 = 4px; target 1468 - 28 + 4 = 1444 > old max 1440,
        // so the cover grows first and the scroll lands at 28 + 1444 = 1472.
        Assert.AreEqual(1472d, result.GetProperty("scrollX").GetDouble(), 1e-6);
        Assert.IsTrue(result.GetProperty("frame").GetProperty("frameId").GetInt64() > 7,
            "response frame advances above the overflow event frame id");
        Service.OverflowClear(Json(new { sessionId = "test" }));
    }

    [TestMethod]
    public void Overflow_RegionDetector_DrivesSmoothScrollOnlyInsideEdgeBand()
    {
        Service.Sync(SyncSample());
        Service.OverflowClear(Json(new { sessionId = "test" }));

        string Payload(double scrollX, double expectedX, long frameId) => Json(new
        {
            sessionId = "test",
            expected = new { x = expectedX, y = 0d, width = 100d, height = 50d },
            actions = 3,
            scrollX,
            scrollY = 0d,
            viewportWidth = 800d,
            viewportHeight = 600d,
            rulerReserve = 28d,
            frameId,
            epoch = 1,
        });

        // Element in the center of the visible canvas-local range [-348, 452]: no region drive.
        var centered = Parse(Service.Overflow(Payload(0d, 100d, 13L)));
        Assert.IsFalse(centered.GetProperty("changed").GetBoolean());
        Assert.AreEqual(0d, centered.GetProperty("scrollX").GetDouble(), 1e-6);

        // Element overflows the right edge (visible right 452) by 48px; band 80 gives drive 0.6,
        // first smoothed drive 0.15 × 800 × 0.02 = 2.4px of scroll; the grid snaps it to 2px.
        var edge = Parse(Service.Overflow(Payload(0d, 400d, 14L)));
        Assert.IsTrue(edge.GetProperty("changed").GetBoolean());
        Assert.AreEqual(2d, edge.GetProperty("scrollX").GetDouble(), 1e-6);

        // Staying in the overflow region accelerates: the next signal moves further than the first.
        var second = Parse(Service.Overflow(Payload(2d, 400d, 15L)));
        Assert.IsTrue(second.GetProperty("changed").GetBoolean());
        Assert.IsTrue(second.GetProperty("scrollX").GetDouble() > 2d,
            $"expected acceleration, got {second.GetProperty("scrollX").GetDouble()}");
        Service.OverflowClear(Json(new { sessionId = "test" }));
    }

    [TestMethod]
    public void OverflowReset_ClearsSmoothedDriveWithoutStoppingActiveRequest()
    {
        Service.Sync(SyncSample());
        Service.OverflowClear(Json(new { sessionId = "test" }));

        string Payload(double scrollX, long frameId) => Json(new
        {
            sessionId = "test",
            expected = new { x = 1000d, y = 0d, width = 100d, height = 50d },
            actions = 3,
            scrollX,
            scrollY = 0d,
            viewportWidth = 800d,
            viewportHeight = 600d,
            rulerReserve = 28d,
            frameId,
            epoch = 1,
        });

        var first = Parse(Service.Overflow(Payload(0d, 21L)));
        Assert.IsTrue(first.GetProperty("changed").GetBoolean());
        Assert.AreEqual(4d, first.GetProperty("scrollX").GetDouble(), 1e-6);

        var second = Parse(Service.Overflow(Payload(first.GetProperty("scrollX").GetDouble(), 22L)));
        Assert.AreEqual(11d, second.GetProperty("scrollX").GetDouble(), 1e-6);

        var secondScroll = second.GetProperty("scrollX").GetDouble();
        Service.OverflowReset(Json(new { sessionId = "test" }));
        var afterReset = Parse(Service.Overflow(Payload(secondScroll, 23L)));
        Assert.AreEqual(secondScroll + 4d, afterReset.GetProperty("scrollX").GetDouble(), 1e-6,
            "reset clears smoothed drive, so the next step starts again from the first 4px step");

        Service.OverflowClear(Json(new { sessionId = "test" }));
    }


    [TestMethod]
    public void HitTestSlot_UsesCoreNearestSlotHitRadius()
    {
        Service.Sync(SyncSample());
        var hit = Parse(Service.HitTestSlot(Json(new { sessionId = "test", x = 201d, y = 141d })));
        Assert.AreEqual("s1", hit.GetProperty("slotId").GetString());
        Assert.AreEqual("n1", hit.GetProperty("nodeId").GetString());

        var miss = Parse(Service.HitTestSlot(Json(new { sessionId = "test", x = 0d, y = 0d })));
        Assert.AreEqual(JsonValueKind.Null, miss.GetProperty("slotId").ValueKind);
    }

    [TestMethod]
    public void HitTestLink_UsesPublishedCurveAndVisibleItems()
    {
        Service.Sync(SyncSample());
        var hit = Parse(Service.HitTestLink(Json(new { sessionId = "test", x = 310d, y = 180d, radius = 12d })));
        Assert.AreEqual("l1", hit.GetProperty("linkId").GetString());

        var miss = Parse(Service.HitTestLink(Json(new { sessionId = "test", x = 100d, y = 500d })));
        Assert.AreEqual(JsonValueKind.Null, miss.GetProperty("linkId").ValueKind);
    }

    [TestMethod]
    public void Minimap_ReturnsCoreFitMappingAndNavigationTargets()
    {
        Service.Sync(SyncSample());
        var result = Parse(Service.Minimap(Json(new
        {
            sessionId = "test",
            width = 200d,
            height = 140d,
            availableRight = 800d,
            availableTop = 28d,
            availableBottom = 600d,
            scrollX = 28d,
            scrollY = 28d,
            viewportWidth = 800d,
            viewportHeight = 600d,
            x = 80d,
            y = 60d,
        })));

        Assert.AreEqual(2, result.GetProperty("nodes").GetArrayLength());
        Assert.IsTrue(result.GetProperty("scale").GetDouble() > 0d);
        Assert.IsTrue(result.GetProperty("mappedViewportWidth").GetDouble() > 0d);
        Assert.AreEqual(JsonValueKind.Number, result.GetProperty("localX").ValueKind);
        Assert.AreEqual(JsonValueKind.Number, result.GetProperty("scrollX").ValueKind);
        Assert.IsTrue(result.GetProperty("scrollX").GetDouble() >= 28d);
        Assert.IsFalse(result.GetProperty("hasSelectionFrame").GetBoolean());

        Service.SelectionSet(Json(new { sessionId = "test", nodeIds = new[] { "n1", "n2" } }));
        var selected = Parse(Service.Minimap(Json(new
        {
            sessionId = "test", width = 200d, height = 140d,
            availableRight = 800d, availableTop = 28d, availableBottom = 600d,
        })));
        Assert.IsTrue(selected.GetProperty("hasSelectionFrame").GetBoolean());
        Assert.AreEqual(88d, selected.GetProperty("selectionX").GetDouble(), 1e-6);
        Assert.AreEqual(68d, selected.GetProperty("selectionY").GetDouble(), 1e-6);
        Assert.AreEqual(524d, selected.GetProperty("selectionWidth").GetDouble(), 1e-6);
        Assert.AreEqual(264d, selected.GetProperty("selectionHeight").GetDouble(), 1e-6);
        Assert.IsTrue(selected.GetProperty("mappedSelectionWidth").GetDouble() > 0d);
        Service.SelectionClear(Json(new { sessionId = "test" }));
    }

    [TestMethod]
    public void ConnectionCheck_UsesCoreStandardCapabilitiesAndSameNodeRule()
    {
        var sync = new
        {
            sessionId = "check",
            viewportWidth = 800d,
            viewportHeight = 600d,
            rulerReserve = 28d,
            layout = new { originWidth = 1920d, originHeight = 1080d, scaleX = 1d, scaleY = 1d, zoomCenter = 1 },
            nodes = new[]
            {
                new
                {
                    id = "n1", anchorX = 0d, anchorY = 0d, layer = 0, width = 100d, height = 80d, designWidth = 0d,
                    slots = new[]
                    {
                        new { id = "s1", anchorX = 10d, anchorY = 10d, layer = 0, measuredScale = 1d },
                        new { id = "s1b", anchorX = 20d, anchorY = 10d, layer = 0, measuredScale = 1d },
                    },
                },
                new
                {
                    id = "n2", anchorX = 200d, anchorY = 0d, layer = 0, width = 100d, height = 80d, designWidth = 0d,
                    slots = new[] { new { id = "s2", anchorX = 210d, anchorY = 10d, layer = 0, measuredScale = 1d } },
                },
            },
            links = Array.Empty<object>(),
        };
        Service.Sync(Json(sync));
        var valid = Parse(Service.ConnectionCheck(Json(new { sessionId = "check", senderId = "s1", receiverId = "s2" })));
        Assert.IsTrue(valid.GetProperty("valid").GetBoolean());
        Assert.AreEqual("None", valid.GetProperty("reasonName").GetString());

        var sameNode = Parse(Service.ConnectionCheck(Json(new { sessionId = "check", senderId = "s1", receiverId = "s1b" })));
        Assert.IsFalse(sameNode.GetProperty("valid").GetBoolean());
        Assert.AreEqual("SameNode", sameNode.GetProperty("reasonName").GetString());
    }

    [TestMethod]
    public void GroupBoundsAndForkPlan_UseCoreNodeGroupSelectionAndInternalLinks()
    {
        Service.Sync(SyncSample());
        var bounds = Parse(Service.GroupBounds(Json(new
        {
            sessionId = "test",
            nodeIds = new[] { "n1", "n2" },
            margin = 5d,
        })));
        Assert.AreEqual(2, bounds.GetProperty("count").GetInt32());
        Assert.AreEqual(95d, bounds.GetProperty("x").GetDouble(), 1e-6);
        Assert.AreEqual(75d, bounds.GetProperty("y").GetDouble(), 1e-6);
        Assert.AreEqual(510d, bounds.GetProperty("width").GetDouble(), 1e-6);
        Assert.AreEqual(250d, bounds.GetProperty("height").GetDouble(), 1e-6);

        var plan = Parse(Service.ForkPlan(Json(new
        {
            sessionId = "test",
            nodeIds = new[] { "n1", "n2" },
            offsetX = 30d,
            offsetY = 40d,
        })));
        CollectionAssert.AreEqual(new[] { "n1", "n2" }, plan.GetProperty("nodeIds").EnumerateArray().Select(e => e.GetString()).ToArray());
        CollectionAssert.AreEqual(new[] { "l1" }, plan.GetProperty("linkIds").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.AreEqual(30d, plan.GetProperty("offsetX").GetDouble());
        Assert.AreEqual(40d, plan.GetProperty("offsetY").GetDouble());
    }

}
