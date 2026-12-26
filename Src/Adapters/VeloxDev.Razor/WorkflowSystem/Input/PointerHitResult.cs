namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>
/// DOM hit information returned by <c>resolvePointerHit</c> for the Blazor context-menu handler: the
/// canvas-local position plus the node/slot target id and layer under the pointer.
/// </summary>
public sealed class PointerHitResult
{
    /// <summary>Canvas-local x of the pointer.</summary>
    public double LocalX { get; set; }

    /// <summary>Canvas-local y of the pointer.</summary>
    public double LocalY { get; set; }

    /// <summary>The node/slot id under the pointer, or <see langword="null"/>.</summary>
    public string? TargetId { get; set; }

    /// <summary>The layer stamped on the hit element, or zero.</summary>
    public int Layer { get; set; }
}
