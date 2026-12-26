using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Writes a measured canvas-local slot center to the model through the shared coordinate rule. Adapters
/// with a synchronous layout pipeline use <see cref="SlotLayoutPipelineCore"/>; a gesture that already
/// measured its own start point uses this helper so it stays on the same rule instead of assigning a raw
/// coordinate.
/// </summary>
public static class SlotMeasurementAnchor
{
    /// <summary>
    /// Applies a measured canvas-local center to <paramref name="slot"/> using
    /// <see cref="WorkflowSurfaceMath.SlotAnchorFromCanvasLocal"/>, preserving the slot's layer.
    /// </summary>
    /// <param name="slot">The slot whose anchor is placed.</param>
    /// <param name="canvasLocalX">Measured center x in canvas-local coordinates.</param>
    /// <param name="canvasLocalY">Measured center y in canvas-local coordinates.</param>
    /// <returns>
    /// <see langword="true"/> when the anchor changed (or was uninitialized); <see langword="false"/> when
    /// the center is not finite or already matches the current anchor.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="slot"/> is <see langword="null"/>.</exception>
    public static bool ApplyMeasuredCanvasCenter(ISlotComponent slot, double canvasLocalX, double canvasLocalY)
    {
        if (slot is null) throw new ArgumentNullException(nameof(slot));
        if (double.IsNaN(canvasLocalX) || double.IsInfinity(canvasLocalX)
            || double.IsNaN(canvasLocalY) || double.IsInfinity(canvasLocalY))
        {
            return false;
        }

        var current = slot.Anchor;
        var anchor = WorkflowSurfaceMath.SlotAnchorFromCanvasLocal(canvasLocalX, canvasLocalY, current.Layer);
        if (current.Horizontal == anchor.Horizontal
            && current.Vertical == anchor.Vertical
            && current.Layer == anchor.Layer)
        {
            return false;
        }

        slot.Anchor = anchor;
        return true;
    }
}
