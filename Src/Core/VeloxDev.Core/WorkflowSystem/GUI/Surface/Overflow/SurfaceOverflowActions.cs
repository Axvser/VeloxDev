using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>Composable actions an overflow signal asks the surface pipeline to perform.</summary>
[Flags]
public enum SurfaceOverflowActions
{
    /// <summary>No action.</summary>
    None = 0,

    /// <summary>Grow the canvas cover so the expected viewport is reachable.</summary>
    ExpandCanvas = 1,

    /// <summary>Scroll the surface viewport to the expected viewport.</summary>
    Scroll = 2,
}
