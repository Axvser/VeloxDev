namespace VeloxDev.WorkflowSystem;

/// <summary>
/// A stamped batch of measured slot centers sent from a client view to the slot-layout pipeline. The
/// stamp lets the pipeline reject a batch that answers an older frame, request or surface epoch, and the
/// expected/measured/visibility flags let it tell a complete pass from a transient one.
/// </summary>
public sealed class SlotMeasurementBatch
{
    /// <summary>Identifier of the surface instance that produced the measurement.</summary>
    public int Epoch { get; init; }

    /// <summary>Surface frame id the measurement was taken for.</summary>
    public long FrameId { get; init; }

    /// <summary>Monotonic request id within the node's slot-layout view.</summary>
    public long RequestId { get; init; }

    /// <summary>Stable id of the node whose slots were measured.</summary>
    public string NodeId { get; init; } = string.Empty;

    /// <summary>Number of slot elements the client expected to find, including hidden ones.</summary>
    public int ExpectedSlotCount { get; init; }

    /// <summary>Measured node view width reported by the client, or zero when unknown.</summary>
    public double HostWidth { get; init; }

    /// <summary>Measured node view height reported by the client, or zero when unknown.</summary>
    public double HostHeight { get; init; }

    /// <summary>Measured slot entries; every stamped slot element has one entry, measured or not.</summary>
    public SlotMeasurementEntry[] Slots { get; init; } = [];
}
