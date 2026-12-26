using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>One overflow signal sent through the surface pipeline.</summary>
public sealed class SurfaceOverflowContext
{
    /// <summary>Boxed caller context, for example a group-selection context; the pipeline only passes it through.</summary>
    public object? Context { get; set; }

    /// <summary>The current visible viewport, in collapsed canvas-local coordinates.</summary>
    public Viewport CurrentViewport { get; set; }

    /// <summary>The viewport that should become visible, in collapsed canvas-local coordinates.</summary>
    public Viewport ExpectedViewport { get; set; }

    /// <summary>The composable actions requested by the caller.</summary>
    public SurfaceOverflowActions Actions { get; set; }

}
