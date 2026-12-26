using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem;

/// <summary>
/// Contracts of the stamped slot-measurement bridge: the camelCase payload a client sends back, the
/// visibility/measured metadata Core uses to judge completeness, and the shared coordinate helper a
/// gesture uses when it already measured its own center.
/// </summary>
[TestClass]
public sealed class SlotMeasurementBatchTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [TestMethod]
    public void Batch_DeserializesClientCamelCasePayload()
    {
        const string json = """
            {
              "epoch": 4,
              "frameId": 12,
              "requestId": 3,
              "nodeId": "n1",
              "expectedSlotCount": 2,
              "hostWidth": 160.5,
              "hostHeight": 90,
              "slots": [
                { "slotId": "s1", "canvasLocalX": 210.5, "canvasLocalY": 95.25, "isMeasured": true, "isVisible": true },
                { "slotId": "s2", "canvasLocalX": 0, "canvasLocalY": 0, "isMeasured": false, "isVisible": false }
              ]
            }
            """;

        var batch = JsonSerializer.Deserialize<SlotMeasurementBatch>(json, Web);

        Assert.IsNotNull(batch);
        Assert.AreEqual(4, batch!.Epoch);
        Assert.AreEqual(12L, batch.FrameId);
        Assert.AreEqual(3L, batch.RequestId);
        Assert.AreEqual("n1", batch.NodeId);
        Assert.AreEqual(2, batch.ExpectedSlotCount);
        Assert.AreEqual(160.5d, batch.HostWidth, 1e-9);
        Assert.AreEqual(90d, batch.HostHeight, 1e-9);
        Assert.AreEqual(2, batch.Slots.Length);
        Assert.AreEqual("s1", batch.Slots[0].SlotId);
        Assert.AreEqual(210.5d, batch.Slots[0].CanvasLocalX, 1e-9);
        Assert.AreEqual(95.25d, batch.Slots[0].CanvasLocalY, 1e-9);
        Assert.IsTrue(batch.Slots[0].IsMeasured);
        Assert.IsTrue(batch.Slots[0].IsVisible);
        Assert.IsFalse(batch.Slots[1].IsMeasured);
        Assert.IsFalse(batch.Slots[1].IsVisible);
    }

    [TestMethod]
    public void Request_RoundTripsCamelCaseShape()
    {
        var request = new SlotMeasurementRequest
        {
            Epoch = 9,
            FrameId = 21,
            RequestId = 2,
            NodeId = "n9",
            SlotIds = new[] { "s1", "s2" },
        };

        var json = JsonSerializer.Serialize(request, Web);
        StringAssert.Contains(json, "\"epoch\":9");
        StringAssert.Contains(json, "\"frameId\":21");
        StringAssert.Contains(json, "\"requestId\":2");
        StringAssert.Contains(json, "\"nodeId\":\"n9\"");
        StringAssert.Contains(json, "\"slotIds\":[\"s1\",\"s2\"]");

        var roundTrip = JsonSerializer.Deserialize<SlotMeasurementRequest>(json, Web);
        Assert.IsNotNull(roundTrip);
        Assert.AreEqual(21L, roundTrip!.FrameId);
        CollectionAssert.AreEqual(new[] { "s1", "s2" }, roundTrip.SlotIds);
    }

    [TestMethod]
    public void AnchorHelper_UsesCanvasLocalRuleAndPreservesLayer()
    {
        var slot = new SlotDefaultViewModel { Anchor = new Anchor(double.NaN, double.NaN, 5) };

        var changed = SlotMeasurementAnchor.ApplyMeasuredCanvasCenter(slot, 210.5, 95.5);

        Assert.IsTrue(changed);
        Assert.AreEqual(210.5d, slot.Anchor.Horizontal, 1e-9);
        Assert.AreEqual(95.5d, slot.Anchor.Vertical, 1e-9);
        Assert.AreEqual(5, slot.Anchor.Layer);
        Assert.IsFalse(SlotMeasurementAnchor.ApplyMeasuredCanvasCenter(slot, 210.5, 95.5),
            "an unchanged center reports no write");
        Assert.IsFalse(SlotMeasurementAnchor.ApplyMeasuredCanvasCenter(slot, double.NaN, 10d));
    }
}
