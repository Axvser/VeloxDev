using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// Pure, GUI-agnostic coordinate math shared by every workflow-surface adapter (WPF, Avalonia, WinUI,
/// MAUI, WinForms, Razor, Jalium). Each adapter previously inlined the same formulas into its surface
/// behavior / minimap overlay / grid decorator; these helpers own the single canonical copy.
///
/// All methods operate on <see cref="double"/> plus Core model types (<see cref="CanvasLayout"/>,
/// <see cref="Anchor"/>, <see cref="Offset"/>) — adapters map their native point types to doubles at the
/// call boundary, so Core carries no GUI-framework dependency.
/// </summary>
public static class WorkflowSurfaceMath
{
    /// <summary>
    /// Default proportional growth for continuous drag-pan overscroll: when a pan pushes past a content edge the
    /// canvas grows by at least this fraction of the current axis extent (see <see cref="ClampScrollOffset"/>),
    /// instead of pixel-for-pixel with the mouse. Adapters wire it into their drag-pan call sites only;
    /// zoom-pivot/cover and minimap sites stay exact (ratio 0).
    /// </summary>
    public const double DefaultPanExtendRatio = 0.15;

    /// <summary>Smallest workspace zoom scale (the most collapsed the graph may get).</summary>
    public const double MinZoomScale = 0.1d;

    /// <summary>Largest workspace zoom scale (the most expanded the graph may get).</summary>
    public const double MaxZoomScale = 10d;

    /// <summary>Scale multiplier of one wheel notch: <see cref="CanvasLayout.Scale"/> is the collapse factor.</summary>
    public const double ZoomStepFactor = 1.1d;

    // ── ① Viewport / scroll↔canvas-local conversion ──────────────────────────

    /// <summary>
    /// Converts a scroll coordinate to canvas-local space: <c>local = scroll − actualOffset</c>.
    /// The canvas is translated by <see cref="CanvasLayout.ActualOffset"/>, so canvas-local coordinates
    /// (node and slot anchors) and scroll coordinates differ by exactly that offset.
    /// </summary>
    public static double ToCanvasLocal(double scroll, double actualOffset)
        => scroll - actualOffset;

    /// <summary>
    /// Converts a scroll point to a canvas-local <see cref="Anchor"/>: <c>local = scroll − ActualOffset</c>.
    /// Used when writing pointer positions back to the model (e.g. <c>SetPointerCommand</c>, slot hit-testing).
    /// </summary>
    public static Anchor ToCanvasLocalAnchor(double scrollX, double scrollY, int layer, CanvasLayout layout)
        => new(scrollX - layout.ActualOffset.Horizontal, scrollY - layout.ActualOffset.Vertical, layer);

    /// <summary>
    /// Converts a canvas-local point to the scroll coordinate: <c>scroll = local + ActualOffset</c>.
    /// </summary>
    public static Offset ToScroll(double localX, double localY, CanvasLayout layout)
        => new(localX + layout.ActualOffset.Horizontal, localY + layout.ActualOffset.Vertical);

    /// <summary>Fraction of the viewport size used as directional prefetch lookahead during canvas pan.</summary>
    public const double PanPrefetchAheadFraction = 0.5d;

    private const double PanPrefetchDirectionEpsilon = 0.5d;

    /// <summary>
    /// Returns the directional prefetch target for a canvas pan: <paramref name="current"/> shifted by
    /// <see cref="PanPrefetchAheadFraction"/> of its size along every axis that moved.
    /// </summary>
    /// <param name="current">The viewport currently displayed by the surface.</param>
    /// <param name="deltaX">Horizontal viewport movement since the previous pan step.</param>
    /// <param name="deltaY">Vertical viewport movement since the previous pan step.</param>
    /// <returns>
    /// The viewport to pre-materialize, or <paramref name="current"/> when neither axis moved enough to give a
    /// direction.
    /// </returns>
    public static Viewport PanPrefetchViewport(Viewport current, double deltaX, double deltaY)
    {
        if (current.IsEmpty)
            return default;

        var shiftX = Math.Abs(deltaX) < PanPrefetchDirectionEpsilon
            ? 0d
            : Math.Sign(deltaX) * current.Width * PanPrefetchAheadFraction;
        var shiftY = Math.Abs(deltaY) < PanPrefetchDirectionEpsilon
            ? 0d
            : Math.Sign(deltaY) * current.Height * PanPrefetchAheadFraction;

        return shiftX == 0d && shiftY == 0d
            ? current
            : new Viewport(current.Horizontal + shiftX, current.Vertical + shiftY, current.Width, current.Height);
    }

    /// <summary>
    /// Returns the directional prefetch target for a canvas pan from the previous and current viewports.
    /// </summary>
    /// <param name="current">The viewport currently displayed by the surface.</param>
    /// <param name="previous">The previously displayed viewport, or an empty viewport when unknown.</param>
    /// <returns>The viewport to pre-materialize in the direction of movement.</returns>
    public static Viewport PanPrefetchViewport(Viewport current, Viewport previous)
    {
        if (current.IsEmpty || previous.IsEmpty)
            return current;

        return PanPrefetchViewport(
            current,
            current.Horizontal - previous.Horizontal,
            current.Vertical - previous.Vertical);
    }

    /// <summary>Below this, a coordinate is the scroll viewer reporting "has not moved" rather than a position.</summary>
    private const double ViewportRestoreEpsilon = 0.5;

    /// <summary>
    /// Whether <paramref name="layout"/> carries a viewport position worth restoring — anything but the default
    /// <c>(0, 0)</c>.
    /// </summary>
    /// <remarks>
    /// The predicate an adapter consults when a tree arrives. A layout with no saved position is left alone: the
    /// scroll viewer already sits at the origin, which is that position.
    /// </remarks>
    public static bool HasViewportRestore(CanvasLayout layout)
        => Math.Abs(layout.ViewportOffset.Horizontal) > ViewportRestoreEpsilon
           || Math.Abs(layout.ViewportOffset.Vertical) > ViewportRestoreEpsilon;

    /// <summary>
    /// The scroll position that shows <paramref name="layout"/>'s saved viewport:
    /// <c>scroll = local + ActualOffset</c>. Inverse of <see cref="ViewportOffsetFromScroll"/>.
    /// </summary>
    public static Offset ViewportRestoreScroll(CanvasLayout layout)
        => ToScroll(layout.ViewportOffset.Horizontal, layout.ViewportOffset.Vertical, layout);

    /// <summary>
    /// The canvas-local <see cref="CanvasLayout.ViewportOffset"/> to persist for a scroll position:
    /// <c>local = scroll − ActualOffset</c>. Inverse of <see cref="ViewportRestoreScroll"/>.
    /// </summary>
    /// <remarks>
    /// Adapters persist through this rather than calling <see cref="ToCanvasLocal"/> themselves, so that every write
    /// site names its direction. Writing the raw scroll is a defect that stays invisible until
    /// <see cref="CanvasLayout.ActualOffset"/> is non-zero — which is why it survived in one adapter.
    /// </remarks>
    public static Offset ViewportOffsetFromScroll(double scrollX, double scrollY, CanvasLayout layout)
        => new(ToCanvasLocal(scrollX, layout.ActualOffset.Horizontal),
               ToCanvasLocal(scrollY, layout.ActualOffset.Vertical));

    // ── ② Pan overscroll clamp ───────────────────────────────────────────────

    /// <summary>
    /// Clamps a desired scroll offset to <c>[0, max]</c> and, when it overshoots, expands the canvas by
    /// writing the overshoot into the layout's <see cref="CanvasLayout.NegativeOffset"/> (before origin)
    /// or <see cref="CanvasLayout.PositiveOffset"/> (past the content edge). Returns the clamped offset
    /// the caller should apply to the scroll viewer.
    ///
    /// <paramref name="max"/> is supplied by the caller because each adapter computes the scroll extent
    /// differently (usually <c>Extent − Viewport</c>; other hosts derive their own native extent and guard against NaN).
    ///
    /// <paramref name="threshold"/> is a dead-band on the overshoot magnitude: the canvas only expands when
    /// the overshoot exceeds it. Every adapter passes <c>0</c> (always expand).
    ///
    /// <paramref name="extendRatio"/> makes expansion discrete instead of pixel-for-pixel. When &gt; 0 the written
    /// growth is <c>max(excess, extendRatio × axis extent)</c>, so one pan past an edge buys headroom proportional
    /// to the current canvas instead of re-growing (and re-laying-out / re-decorating) on every overshoot frame.
    /// Ratio 0 (default) keeps the exact 1:1 behaviour, so zoom-pivot/cover and minimap call sites are unchanged.
    ///
    /// Positive vs negative edge semantics differ because <see cref="CanvasLayout.ActualOffset"/> == NegativeOffset:
    ///  - Positive (past the far edge): growth only lengthens the extent — rendered content never moves and the
    ///    return value stays the caller's <paramref name="max"/>; the fresh headroom is then glided through by
    ///    ordinary scrolling on subsequent frames.
    ///  - Negative (before origin): growth raises ActualOffset, which translates every rendered element, so a
    ///    quantized step would lurch content under the cursor. To compensate, when <paramref name="extendRatio"/>
    ///    &gt; 0 the method returns the grown amount instead of 0 — the caller scrolls forward by the same delta,
    ///    cancelling the translate and keeping the grabbed content stable while gaining the headroom. At ratio 0 the
    ///    exact 1:1 growth *is* the pan, so the return stays 0.
    /// </summary>
    public static double ClampScrollOffset(double desired, double max, CanvasLayout layout, bool horizontal,
        double threshold = 0d, double extendRatio = 0d)
    {
        if (desired < 0)
        {
            var excess = -desired;
            if (excess > threshold)
            {
                var growth = OvershootGrowth(excess, layout, horizontal, extendRatio);
                layout.NegativeOffset = horizontal
                    ? new Offset(layout.NegativeOffset.Horizontal + growth, layout.NegativeOffset.Vertical)
                    : new Offset(layout.NegativeOffset.Horizontal, layout.NegativeOffset.Vertical + growth);
                // Scroll compensation: when the growth is discrete (extendRatio > 0) the caller scrolls forward
                // by the grown amount, so translate(+growth) and scroll(+growth) cancel under the cursor.
                return extendRatio > 0 ? growth : 0;
            }
            return 0;
        }

        if (desired > max)
        {
            var excess = desired - max;
            if (excess > threshold)
            {
                var growth = OvershootGrowth(excess, layout, horizontal, extendRatio);
                layout.PositiveOffset = horizontal
                    ? new Offset(layout.PositiveOffset.Horizontal + growth, layout.PositiveOffset.Vertical)
                    : new Offset(layout.PositiveOffset.Horizontal, layout.PositiveOffset.Vertical + growth);
            }
            return max;
        }

        return desired;
    }

    /// <summary>
    /// Discrete overshoot growth for <see cref="ClampScrollOffset"/>: the exact <paramref name="excess"/> when
    /// <paramref name="extendRatio"/> is 0, otherwise the larger of the excess and a quantum proportional to the
    /// current axis extent — so a pan past an edge extends by a step relative to the canvas, never just one pixel.
    /// </summary>
    private static double OvershootGrowth(double excess, CanvasLayout layout, bool horizontal, double extendRatio)
        => extendRatio > 0 ? Math.Max(excess, ProportionalExtendStep(layout, horizontal, extendRatio)) : excess;

    /// <summary>
    /// The one-step canvas growth for <paramref name="extendRatio"/>: that fraction of the axis base extent
    /// (<c>OriginSize + PositiveOffset + NegativeOffset</c>). Returns 0 when the ratio is not positive.
    /// </summary>
    /// <param name="layout">The layout whose current axis extent is read.</param>
    /// <param name="horizontal">Whether to measure the horizontal axis.</param>
    /// <param name="extendRatio">Fraction of the axis extent; defaults to <see cref="DefaultPanExtendRatio"/>.</param>
    public static double ProportionalExtendStep(CanvasLayout layout, bool horizontal, double extendRatio = DefaultPanExtendRatio)
        => extendRatio > 0d ? extendRatio * AxisBaseExtent(layout, horizontal) : 0d;

    /// <summary>
    /// Canvas extent of an axis before any zoom auto-extend: <c>OriginSize + PositiveOffset + NegativeOffset</c>.
    /// Mirrors the baseWidth/baseHeight terms CanvasLayout recomputes inside its layout Update — the quantum is
    /// scaled by the same extent the canvas grows from, so the two cannot drift.
    /// </summary>
    private static double AxisBaseExtent(CanvasLayout layout, bool horizontal)
        => horizontal
            ? layout.OriginSize.Width + layout.PositiveOffset.Horizontal + layout.NegativeOffset.Horizontal
            : layout.OriginSize.Height + layout.PositiveOffset.Vertical + layout.NegativeOffset.Vertical;

    /// <summary>
    /// Maximum scroll offset for a ScrollViewer: <c>max = max(0, extent − viewport)</c>.
    /// Each adapter resolves its own native extent and viewport before calling this.
    /// </summary>
    public static double ScrollMax(double extent, double viewport)
        => Math.Max(0, extent - viewport);

    /// <summary>
    /// Clamps a value to <c>[min, max]</c>. Replaces the repeated <c>Math.Max(min, Math.Min(v, max))</c>
    /// written by hand in every surface behavior and minimap after overscroll clamping.
    /// </summary>
    public static double ClampValue(double value, double min, double max)
        => Math.Max(min, Math.Min(value, max));

    // ── ③ Grid offset math ───────────────────────────────────────────────────

    /// <summary>
    /// Left edge of the visible canvas-local region: <c>localLeft = ScrollOffsetX − ContentOffsetX</c>.
    /// The grid decorator starts drawing its vertical lines from this x-coordinate.
    /// </summary>
    public static double GridCanvasLeft(double scrollOffset, double contentOffset)
        => scrollOffset - contentOffset;

    /// <summary>
    /// Converts a canvas-local x-coordinate to an x-coordinate inside the content area:
    /// <c>x = contentRect.X + (localValue − localLeft)</c>.
    /// </summary>
    public static double GridX(double localValue, double localLeft, double contentRectX)
        => contentRectX + (localValue - localLeft);

    /// <summary>
    /// Top edge of the visible canvas-local region: <c>localTop = ScrollOffsetY − ContentOffsetY</c>.
    /// Y-axis mirror of <see cref="GridCanvasLeft"/> (previously every grid decorator inlined this).
    /// </summary>
    public static double GridCanvasTop(double scrollOffset, double contentOffset)
        => scrollOffset - contentOffset;

    /// <summary>
    /// Converts a canvas-local y-coordinate to a y-coordinate inside the content area:
    /// <c>y = contentRect.Y + (localValue − localTop)</c>. Y-axis mirror of <see cref="GridX"/>.
    /// </summary>
    public static double GridY(double localValue, double localTop, double contentRectY)
        => contentRectY + (localValue - localTop);

    /// <summary>
    /// Grid-line snapping: the first canvas-local value aligned to the spacing grid at or below
    /// <paramref name="localLeft"/>: <c>first = ⌊localLeft / spacing⌋ · spacing</c>. Every grid
    /// decorator previously inlined this loop-start computation.
    /// </summary>
    public static double GridFirstLine(double localLeft, double spacing)
        => Math.Floor(localLeft / spacing) * spacing;

    // ── ④ Slot anchor conversion ─────────────────────────────────────────────

    /// <summary>
    /// Computes the slot anchor from a measured visual center in scroll space:
    /// <c>anchor = visualCenter − ActualOffset</c> (anchors live in canvas-local space). Layer is preserved from
    /// the slot.
    /// </summary>
    public static Anchor SlotAnchorFromVisualCenter(double centerX, double centerY, int layer, CanvasLayout layout)
        => new(centerX - layout.ActualOffset.Horizontal, centerY - layout.ActualOffset.Vertical, layer);

    /// <summary>
    /// Computes the slot anchor from a node anchor plus a local offset (used when no coordinate host is
    /// available): <c>anchor = nodeAnchor + local</c>.
    /// </summary>
    public static Anchor SlotAnchorFromNode(double nodeX, double nodeY, double localX, double localY, int layer)
        => new(nodeX + localX, nodeY + localY, layer);

    /// <summary>
    /// Computes the slot anchor from a measured visual center that is already in canvas-local
    /// space: <c>anchor = center</c>. Adapters whose canvas-level translation (WPF's
    /// per-node offset / WinUI &amp; MAUI's canvas <c>Translation</c>) is already inverted by the
    /// coordinate-host transform land here; <see cref="SlotAnchorFromVisualCenter"/> is the
    /// scroll-space variant that still subtracts <c>ActualOffset</c>. Choosing the wrong one is
    /// a silent offset bug, so the two contracts are named explicitly.
    /// </summary>
    public static Anchor SlotAnchorFromCanvasLocal(double centerX, double centerY, int layer)
        => new(centerX, centerY, layer);

    // ── ⑤ Minimap mapping ────────────────────────────────────────────────────

    /// <summary>
    /// Computes the uniform scale and top-left origin that fit the content bounds into the padded draw
    /// area, centered on the smaller axis: <c>scale = min(drawW/max(1,cw), drawH/max(1,ch))</c>,
    /// <c>origin = padding + (draw − content·scale)/2</c>. All seven adapters share this formula.
    /// </summary>
    public static (double OriginX, double OriginY, double Scale) MinimapFit(
        double contentWidth, double contentHeight,
        double drawWidth, double drawHeight, double padding)
    {
        var scale = Math.Min(drawWidth / Math.Max(1, contentWidth), drawHeight / Math.Max(1, contentHeight));
        var originX = padding + (drawWidth - contentWidth * scale) / 2;
        var originY = padding + (drawHeight - contentHeight * scale) / 2;
        return (originX, originY, scale);
    }

    /// <summary>
    /// Maps a canvas-local point onto the minimap draw area through a computed fit transform:
    /// <c>local = origin + (content − contentOrigin)·scale</c>. Used to position node thumbnails,
    /// link endpoints, and the viewport indicator in every minimap render loop.
    /// </summary>
    public static (double LocalX, double LocalY) MinimapLocal(
        double contentX, double contentY,
        double contentLeft, double contentTop,
        double originX, double originY, double scale)
        => (originX + (contentX - contentLeft) * scale, originY + (contentY - contentTop) * scale);

    /// <summary>
    /// Maps the world-space viewport rectangle onto the minimap draw area through the same fit transform
    /// the content uses (<paramref name="originX"/>/<paramref name="originY"/>/<paramref name="scale"/> —
    /// pass the values from <see cref="MinimapFit"/>), with the indicator size floored to
    /// <paramref name="minRectSize"/> pixels, capped to the minimap bounds, and the position clamped to
    /// stay inside the minimap (<c>mmWidth × mmHeight</c>). The size cap keeps the block from overflowing
    /// when the viewport is larger than the fitted content (small workflows). WPF/MAUI/Avalonia/WinUI use
    /// a minimum of 2, the WinForms demo 4.
    /// </summary>
    public static (double X, double Y, double Width, double Height) MinimapViewportRect(
        double originX, double originY, double scale,
        double vpLeft, double vpTop, double vpWidth, double vpHeight,
        double contentLeft, double contentTop,
        double mmWidth, double mmHeight, double minRectSize)
    {
        var (x, y) = MinimapLocal(vpLeft, vpTop, contentLeft, contentTop, originX, originY, scale);
        var w = Math.Min(mmWidth, Math.Max(minRectSize, vpWidth * scale));
        var h = Math.Min(mmHeight, Math.Max(minRectSize, vpHeight * scale));
        x = Math.Max(0, Math.Min(mmWidth - w, x));
        y = Math.Max(0, Math.Min(mmHeight - h, y));
        return (x, y, w, h);
    }

    /// <summary>
    /// Resolves a minimap point back to canvas-local space: <c>local = (mm − origin)/scale + contentLeft</c>.
    /// </summary>
    public static (double LocalX, double LocalY) MinimapToCanvasLocal(
        double mmX, double mmY, double originX, double originY, double scale,
        double contentLeft, double contentTop)
        => ((mmX - originX) / scale + contentLeft, (mmY - originY) / scale + contentTop);

    /// <summary>
    /// Converts a canvas-local target into a scroll offset that centers it on the viewport:
    /// <c>scroll = local − viewportSize/2 + contentOffset</c>. The caller then clamps/expands via
    /// <see cref="ClampScrollOffset"/> against the range its viewport host reports.
    /// </summary>
    public static (double ScrollX, double ScrollY) MinimapToScroll(
        double localX, double localY, double viewportWidth, double viewportHeight,
        double contentOffsetX, double contentOffsetY)
        => (localX - viewportWidth / 2 + contentOffsetX, localY - viewportHeight / 2 + contentOffsetY);

    /// <summary>
    /// The scroll offset that centers the canvas-local point (<paramref name="localX"/>, <paramref name="localY"/>)
    /// in a viewport: <c>scroll = local − viewportSize/2 + ActualOffset</c>.
    /// </summary>
    /// <remarks>
    /// Callers resolve the result against their own scrollable range by passing it through
    /// <see cref="ClampScrollOffset"/> with <c>extendRatio: 0</c> (growing
    /// <see cref="CanvasLayout.NegativeOffset"/> / <see cref="CanvasLayout.PositiveOffset"/> by the exact excess)
    /// and then re-reading the range; a surface that cannot grow clamps with <see cref="ClampValue"/>, so the
    /// point lands as close to the center as it allows. This is the absolute counterpart of the wheel scroll:
    /// <see cref="CanvasLayout.ViewportOffset"/> holds <c>scroll − ActualOffset</c>, so the inverse is exactly the
    /// offset added here.
    /// </remarks>
    public static (double ScrollX, double ScrollY) CenterScroll(
        double localX, double localY, double viewportWidth, double viewportHeight, CanvasLayout layout)
        => (localX - viewportWidth / 2 + layout.ActualOffset.Horizontal,
            localY - viewportHeight / 2 + layout.ActualOffset.Vertical);

    /// <summary>
    /// Scroll-space coordinates of the center of the currently visible viewport:
    /// <c>center = scrollOffset + viewportSize/2</c>. This is the point whose world position a
    /// viewport-center zoom keeps fixed (<see cref="LayoutPivot"/>). Clamped to the scrollable
    /// range so it stays meaningful even before the surface lays out.
    /// </summary>
    public static (double X, double Y) ScrollCenter(double scrollX, double scrollY, double viewportWidth, double viewportHeight)
        => (scrollX + viewportWidth / 2, scrollY + viewportHeight / 2);

    /// <summary>
    /// The world point currently under the center of the visible viewport, through the layout's coordinate
    /// chain. Nodes always render at canvas-local origin-collapsed <c>world/scale</c>; the surface
    /// translates by <see cref="CanvasLayout.ActualOffset"/> and the scroll offset subtracts, so the
    /// canvas-local coordinate at the viewport center is <c>scrollCenter − ActualOffset</c>, and inverting
    /// the collapse gives <c>world = (scrollCenter − ActualOffset)·scale</c>. In viewport-center mode the
    /// adapter captures this world point, writes it as the new <see cref="CanvasLayout.CollapsePivot"/>,
    /// and scrolls to <see cref="PivotCenterScroll"/> so it stays at the viewport center. The canvas
    /// geometry is untouched by the zoom — only the scroll moves.
    /// </summary>
    public static (double WorldX, double WorldY) WorldAtViewportCenter(
        double scrollX, double scrollY, double viewportWidth, double viewportHeight,
        CanvasLayout layout)
    {
        var (cx, cy) = ScrollCenter(scrollX, scrollY, viewportWidth, viewportHeight);
        var sx = layout.Scale.Horizontal == 0 ? 1 : layout.Scale.Horizontal;
        var sy = layout.Scale.Vertical == 0 ? 1 : layout.Scale.Vertical;
        return (
            (cx - layout.ActualOffset.Horizontal) * sx,
            (cy - layout.ActualOffset.Vertical) * sy);
    }

    /// <summary>
    /// Scroll-space offset that puts the world <paramref name="pivotX"/>/<paramref name="pivotY"/> (the
    /// <see cref="CanvasLayout.CollapsePivot"/>) at the center of a viewport of the given size. Nodes
    /// appear at <c>world/scale + ActualOffset − scroll</c>, so <c>scroll = pivot/scale + ActualOffset − viewportSize/2</c>.
    /// The canvas is not translated or resized by the zoom — <see cref="CanvasLayout.ActualOffset"/>
    /// stays == NegativeOffset, so this scroll target is the only thing that moves.
    /// </summary>
    public static (double X, double Y) PivotCenterScroll(
        double pivotX, double pivotY, CanvasLayout layout,
        double viewportWidth, double viewportHeight)
    {
        var sx = layout.Scale.Horizontal == 0 ? 1 : layout.Scale.Horizontal;
        var sy = layout.Scale.Vertical == 0 ? 1 : layout.Scale.Vertical;
        return (pivotX / sx + layout.ActualOffset.Horizontal - viewportWidth / 2,
                pivotY / sy + layout.ActualOffset.Vertical - viewportHeight / 2);
    }

    /// <summary>
    /// The collapse pivot the layout currently anchors: <see cref="CanvasLayout.CollapsePivot"/> in
    /// ViewportCenter mode, otherwise the world origin. This is the world point whose screen position a
    /// viewport-center zoom keeps fixed.
    /// </summary>
    public static Anchor LayoutPivot(CanvasLayout layout)
        => layout.ZoomCenter == ZoomCenter.ViewportCenter
            ? new Anchor(layout.CollapsePivot.Horizontal, layout.CollapsePivot.Vertical, 0)
            : new Anchor(0, 0, 0);

    /// <summary>
    /// Floors a minimap thumbnail size to a minimum pixel count: <c>max(min, size · scale)</c>.
    /// Every minimap inlined this to keep tiny nodes visible (WinForms/MAUI/Avalonia/WPF/WinUI
    /// used 2, Jalium/Razor used 1).
    /// </summary>
    public static double MinThumbSize(double size, double scale, double min)
        => Math.Max(min, size * scale);

    // ── ⑥ Scale (collapse toward the world origin / viewport-center pivot) ──────

    /// <summary>
    /// Per-node scale factor used to collapse the node toward the world origin <c>(0,0)</c>: a node whose
    /// anchor is <c>(ax, ay)</c> sees the origin at local <c>(-ax, -ay)</c>, so the whole node (position and
    /// content) is scaled about that point by <c>1/scale</c>. The larger the workspace zoom, the tighter the
    /// graph clusters around the origin — the node's model <see cref="Anchor"/> and <see cref="Size"/> stay
    /// unchanged, the canvas stays the same size, and only the render transform moves.
    /// </summary>
    public static (double ScaleX, double ScaleY, double CenterX, double CenterY) ScaleCollapse(
        double anchorX, double anchorY, double scaleX, double scaleY)
        => (SafeInverse(scaleX), SafeInverse(scaleY), -anchorX, -anchorY);

    /// <summary>
    /// Canvas-local bounds a node occupies after collapsing toward the origin:
    /// <c>(anchorX/scaleX, anchorY/scaleY, width/scaleX, height/scaleY)</c>. Mirrors the per-node
    /// <see cref="ScaleCollapse"/> render transform so minimaps (and any canvas-local overlay) can draw the
    /// collapsed thumbnails without touching the model.
    /// </summary>
    public static (double Left, double Top, double Width, double Height) ScaleVisualBounds(
        double anchorX, double anchorY, double width, double height, double scaleX, double scaleY)
    {
        var invX = SafeInverse(scaleX);
        var invY = SafeInverse(scaleY);
        return (anchorX * invX, anchorY * invY, width * invX, height * invY);
    }

    private static double SafeInverse(double value) => value == 0 ? 1 : 1 / value;

    /// <summary>
    /// Multiplicative scale change for one wheel notch. Positive <paramref name="wheelDelta"/> (wheel away
    /// from the user) zooms in, and since <see cref="CanvasLayout.Scale"/> is the collapse factor, zooming in
    /// divides it by <see cref="ZoomStepFactor"/>; scrolling the other way multiplies it. Zero leaves the
    /// scale untouched.
    /// </summary>
    public static double ZoomFactor(double wheelDelta)
        => wheelDelta > 0d ? 1d / ZoomStepFactor : wheelDelta < 0d ? ZoomStepFactor : 1d;

    /// <summary>
    /// Multiplicative scale change for <paramref name="steps"/> compounding notches in one direction.
    /// A non-positive count is treated as one notch so a caller cannot silently lose the gesture.
    /// </summary>
    public static double ZoomFactor(double wheelDelta, int steps)
    {
        if (steps <= 0) steps = 1;
        return wheelDelta > 0d
            ? Math.Pow(1d / ZoomStepFactor, steps)
            : wheelDelta < 0d
                ? Math.Pow(ZoomStepFactor, steps)
                : 1d;
    }

    /// <summary>Clamps a zoom scale to <see cref="MinZoomScale"/>..<see cref="MaxZoomScale"/>.</summary>
    public static double ClampZoomScale(double scale)
        => Math.Max(MinZoomScale, Math.Min(MaxZoomScale, scale));

    private static bool IsFinite(double value)
        => !double.IsNaN(value) && !double.IsInfinity(value);

    /// <summary>
    /// Applies <paramref name="steps"/> wheel notches (default one) to <paramref name="currentScale"/> and
    /// clamps the result to the shared zoom bounds. A non-finite or non-positive current scale is treated as 1.
    /// </summary>
    public static double NextZoomScale(double currentScale, double wheelDelta, int steps = 1)
    {
        if (!IsFinite(currentScale) || currentScale <= 0d)
        {
            currentScale = 1d;
        }

        return ClampZoomScale(currentScale * ZoomFactor(wheelDelta, steps));
    }

    // ── ⑦ Negative cover (deep-zoom reachability) ─────────────────────────────

    /// <summary>
    /// Grows the layout's negative cover so content with negative world anchors stays reachable after a
    /// zoom-in. This is the single canonical copy of a rule that WPF/WinUI/MAUI/Razor surface behaviors
    /// and the Jalium demo previously inlined as <c>EnsureNegativeCover</c>.
    ///
    /// Why it is needed: zoom-in makes <see cref="CanvasLayout.Scale"/> smaller, and every node's
    /// <see cref="INodeComponent.Anchor"/> getter collapses toward the world origin (world ÷ Scale),
    /// so negative-world content folds further negative on every notch. Meanwhile the canvas translate stays
    /// pinned at <see cref="CanvasLayout.NegativeOffset"/> (ActualOffset == NegativeOffset) and the scroll
    /// floor is 0 — once <c>collapsed &lt; −NegativeOffset</c>, that content (and the link polylines drawn in the
    /// same canvas-local collapsed frame) escapes the scrollable region on the left/top and truncates with no
    /// way to scroll it back. Reachability is exactly <c>ActualOffset ≥ −min(collapsed anchor)</c>.
    ///
    /// Callers must invoke this AFTER writing the new <see cref="CanvasLayout.Scale"/> (the collapsed anchors
    /// it reads are derived from that scale) and BEFORE any later read of <see cref="CanvasLayout.ActualOffset"/>
    /// / <see cref="CanvasLayout.ActualSize"/> (extent/translate, PivotCenterScroll, clamp) so the grown cover
    /// is absorbed by the same layout pass. Growth is monotonic (never shrinks an offset the user already
    /// expanded), and the B2 guard (min ≥ 0 → no-op) keeps positive-only surfaces bit-for-bit unchanged.
    /// </summary>
    /// <returns>True if the cover grew (the caller should re-apply layout where its branch would otherwise
    /// skip a layout pass; viewport-center branches re-apply unconditionally and can ignore the value).</returns>
    public static bool EnsureNegativeCover(ITreeComponent? tree)
    {
        if (tree is null || tree.Nodes is null)
        {
            return false;
        }

        var layout = tree.Layout;
        double minX = double.MaxValue;
        double minY = double.MaxValue;
        foreach (var node in tree.Nodes)
        {
            // Anchor already reflects the scale just applied (collapsed = world / Scale).
            var a = node.Anchor;
            if (a.Horizontal < minX)
            {
                minX = a.Horizontal;
            }

            if (a.Vertical < minY)
            {
                minY = a.Vertical;
            }
        }

        // No content, or positive-only content: nothing to cover.
        if (minX >= 0d && minY >= 0d)
        {
            return false;
        }

        var current = layout.NegativeOffset;
        var newX = Math.Max(current.Horizontal, minX < 0d ? -minX : current.Horizontal);
        var newY = Math.Max(current.Vertical, minY < 0d ? -minY : current.Vertical);
        if (Math.Abs(newX - current.Horizontal) < 0.01d && Math.Abs(newY - current.Vertical) < 0.01d)
        {
            return false;
        }

        // The setter fires CanvasLayout.Update(), which re-raises ActualSize and ActualOffset (== NegativeOffset)
        // in the same tick — the fix never touches the canvas translate directly.
        layout.NegativeOffset = new Offset(newX, newY);
        return true;
    }
}
