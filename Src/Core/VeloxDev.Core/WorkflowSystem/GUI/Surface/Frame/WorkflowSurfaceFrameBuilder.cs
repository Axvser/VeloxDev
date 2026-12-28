using System;
using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Builds <see cref="WorkflowSurfaceFrame"/> packets from the Core model: collapsed node rects from
/// <see cref="INodeComponent.Anchor"/>/<see cref="INodeComponent.Size"/>, link control points from
/// <see cref="LinkCurve.LinkCurvePoints"/> and the final SVG paths from
/// <see cref="WorkflowLinkPathFormatter"/>.
/// </summary>
/// <remarks>
/// The builder takes an adapter-supplied id selector as a delegate so Core carries no adapter dependency.
/// Coordinates are canvas-local collapsed coordinates: node
/// <c>Anchor</c>/<c>Size</c> getters already divide by the collapse scale, and a caller predicting link
/// endpoints before slot re-measurement passes <c>scaleFactor</c> = previousScale / nextScale.
/// </remarks>
public static class WorkflowSurfaceFrameBuilder
{
    /// <summary>Default control-point pull when the adapter does not override it.</summary>
    public const double DefaultPullMinimum = WorkflowLinkPathFormatter.DefaultPullMinimum;

    /// <summary>Default canvas minimum margin past the furthest node edge.</summary>
    public const double DefaultNodeMargin = 200d;

    /// <summary>Default canvas minimum margin past the viewport edge.</summary>
    public const double DefaultViewportMargin = 600d;

    /// <summary>
    /// Builds the collapsed geometry for one node. Returns <see langword="null"/> when the node has no
    /// usable size (zero/negative or non-finite).
    /// </summary>
    /// <param name="node">The node to measure.</param>
    /// <param name="id">Stable id the client maps the geometry to.</param>
    /// <param name="designWidth">
    /// The card's authored design width, or a non-positive value when unknown. When known the builder
    /// computes <see cref="WorkflowNodeGeometry.CardScale"/> (<c>width/designWidth</c>) so the client never
    /// needs to read it from the view.
    /// </param>
    public static WorkflowNodeGeometry? BuildNode(INodeComponent? node, string id, double designWidth = 0d)
    {
        if (node is null || string.IsNullOrEmpty(id))
        {
            return null;
        }

        var anchor = node.Anchor;
        var size = node.Size;
        if (!IsFinite(anchor.Horizontal) || !IsFinite(anchor.Vertical)
            || !IsFinite(size.Width) || !IsFinite(size.Height)
            || size.Width <= 0d || size.Height <= 0d)
        {
            return null;
        }

        var knownDesign = IsFinite(designWidth) && designWidth > 0d;
        return new WorkflowNodeGeometry
        {
            Id = id,
            Left = anchor.Horizontal,
            Top = anchor.Vertical,
            Width = size.Width,
            Height = size.Height,
            DesignWidth = knownDesign ? designWidth : 0d,
            CardScale = knownDesign ? size.Width / designWidth : 0d,
        };
    }

    /// <summary>
    /// Builds the geometry for one link (finite endpoints and control points). Returns
    /// <see langword="null"/> when either endpoint is missing or non-finite.
    /// </summary>
    /// <param name="link">The link to measure.</param>
    /// <param name="id">Stable id the client maps the geometry to.</param>
    /// <param name="scaleFactor">Multiplier applied to slot anchors (e.g. previous/next zoom scale prediction).</param>
    /// <param name="slotOverrides">Measured canvas-local endpoints that replace <see cref="ISlotComponent.Anchor"/>.</param>
    /// <param name="pullMinimum">Least control-point pull, in canvas-local units.</param>
    /// <param name="slotScaleSelector">
    /// Optional per-slot scale the stored anchor was measured at. When it returns a positive finite value and
    /// <paramref name="currentScale"/> is positive, that endpoint is predicted as <c>anchor × slotScale / currentScale</c>;
    /// <paramref name="scaleFactor"/> remains the fallback for endpoints with no known measurement scale.
    /// </param>
    /// <param name="currentScale">Current collapse scale used with <paramref name="slotScaleSelector"/>.</param>
    public static WorkflowLinkGeometry? BuildLink(
        ILinkComponent? link,
        string id,
        double scaleFactor = 1d,
        IReadOnlyDictionary<ISlotComponent, (double X, double Y)>? slotOverrides = null,
        double pullMinimum = DefaultPullMinimum,
        Func<ISlotComponent, double>? slotScaleSelector = null,
        double currentScale = 1d)
    {
        if (link?.Sender is null || link.Receiver is null || string.IsNullOrEmpty(id))
        {
            return null;
        }

        if (!IsFinite(scaleFactor) || scaleFactor <= 0d)
        {
            scaleFactor = 1d;
        }

        if (!IsFinite(currentScale) || currentScale <= 0d)
        {
            currentScale = 1d;
        }

        if (!TryEndpoint(link.Sender, scaleFactor, slotOverrides, slotScaleSelector, currentScale, out var sx, out var sy)
            || !TryEndpoint(link.Receiver, scaleFactor, slotOverrides, slotScaleSelector, currentScale, out var ex, out var ey))
        {
            return null;
        }

        LinkCurve.ComputeLinkCurvePoints(link, sx, sy, ex, ey, pullMinimum,
            out var x0, out var y0, out var x1, out var y1, out var x2, out var y2, out var x3, out var y3);
        if (!IsFinite(x0) || !IsFinite(y0) || !IsFinite(x1) || !IsFinite(y1)
            || !IsFinite(x2) || !IsFinite(y2) || !IsFinite(x3) || !IsFinite(y3))
        {
            return null;
        }

        return new WorkflowLinkGeometry
        {
            LinkId = id,
            X0 = x0,
            Y0 = y0,
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            X3 = x3,
            Y3 = y3,
            CubicPath = WorkflowLinkPathFormatter.CubicPath(x0, y0, x1, y1, x2, y2, x3, y3),
            PolylinePath = WorkflowLinkPathFormatter.PolylinePath(
                x0, y0, x1, y1, x2, y2, x3, y3, LinkCurve.DefaultSampleCount),
        };
    }

    /// <summary>
    /// Builds geometry entries for <paramref name="nodes"/> in enumeration order, skipping unusable nodes.
    /// Returns an empty list when no entry is usable.
    /// </summary>
    /// <param name="nodes">Nodes to include.</param>
    /// <param name="idSelector">Adapter id selector.</param>
    /// <param name="designWidth">Optional per-node design width; zero/unknown means no card scale.</param>
    /// <exception cref="ArgumentNullException"><paramref name="nodes"/> or <paramref name="idSelector"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<WorkflowNodeGeometry> BuildNodes(
        IEnumerable<INodeComponent>? nodes,
        Func<object, string> idSelector,
        Func<INodeComponent, double>? designWidth = null)
    {
        if (nodes is null) throw new ArgumentNullException(nameof(nodes));
        if (idSelector is null) throw new ArgumentNullException(nameof(idSelector));

        var result = nodes is ICollection<INodeComponent> nodeCollection
            ? new List<WorkflowNodeGeometry>(nodeCollection.Count)
            : new List<WorkflowNodeGeometry>();
        foreach (var node in nodes)
        {
            if (node is null)
            {
                continue;
            }

            var width = designWidth?.Invoke(node) ?? 0d;
            var geometry = BuildNode(node, idSelector(node), width);
            if (geometry is not null)
            {
                result.Add(geometry);
            }
        }

        return result;
    }

    /// <summary>
    /// Builds geometry entries for <paramref name="links"/> in enumeration order, skipping links with
    /// missing or non-finite endpoints.
    /// </summary>
    /// <param name="links">Links to include.</param>
    /// <param name="idSelector">Adapter id selector.</param>
    /// <param name="scaleFactor">Multiplier applied to slot anchors.</param>
    /// <param name="slotOverrides">Measured canvas-local endpoints overriding slot anchors.</param>
    /// <param name="pullMinimum">Least control-point pull.</param>
    /// <param name="slotScaleSelector">
    /// Optional per-slot measurement scale passed to <see cref="BuildLink"/> for each endpoint.
    /// </param>
    /// <param name="currentScale">Current collapse scale used with <paramref name="slotScaleSelector"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="links"/> or <paramref name="idSelector"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<WorkflowLinkGeometry> BuildLinks(
        IEnumerable<ILinkComponent>? links,
        Func<object, string> idSelector,
        double scaleFactor = 1d,
        IReadOnlyDictionary<ISlotComponent, (double X, double Y)>? slotOverrides = null,
        double pullMinimum = DefaultPullMinimum,
        Func<ISlotComponent, double>? slotScaleSelector = null,
        double currentScale = 1d)
    {
        if (links is null) throw new ArgumentNullException(nameof(links));
        if (idSelector is null) throw new ArgumentNullException(nameof(idSelector));

        var result = links is ICollection<ILinkComponent> linkCollection
            ? new List<WorkflowLinkGeometry>(linkCollection.Count)
            : new List<WorkflowLinkGeometry>();
        foreach (var link in links)
        {
            if (link is null)
            {
                continue;
            }

            var geometry = BuildLink(link, idSelector(link), scaleFactor, slotOverrides, pullMinimum,
                slotScaleSelector, currentScale);
            if (geometry is not null)
            {
                result.Add(geometry);
            }
        }

        return result;
    }

    /// <summary>
    /// Assembles a frame from already-selected geometry and the tree's layout. The translate and extent
    /// include <paramref name="rulerReserve"/>; scroll targets are passed through unchanged (the caller
    /// decides clamping/overscroll through <see cref="WorkflowSurfaceMath.ClampScrollOffset"/>).
    /// </summary>
    /// <param name="tree">The tree whose layout supplies offsets and scale, or <see langword="null"/>.</param>
    /// <param name="viewportWidth">Visible viewport width.</param>
    /// <param name="viewportHeight">Visible viewport height.</param>
    /// <param name="rulerReserve">Fixed visual ruler reserve prepended to the scroll origin.</param>
    /// <param name="contentWidth">Content extent (canvas-local units, before the ruler reserve).</param>
    /// <param name="contentHeight">Content extent (canvas-local units, before the ruler reserve).</param>
    /// <param name="scrollX">Scroll target x, or <see langword="null"/> to leave the viewport horizontal scroll alone.</param>
    /// <param name="scrollY">Scroll target y, or <see langword="null"/> to leave the viewport vertical scroll alone.</param>
    /// <param name="frameId">Monotonic frame id within the surface epoch.</param>
    /// <param name="epoch">Surface instance epoch.</param>
    /// <param name="nodes">Node geometry entries, or <see langword="null"/> when the frame does not carry nodes.</param>
    /// <param name="links">Link geometry entries, or <see langword="null"/> when the frame does not carry links.</param>
    /// <param name="drag">Drag gesture metadata, or <see langword="null"/> when the frame does not belong to a node drag.</param>
    public static WorkflowSurfaceFrame BuildFrame(
        ITreeComponent? tree,
        double viewportWidth,
        double viewportHeight,
        double rulerReserve,
        double contentWidth,
        double contentHeight,
        double? scrollX,
        double? scrollY,
        long frameId,
        int epoch,
        IReadOnlyList<WorkflowNodeGeometry>? nodes = null,
        IReadOnlyList<WorkflowLinkGeometry>? links = null,
        WorkflowNodeDragFrame? drag = null)
    {
        var layout = tree?.Layout;
        var reserve = IsFinite(rulerReserve) ? Math.Max(0d, rulerReserve) : 0d;
        var layoutX = layout?.ActualOffset.Horizontal ?? 0d;
        var layoutY = layout?.ActualOffset.Vertical ?? 0d;
        var width = IsFinite(contentWidth) ? Math.Max(1d, contentWidth) : 1d;
        var height = IsFinite(contentHeight) ? Math.Max(1d, contentHeight) : 1d;
        var scale = layout?.Scale.Horizontal ?? 1d;
        if (!IsFinite(scale) || scale <= 0d)
        {
            scale = 1d;
        }

        return new WorkflowSurfaceFrame
        {
            FrameId = frameId,
            Epoch = epoch,
            LayoutX = layoutX,
            LayoutY = layoutY,
            ContentWidth = width,
            ContentHeight = height,
            TranslateX = reserve + layoutX,
            TranslateY = reserve + layoutY,
            ExtentWidth = reserve + width,
            ExtentHeight = reserve + height,
            ScrollX = scrollX,
            ScrollY = scrollY,
            ViewportWidth = Math.Max(1d, IsFinite(viewportWidth) ? viewportWidth : 1d),
            ViewportHeight = Math.Max(1d, IsFinite(viewportHeight) ? viewportHeight : 1d),
            RulerReserve = reserve,
            Scale = scale,
            Nodes = nodes,
            Links = links,
            Drag = drag,
        };
    }

    /// <summary>
    /// Content extent used to size a surface host: the model's <see cref="CanvasLayout.ActualSize"/>,
    /// floored by a margin past the furthest node edge and a margin past the viewport so the canvas always
    /// has room to pan into and covers the visible area.
    /// </summary>
    /// <param name="layout">The tree layout, or <see langword="null"/>.</param>
    /// <param name="maxNodeRight">Largest <c>Anchor.X + Size.Width</c> among the tree's nodes.</param>
    /// <param name="maxNodeBottom">Largest <c>Anchor.Y + Size.Height</c> among the tree's nodes.</param>
    /// <param name="viewportWidth">Visible viewport width.</param>
    /// <param name="viewportHeight">Visible viewport height.</param>
    /// <param name="nodeMargin">Margin past the furthest node edge.</param>
    /// <param name="viewportMargin">Margin past the viewport edge.</param>
    public static (double Width, double Height) ComputeContentExtent(
        CanvasLayout? layout,
        double maxNodeRight,
        double maxNodeBottom,
        double viewportWidth,
        double viewportHeight,
        double nodeMargin = DefaultNodeMargin,
        double viewportMargin = DefaultViewportMargin)
    {
        double Sanitize(double value, double fallback)
            => IsFinite(value) ? value : fallback;

        var viewportW = Math.Max(0d, Sanitize(viewportWidth, 0d));
        var viewportH = Math.Max(0d, Sanitize(viewportHeight, 0d));
        var modelW = Math.Max(0d, Sanitize(layout?.ActualSize.Width ?? 0d, 0d));
        var modelH = Math.Max(0d, Sanitize(layout?.ActualSize.Height ?? 0d, 0d));
        var minW = Math.Max(Sanitize(maxNodeRight, 0d) + nodeMargin, viewportW + viewportMargin);
        var minH = Math.Max(Sanitize(maxNodeBottom, 0d) + nodeMargin, viewportH + viewportMargin);
        return (Math.Max(1d, Math.Max(modelW, minW)), Math.Max(1d, Math.Max(modelH, minH)));
    }

    private static bool IsFinite(double value)
        => !double.IsNaN(value) && !double.IsInfinity(value);

    private static bool TryEndpoint(
        ISlotComponent slot,
        double scaleFactor,
        IReadOnlyDictionary<ISlotComponent, (double X, double Y)>? overrides,
        Func<ISlotComponent, double>? slotScaleSelector,
        double currentScale,
        out double x,
        out double y)
    {
        if (overrides is not null && overrides.TryGetValue(slot, out var overridden))
        {
            x = overridden.X;
            y = overridden.Y;
            return IsFinite(x) && IsFinite(y);
        }

        var anchor = slot.Anchor;
        var endpointScale = scaleFactor;
        if (slotScaleSelector is not null)
        {
            var measuredScale = slotScaleSelector(slot);
            if (IsFinite(measuredScale) && measuredScale > 0d)
            {
                endpointScale = measuredScale / currentScale;
            }
        }

        x = anchor.Horizontal * endpointScale;
        y = anchor.Vertical * endpointScale;
        return IsFinite(x) && IsFinite(y);
    }
}
