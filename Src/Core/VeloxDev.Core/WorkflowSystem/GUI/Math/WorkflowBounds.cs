using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// Axis-aligned bounds over workflow content in canvas-local space — the union/empty semantics every
/// minimap previously carried as its own private <c>BoundsRect</c> struct (WPF/WinUI/Avalonia/MAUI).
/// Coordinates live in canvas-local space (node anchors + sizes); the minimap fits these into its draw area.
/// </summary>
public readonly struct WorkflowBounds
{
    /// <summary>The left edge of the bounds in canvas-local space.</summary>
    public double Left { get; init; }
    /// <summary>The top edge of the bounds in canvas-local space.</summary>
    public double Top { get; init; }
    /// <summary>The width of the bounds.</summary>
    public double Width { get; init; }
    /// <summary>The height of the bounds.</summary>
    public double Height { get; init; }

    /// <summary>The right edge, <see cref="Left"/> plus <see cref="Width"/>.</summary>
    public readonly double Right => Left + Width;
    /// <summary>The bottom edge, <see cref="Top"/> plus <see cref="Height"/>.</summary>
    public readonly double Bottom => Top + Height;
    /// <summary>Whether the bounds have no area.</summary>
    public readonly bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>Creates bounds from a node rectangle at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public static WorkflowBounds FromNode(double x, double y, double w, double h)
        => new() { Left = x, Top = y, Width = w, Height = h };

    /// <summary>Returns the union of every rectangle in <paramref name="rects"/>.</summary>
    public static WorkflowBounds FromNodes(IEnumerable<(double X, double Y, double W, double H)> rects)
    {
        var bounds = default(WorkflowBounds);
        var first = true;
        foreach (var (x, y, w, h) in rects)
        {
            var nr = FromNode(x, y, w, h);
            bounds = first ? nr : Union(bounds, nr);
            first = false;
        }
        return bounds;
    }

    /// <summary>Returns the minimal bounds covering both <paramref name="a"/> and <paramref name="b"/>.</summary>
    public static WorkflowBounds Union(WorkflowBounds a, WorkflowBounds b)
    {
        if (a.IsEmpty) return b;
        if (b.IsEmpty) return a;
        var l = Math.Min(a.Left, b.Left);
        var t = Math.Min(a.Top, b.Top);
        var r = Math.Max(a.Right, b.Right);
        var btm = Math.Max(a.Bottom, b.Bottom);
        return new WorkflowBounds { Left = l, Top = t, Width = r - l, Height = btm - t };
    }
}
