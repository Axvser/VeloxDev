using System;
using System.Collections.Generic;
using System.Globalization;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The single SVG path formatter for workflow links. Both the surface frame builder and the link-view
/// templates consume it, so a surface frame and a view render always emit byte-identical <c>d</c> strings
/// and the client keeps no copy of the curve maths.
/// </summary>
/// <remarks>
/// All numbers use invariant culture so SVG attributes never receive a comma decimal separator. Cubic paths
/// keep one decimal; sampled polylines keep up to four decimals with trailing zeros trimmed.
/// </remarks>
public static class WorkflowLinkPathFormatter
{
    /// <summary>Default control-point pull used by surface frames and simple link views.</summary>
    public const double DefaultPullMinimum = 40d;

    /// <summary>Formats a number with up to four decimals and no trailing zeros (the polyline precision).</summary>
    public static string Number(double value)
        => value.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>Formats a number with one decimal (the cubic path precision).</summary>
    public static string CubicNumber(double value)
        => value.ToString("F1", CultureInfo.InvariantCulture);

    /// <summary>Formats four cubic control points as an SVG cubic path.</summary>
    public static string CubicPath(
        double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3)
        => $"M {CubicNumber(x0)},{CubicNumber(y0)} C {CubicNumber(x1)},{CubicNumber(y1)} {CubicNumber(x2)},{CubicNumber(y2)} {CubicNumber(x3)},{CubicNumber(y3)}";

    /// <summary>Formats the four control points returned by <see cref="LinkCurve.LinkCurvePoints"/>.</summary>
    /// <exception cref="ArgumentException"><paramref name="points"/> has fewer than four entries.</exception>
    public static string CubicPath(IReadOnlyList<(double X, double Y)> points)
    {
        if (points is null) throw new ArgumentNullException(nameof(points));
        if (points.Count < 4) throw new ArgumentException("A cubic path needs four control points.", nameof(points));
        return CubicPath(
            points[0].X, points[0].Y, points[1].X, points[1].Y,
            points[2].X, points[2].Y, points[3].X, points[3].Y);
    }

    /// <summary>
    /// Formats a sampled <see cref="LinkCurve"/> as an SVG polyline path: one <c>M</c> at the first sample
    /// and an <c>L</c> for every remaining sample. An empty or degenerate curve yields an empty path.
    /// </summary>
    public static string PolylinePath(LinkCurve? curve)
    {
        if (curve is null || curve.Count == 0 || curve.Length <= 0d)
        {
            return string.Empty;
        }

        var parts = new string[curve.Count];
        parts[0] = "M" + Number(curve.XAt(0)) + "," + Number(curve.YAt(0));
        for (var i = 1; i < curve.Count; i++)
        {
            parts[i] = "L" + Number(curve.XAt(i)) + "," + Number(curve.YAt(i));
        }

        return string.Concat(parts);
    }

    /// <summary>Samples a cubic curve and formats it as a polyline path.</summary>
    public static string PolylinePath(
        double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3,
        int sampleCount = LinkCurve.DefaultSampleCount)
        => PolylinePath(LinkCurve.FromCubic(x0, y0, x1, y1, x2, y2, x3, y3, sampleCount));
}
