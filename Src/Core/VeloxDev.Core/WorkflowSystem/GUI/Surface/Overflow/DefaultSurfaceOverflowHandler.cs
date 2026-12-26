using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>The default overflow handler: detects overflow regions, drives smooth scrolling, and completes canvas expansion first.</summary>
/// <remarks>
/// <para>
/// <see cref="WorkflowInput.OverflowRegionDetector"/> (default <see cref="DefaultSurfaceOverflowRegionDetector"/>)
/// decides whether the expected viewport has entered an overflow region and returns a signed drive per axis.
/// The handler smooths that drive (<see cref="DriveSmoothing"/>) and turns it into a per-signal scroll delta of
/// at most <see cref="MaxScrollStepRatio"/> of the viewport span, producing gradual acceleration while the element
/// stays in the region; an axis whose detected drive is zero is left untouched.
/// </para>
/// <para>
/// ExpandCanvas runs to completion before Scroll writes anything. For each axis whose scroll target falls
/// outside the host's reachable range, the layout cover grows by
/// <c>max(excess, <see cref="WorkflowSurfaceMath.DefaultPanExtendRatio"/> × axis base extent)</c>
/// (<see cref="WorkflowSurfaceMath.ProportionalExtendStep"/>), then <see cref="ISurfaceScrollHost.ExpandCanvas"/>
/// is called and the range is re-read until both axes are reachable. Negative growth re-derives the target from
/// the new <see cref="CanvasLayout.ActualOffset"/>.
/// </para>
/// </remarks>
public sealed class DefaultSurfaceOverflowHandler : ISurfaceOverflowHandler
{
    /// <summary>Exponential smoothing factor applied to the detected region drive per overflow signal.</summary>
    public const double DriveSmoothing = 0.25d;

    /// <summary>Maximum scroll distance per signal at full drive, as a fraction of the viewport span.</summary>
    public const double MaxScrollStepRatio = 0.02d;

    /// <summary>
    /// Default scroll offset grid in platform units. Overflow scrolling snaps its target to whole units on
    /// every host unless the host implements <see cref="ISurfaceScrollHostOffsetGrid"/> with a custom step,
    /// so the viewport delta followers receive matches the offset the platform renders.
    /// </summary>
    public const double DefaultOffsetStep = 1d;

    /// <summary>The shared instance.</summary>
    public static readonly DefaultSurfaceOverflowHandler Instance = new();

    private DefaultSurfaceOverflowHandler() { }

    /// <inheritdoc />
    public SurfaceOverflowResult Handle(SurfaceOverflowContext context, SurfaceOverflowTarget target)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        var layout = target.Layout;
        var host = target.ScrollHost;
        if (layout is null || host is null) return SurfaceOverflowResult.None;

        var expected = context.ExpectedViewport;
        if (expected.IsEmpty) return SurfaceOverflowResult.None;

        var actions = context.Actions;
        var currentX = host.HorizontalOffset;
        var currentY = host.VerticalOffset;
        var viewportWidth = host.ViewportWidth;
        var viewportHeight = host.ViewportHeight;

        // 区域检测器给出该轴是否落入溢出区域及力度；后端对力度做平滑，再换算成每信号的滚动增量。
        var detector = target.Input.OverflowRegionDetector ?? DefaultSurfaceOverflowRegionDetector.Instance;
        var drive = detector.Detect(context, target);
        target.Input.StepOverflowDrive(drive.HorizontalDrive, drive.VerticalDrive, DriveSmoothing);
        var driveX = target.Input.OverflowDriveX;
        var driveY = target.Input.OverflowDriveY;

        var localLeft = WorkflowSurfaceMath.ToCanvasLocal(currentX, layout.ActualOffset.Horizontal);
        var localTop = WorkflowSurfaceMath.ToCanvasLocal(currentY, layout.ActualOffset.Vertical);
        var desiredLeft = localLeft + driveX * viewportWidth * MaxScrollStepRatio;
        var desiredTop = localTop + driveY * viewportHeight * MaxScrollStepRatio;
        var directionX = desiredLeft.CompareTo(localLeft);
        var directionY = desiredTop.CompareTo(localTop);
        var desiredX = SnapOffset(host, WorkflowSurfaceMath.ToScroll(desiredLeft, 0d, layout).Horizontal, horizontal: true, directionX);
        var desiredY = SnapOffset(host, WorkflowSurfaceMath.ToScroll(0d, desiredTop, layout).Vertical, horizontal: false, directionY);

        var expanded = false;
        if (actions.HasFlag(SurfaceOverflowActions.ExpandCanvas))
        {
            expanded = EnsureReachable(layout, host, desiredLeft, desiredTop, directionX, directionY, ref desiredX, ref desiredY);
        }

        var range = host as ISurfaceScrollHostRange;
        var minX = range?.HorizontalMinimum ?? 0d;
        var minY = range?.VerticalMinimum ?? 0d;
        var maxX = host.HorizontalMaximum;
        var maxY = host.VerticalMaximum;
        var targetX = WorkflowSurfaceMath.ClampValue(desiredX, minX, maxX);
        var targetY = WorkflowSurfaceMath.ClampValue(desiredY, minY, maxY);
        var scrolled = false;
        if (actions.HasFlag(SurfaceOverflowActions.Scroll)
            && (Math.Abs(targetX - currentX) > 1e-6d || Math.Abs(targetY - currentY) > 1e-6d))
        {
            host.ApplyOffset(targetX, targetY);
            scrolled = true;
        }

        var finalX = actions.HasFlag(SurfaceOverflowActions.Scroll) ? targetX : currentX;
        var finalY = actions.HasFlag(SurfaceOverflowActions.Scroll) ? targetY : currentY;
        var viewport = new Viewport(
            finalX - layout.ActualOffset.Horizontal,
            finalY - layout.ActualOffset.Vertical,
            host.ViewportWidth,
            host.ViewportHeight);

        return new SurfaceOverflowResult(expanded || scrolled, expanded, finalX, finalY, viewport);
    }

    private static bool EnsureReachable(
        CanvasLayout layout, ISurfaceScrollHost host,
        double desiredLeft, double desiredTop, int directionX, int directionY,
        ref double desiredX, ref double desiredY)
    {
        var expanded = false;
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var range = host as ISurfaceScrollHostRange;
            var minX = range?.HorizontalMinimum ?? 0d;
            var minY = range?.VerticalMinimum ?? 0d;
            var maxX = host.HorizontalMaximum;
            var maxY = host.VerticalMaximum;
            desiredX = SnapOffset(host, WorkflowSurfaceMath.ToScroll(desiredLeft, 0d, layout).Horizontal, horizontal: true, directionX);
            desiredY = SnapOffset(host, WorkflowSurfaceMath.ToScroll(0d, desiredTop, layout).Vertical, horizontal: false, directionY);

            var leftX = desiredX < minX;
            var rightX = desiredX > maxX;
            var leftY = desiredY < minY;
            var rightY = desiredY > maxY;
            if (!leftX && !rightX && !leftY && !rightY) break;

            var stepX = WorkflowSurfaceMath.ProportionalExtendStep(layout, horizontal: true);
            var stepY = WorkflowSurfaceMath.ProportionalExtendStep(layout, horizontal: false);
            var grew = false;

            if (leftX)
            {
                var growth = Math.Max(minX - desiredX, stepX);
                layout.NegativeOffset = new Offset(layout.NegativeOffset.Horizontal + growth, layout.NegativeOffset.Vertical);
                grew = true;
            }
            else if (rightX)
            {
                var growth = Math.Max(desiredX - maxX, stepX) + PositiveHostGap(layout, host, horizontal: true, maxX);
                layout.PositiveOffset = new Offset(layout.PositiveOffset.Horizontal + growth, layout.PositiveOffset.Vertical);
                grew = true;
            }

            if (leftY)
            {
                var growth = Math.Max(minY - desiredY, stepY);
                layout.NegativeOffset = new Offset(layout.NegativeOffset.Horizontal, layout.NegativeOffset.Vertical + growth);
                grew = true;
            }
            else if (rightY)
            {
                var growth = Math.Max(desiredY - maxY, stepY) + PositiveHostGap(layout, host, horizontal: false, maxY);
                layout.PositiveOffset = new Offset(layout.PositiveOffset.Horizontal, layout.PositiveOffset.Vertical + growth);
                grew = true;
            }

            if (!grew) break;
            expanded = true;
            host.ExpandCanvas();
        }

        return expanded;
    }

    // 宿主 extent 可能还包含布局之外的节点余量/标尺带；把这部分差额一起补进正向覆盖，扩一档就能让宿主 max 到位。
    private static double PositiveHostGap(CanvasLayout layout, ISurfaceScrollHost host, bool horizontal, double max)
    {
        var hostExtent = max + (horizontal ? host.ViewportWidth : host.ViewportHeight);
        var layoutExtent = horizontal ? layout.ActualSize.Width : layout.ActualSize.Height;
        return Math.Max(0d, hostExtent - layoutExtent);
    }

    // 所有平台都按整单位（或宿主自定义网格）对齐溢出滚动目标：节点按视口增量跟随滚动时，
    // 若滚动与节点渲染分别做像素取整，亚像素误差会逐帧表现为左右/上下的轻微来回抖动。
    private static double SnapOffset(ISurfaceScrollHost host, double value, bool horizontal, int direction)
    {
        var step = DefaultOffsetStep;
        if (host is ISurfaceScrollHostOffsetGrid grid)
        {
            var configured = horizontal ? grid.HorizontalOffsetStep : grid.VerticalOffsetStep;
            if (!(configured > 0d) || double.IsNaN(configured) || double.IsInfinity(configured)) return value;
            step = configured;
        }

        if (!(step > 0d) || double.IsNaN(step) || double.IsInfinity(step)) return value;
        var units = value / step;
        var lower = Math.Floor(units);
        var fraction = units - lower;
        var snapped = fraction < 0.5d ? lower
            : fraction > 0.5d ? lower + 1d
            : direction < 0 ? lower
            : lower + 1d;
        return snapped * step;
    }


}
