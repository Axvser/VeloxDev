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

    private const string NumberFormat = "0.####";
    private const string CubicFormat = "F1";

    // 每次格式化都要拼一串数字；整条路径只分配最终字符串，字符缓冲按线程复用。
    [ThreadStatic] private static char[]? formatBuffer;

    /// <summary>Formats a number with up to four decimals and no trailing zeros (the polyline precision).</summary>
    public static string Number(double value)
    {
        char[]? buffer = formatBuffer;
        var length = 0;
        AppendNumber(ref buffer, ref length, value, NumberFormat);
        formatBuffer = buffer;
        return new string(buffer!, 0, length);
    }

    /// <summary>Formats a number with one decimal (the cubic path precision).</summary>
    public static string CubicNumber(double value)
    {
        char[]? buffer = formatBuffer;
        var length = 0;
        AppendNumber(ref buffer, ref length, value, CubicFormat);
        formatBuffer = buffer;
        return new string(buffer!, 0, length);
    }

    /// <summary>Formats four cubic control points as an SVG cubic path.</summary>
    public static string CubicPath(
        double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3)
    {
        char[]? buffer = formatBuffer;
        var length = 0;
        AppendLiteral(ref buffer, ref length, "M ");
        AppendNumber(ref buffer, ref length, x0, CubicFormat);
        AppendChar(ref buffer, ref length, ',');
        AppendNumber(ref buffer, ref length, y0, CubicFormat);
        AppendLiteral(ref buffer, ref length, " C ");
        AppendNumber(ref buffer, ref length, x1, CubicFormat);
        AppendChar(ref buffer, ref length, ',');
        AppendNumber(ref buffer, ref length, y1, CubicFormat);
        AppendChar(ref buffer, ref length, ' ');
        AppendNumber(ref buffer, ref length, x2, CubicFormat);
        AppendChar(ref buffer, ref length, ',');
        AppendNumber(ref buffer, ref length, y2, CubicFormat);
        AppendChar(ref buffer, ref length, ' ');
        AppendNumber(ref buffer, ref length, x3, CubicFormat);
        AppendChar(ref buffer, ref length, ',');
        AppendNumber(ref buffer, ref length, y3, CubicFormat);
        formatBuffer = buffer;
        return new string(buffer!, 0, length);
    }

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

        char[]? buffer = formatBuffer;
        var length = 0;
        AppendChar(ref buffer, ref length, 'M');
        AppendNumber(ref buffer, ref length, curve.XAt(0), NumberFormat);
        AppendChar(ref buffer, ref length, ',');
        AppendNumber(ref buffer, ref length, curve.YAt(0), NumberFormat);
        for (var i = 1; i < curve.Count; i++)
        {
            AppendChar(ref buffer, ref length, 'L');
            AppendNumber(ref buffer, ref length, curve.XAt(i), NumberFormat);
            AppendChar(ref buffer, ref length, ',');
            AppendNumber(ref buffer, ref length, curve.YAt(i), NumberFormat);
        }

        formatBuffer = buffer;
        return new string(buffer!, 0, length);
    }

    /// <summary>Samples a cubic curve and formats it as a polyline path.</summary>
    public static string PolylinePath(
        double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3,
        int sampleCount = LinkCurve.DefaultSampleCount)
    {
        if (sampleCount < 2) sampleCount = LinkCurve.DefaultSampleCount;

        char[]? buffer = formatBuffer;
        var length = 0;
        var curveLength = 0d;
        var previousX = 0d;
        var previousY = 0d;
        var denominator = sampleCount - 1;
        for (var i = 0; i < sampleCount; i++)
        {
            var t = (double)i / denominator;
            var u = 1 - t;
            var a = u * u * u;
            var b = 3 * u * u * t;
            var c = 3 * u * t * t;
            var d = t * t * t;
            var x = (a * x0) + (b * x1) + (c * x2) + (d * x3);
            var y = (a * y0) + (b * y1) + (c * y2) + (d * y3);

            if (i == 0)
            {
                AppendChar(ref buffer, ref length, 'M');
            }
            else
            {
                var dx = x - previousX;
                var dy = y - previousY;
                curveLength += Math.Sqrt((dx * dx) + (dy * dy));
                AppendChar(ref buffer, ref length, 'L');
            }

            AppendNumber(ref buffer, ref length, x, NumberFormat);
            AppendChar(ref buffer, ref length, ',');
            AppendNumber(ref buffer, ref length, y, NumberFormat);
            previousX = x;
            previousY = y;
        }

        formatBuffer = buffer;
        return curveLength <= 0d ? string.Empty : new string(buffer!, 0, length);
    }

    private static void AppendChar(ref char[]? buffer, ref int length, char value)
    {
        EnsureCapacity(ref buffer, length + 1);
        buffer![length++] = value;
    }

    private static void AppendLiteral(ref char[]? buffer, ref int length, string value)
    {
        EnsureCapacity(ref buffer, length + value.Length);
        value.CopyTo(0, buffer!, length, value.Length);
        length += value.Length;
    }

    private static void AppendNumber(ref char[]? buffer, ref int length, double value, string format)
    {
#if NETCOREAPP3_0_OR_GREATER
        while (true)
        {
            EnsureCapacity(ref buffer, length + 64);
            if (value.TryFormat(buffer.AsSpan(length), out var written, format, CultureInfo.InvariantCulture))
            {
                length += written;
                return;
            }

            EnsureCapacity(ref buffer, buffer!.Length * 2);
        }
#else
        var text = value.ToString(format, CultureInfo.InvariantCulture);
        EnsureCapacity(ref buffer, length + text.Length);
        text.CopyTo(0, buffer!, length, text.Length);
        length += text.Length;
#endif
    }

    private static void EnsureCapacity(ref char[]? buffer, int required)
    {
        if (buffer is not null && buffer.Length >= required)
        {
            return;
        }

        var next = new char[Math.Max(required, buffer is null ? 1024 : buffer.Length * 2)];
        if (buffer is not null)
        {
            Array.Copy(buffer, next, buffer.Length);
        }

        buffer = next;
    }
}
