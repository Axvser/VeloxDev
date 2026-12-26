namespace VeloxDev.WorkflowSystem;

/// <summary>
/// One slot-measurement round-trip requested for a surface frame: the frame/epoch stamp the measurement
/// answers, the node whose slots are being measured, and an optional list of slot ids the measurement
/// should cover.
/// </summary>
public sealed class SlotMeasurementRequest
{
    /// <summary>Identifier of the surface instance that requested the measurement.</summary>
    public int Epoch { get; init; }

    /// <summary>Monotonic surface frame id the measurement was requested for.</summary>
    public long FrameId { get; init; }

    /// <summary>Monotonic request id within the node's slot-layout view.</summary>
    public long RequestId { get; init; }

    /// <summary>Stable id of the node whose slots are measured.</summary>
    public string NodeId { get; init; } = string.Empty;

    /// <summary>Slot ids the request expects to be measured, or <see langword="null"/> to measure every slot element.</summary>
    public string[]? SlotIds { get; init; }
}
