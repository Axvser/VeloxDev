using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>The core objects an overflow handler may use.</summary>
public readonly struct SurfaceOverflowTarget
{
    /// <summary>Creates a target over the core surface objects.</summary>
    /// <param name="tree">The tree that owns the surface.</param>
    /// <param name="layout">The tree canvas layout.</param>
    /// <param name="scroller">The registered surface scroller, or <see langword="null"/>.</param>
    /// <param name="surface">The registered surface aggregate, or <see langword="null"/>.</param>
    /// <param name="scrollHost">The registered platform scroll host, or <see langword="null"/>.</param>
    /// <param name="input">The tree input route.</param>
    public SurfaceOverflowTarget(
        ITreeComponent tree,
        CanvasLayout layout,
        IWorkflowSurfaceScroller? scroller,
        IWorkflowSurface? surface,
        ISurfaceScrollHost? scrollHost,
        WorkflowInput input)
    {
        Tree = tree;
        Layout = layout;
        Scroller = scroller;
        Surface = surface;
        ScrollHost = scrollHost;
        Input = input;
    }

    /// <summary>The tree that owns the surface.</summary>
    public ITreeComponent Tree { get; }

    /// <summary>The tree canvas layout.</summary>
    public CanvasLayout Layout { get; }

    /// <summary>The registered surface scroller, or <see langword="null"/> when no adapter is attached.</summary>
    public IWorkflowSurfaceScroller? Scroller { get; }

    /// <summary>The registered surface aggregate, or <see langword="null"/> when the scroller is not a full surface.</summary>
    public IWorkflowSurface? Surface { get; }

    /// <summary>The registered scroll host that reads and writes the platform scroll container, or <see langword="null"/>.</summary>
    public ISurfaceScrollHost? ScrollHost { get; }

    /// <summary>The tree input route that received the signal.</summary>
    public WorkflowInput Input { get; }
}
