using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Identifies the node-drag gesture a <see cref="WorkflowSurfaceFrame"/> answers: which gesture session
/// it belongs to, which node it moves, whether the move was accepted and whether the gesture is still
/// active. A client uses it to reject frames from an older or already-ended drag session and to roll a
/// rejected move back to the authoritative geometry carried in the frame.
/// </summary>
public sealed class WorkflowNodeDragFrame
{
    /// <summary>Monotonic identifier of the drag gesture within the surface adapter.</summary>
    public long SessionId { get; init; }

    /// <summary>Stable id of the dragged node (<c>data-veloxdev-node-id</c>).</summary>
    public string NodeId { get; init; } = string.Empty;

    /// <summary>Whether the move was accepted by the node's move path.</summary>
    public bool Accepted { get; init; } = true;

    /// <summary>Whether the gesture is still in progress; the end frame sets it to <see langword="false"/>.</summary>
    public bool Active { get; init; } = true;
}
