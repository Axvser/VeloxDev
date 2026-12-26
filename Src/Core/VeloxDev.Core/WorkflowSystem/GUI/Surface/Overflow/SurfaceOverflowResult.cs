using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>The outcome of handling one overflow signal.</summary>
public readonly struct SurfaceOverflowResult
{
    /// <summary>Creates a result.</summary>
    /// <param name="changed">Whether the layout or scroll viewport changed.</param>
    /// <param name="expanded">Whether the canvas cover grew.</param>
    /// <param name="scrollX">The resulting horizontal scroll offset.</param>
    /// <param name="scrollY">The resulting vertical scroll offset.</param>
    /// <param name="viewport">The resulting visible viewport.</param>
    public SurfaceOverflowResult(bool changed, bool expanded, double scrollX, double scrollY, Viewport viewport)
    {
        Changed = changed;
        Expanded = expanded;
        ScrollX = scrollX;
        ScrollY = scrollY;
        Viewport = viewport;
    }

    /// <summary>Whether the handler changed the layout or the scroll viewport.</summary>
    public bool Changed { get; }

    /// <summary>Whether the canvas layout cover grew.</summary>
    public bool Expanded { get; }

    /// <summary>The resulting horizontal scroll offset.</summary>
    public double ScrollX { get; }

    /// <summary>The resulting vertical scroll offset.</summary>
    public double ScrollY { get; }

    /// <summary>The resulting visible viewport, in collapsed canvas-local coordinates.</summary>
    public Viewport Viewport { get; }

    /// <summary>The no-op result.</summary>
    public static SurfaceOverflowResult None => new(false, false, 0d, 0d, Viewport.Empty);
}
