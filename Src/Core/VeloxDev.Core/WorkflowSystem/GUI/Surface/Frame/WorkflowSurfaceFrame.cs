using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// One C#-built frame for a workflow surface: canvas translate/extent, optional scroll target, the
/// collapsed geometry of the nodes it covers, and the final SVG paths of the links it covers.
/// </summary>
/// <remarks>
/// <para>
/// The frame is the only geometry packet a surface adapter sends to its client view. The adapter computes
/// every decision (translate, host extent, clamp/overscroll offsets in <see cref="CanvasLayout"/>, node
/// collapse, link control points and formatted paths) and the client applies the whole frame in one
/// task. Nodes and links are optional: a frame that only moves the viewport carries
/// <see langword="null"/> lists so a partial update never rewrites geometry it does not own.
/// </para>
/// <para>
/// <see cref="Epoch"/> identifies one surface instance and <see cref="FrameId"/> increases monotonically
/// within it. Clients reject frames whose epoch does not match the live surface or whose id is not newer
/// than the last applied frame, which makes delayed renders and overlapping calls unable to paint an
/// older state.
/// </para>
/// </remarks>
public sealed class WorkflowSurfaceFrame
{
    /// <summary>Monotonic identifier of this frame within its surface epoch.</summary>
    public long FrameId { get; init; }

    /// <summary>Identifier of the surface instance that produced this frame.</summary>
    public int Epoch { get; init; }

    /// <summary>Horizontal canvas content translate (<see cref="CanvasLayout.ActualOffset"/>).</summary>
    public double LayoutX { get; init; }

    /// <summary>Vertical canvas content translate (<see cref="CanvasLayout.ActualOffset"/>).</summary>
    public double LayoutY { get; init; }

    /// <summary>Content extent the frame covers (canvas-local units, before the ruler reserve).</summary>
    public double ContentWidth { get; init; }

    /// <summary>Content extent the frame covers (canvas-local units, before the ruler reserve).</summary>
    public double ContentHeight { get; init; }

    /// <summary>Physical translate of the content/grid/axis layer: ruler reserve plus layout offset.</summary>
    public double TranslateX { get; init; }

    /// <summary>Physical translate of the content/grid/axis layer: ruler reserve plus layout offset.</summary>
    public double TranslateY { get; init; }

    /// <summary>Physical host width: ruler reserve plus content extent.</summary>
    public double ExtentWidth { get; init; }

    /// <summary>Physical host height: ruler reserve plus content extent.</summary>
    public double ExtentHeight { get; init; }

    /// <summary>Scroll target, or <see langword="null"/> when this frame must not move the viewport.</summary>
    public double? ScrollX { get; init; }

    /// <summary>Scroll target, or <see langword="null"/> when this frame must not move the viewport.</summary>
    public double? ScrollY { get; init; }

    /// <summary>Visible viewport width the frame was built for.</summary>
    public double ViewportWidth { get; init; }

    /// <summary>Visible viewport height the frame was built for.</summary>
    public double ViewportHeight { get; init; }

    /// <summary>Fixed visual ruler reserve prepended to the scroll origin.</summary>
    public double RulerReserve { get; init; }

    /// <summary>Collapse scale used for the node geometry in this frame.</summary>
    public double Scale { get; init; } = 1d;

    /// <summary>Node geometry entries, or <see langword="null"/> when the frame does not carry nodes.</summary>
    public IReadOnlyList<WorkflowNodeGeometry>? Nodes { get; init; }

    /// <summary>Link geometry entries, or <see langword="null"/> when the frame does not carry links.</summary>
    public IReadOnlyList<WorkflowLinkGeometry>? Links { get; init; }

    /// <summary>Drag gesture metadata, or <see langword="null"/> when the frame does not belong to a node drag.</summary>
    public WorkflowNodeDragFrame? Drag { get; init; }
}
