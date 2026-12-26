using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Result of a plain-wheel route: whether a subscriber refused the notch, and the frame the adapter
/// built for the default scroll when it did not. Returning the frame avoids a second adapter→client call.
/// </summary>
public sealed class WorkflowWheelScrollResult
{
    /// <summary>Whether a subscriber set <see cref="WorkflowEventHandle.PreventDefault"/>.</summary>
    public bool Prevented { get; init; }

    /// <summary>The frame to apply, or <see langword="null"/> when the notch was refused or produced no change.</summary>
    public WorkflowSurfaceFrame? Frame { get; init; }
}
