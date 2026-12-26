using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Default region detector: the overflow region is outside the visible viewport on each side. An element that
/// extends past an edge returns a signed drive ramped by how far it overflows (0 at the edge, 1 at
/// <see cref="EdgeRatio"/> of the viewport span or beyond).
/// </summary>
public sealed class DefaultSurfaceOverflowRegionDetector : ISurfaceOverflowRegionDetector
{
    /// <summary>Fraction of each viewport span treated as the edge detection region.</summary>
    public const double EdgeRatio = 0.1d;

    /// <summary>The shared default detector.</summary>
    public static readonly DefaultSurfaceOverflowRegionDetector Instance = new();

    private DefaultSurfaceOverflowRegionDetector() { }

    /// <inheritdoc />
    public SurfaceOverflowRegion Detect(SurfaceOverflowContext context, SurfaceOverflowTarget target)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        var layout = target.Layout;
        var host = target.ScrollHost;
        if (layout is null || host is null) return SurfaceOverflowRegion.None;

        var viewportWidth = host.ViewportWidth;
        var viewportHeight = host.ViewportHeight;
        if (viewportWidth <= 0d || viewportHeight <= 0d) return SurfaceOverflowRegion.None;

        var expected = context.ExpectedViewport;
        if (expected.IsEmpty) return SurfaceOverflowRegion.None;

        var left = host.HorizontalOffset - layout.ActualOffset.Horizontal;
        var top = host.VerticalOffset - layout.ActualOffset.Vertical;
        var horizontal = AxisDrive(left, viewportWidth, expected.Horizontal, expected.Width);
        var vertical = AxisDrive(top, viewportHeight, expected.Vertical, expected.Height);
        return new SurfaceOverflowRegion(horizontal, vertical);
    }

    private static double AxisDrive(double viewportStart, double viewportSpan, double elementStart, double elementSpan)
    {
        var band = viewportSpan * EdgeRatio;
        if (band <= 0d || elementSpan <= 0d) return 0d;

        var viewportEnd = viewportStart + viewportSpan;
        var elementEnd = elementStart + elementSpan;
        var rightPenetration = elementEnd - viewportEnd;
        var leftPenetration = viewportStart - elementStart;
        var right = rightPenetration <= 0d ? 0d : Math.Min(1d, rightPenetration / band);
        var left = leftPenetration <= 0d ? 0d : Math.Min(1d, leftPenetration / band);

        if (right > 0d && left > 0d)
        {
            if (right > left) return right;
            if (left > right) return -left;
            return 0d;
        }

        return right > 0d ? right : left > 0d ? -left : 0d;
    }
}
