namespace VeloxDev.WorkflowSystem;

/// <summary>One slot element observed by the client, including whether it is laid out and visible.</summary>
public sealed class SlotMeasurementEntry
{
    /// <summary>Stable id of the slot (<c>data-veloxdev-slot-id</c>).</summary>
    public string SlotId { get; init; } = string.Empty;

    /// <summary>Measured center x in canvas-local coordinates.</summary>
    public double CanvasLocalX { get; init; }

    /// <summary>Measured center y in canvas-local coordinates.</summary>
    public double CanvasLocalY { get; init; }

    /// <summary>Whether the element has a usable positive measured box this pass.</summary>
    public bool IsMeasured { get; init; } = true;

    /// <summary>Whether the element is effectively visible; a hidden part is a steady state, not a retry.</summary>
    public bool IsVisible { get; init; } = true;
}
