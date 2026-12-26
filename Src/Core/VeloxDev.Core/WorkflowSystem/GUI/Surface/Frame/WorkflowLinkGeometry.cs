using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// One link's geometry in a <see cref="WorkflowSurfaceFrame"/>: control points plus the final SVG path
/// strings for both the cubic (marked views) and sampled polyline (full-body views) forms.
/// </summary>
public sealed class WorkflowLinkGeometry
{
    /// <summary>Stable link id (<c>data-veloxdev-link-id</c>).</summary>
    public string LinkId { get; init; } = string.Empty;

    /// <summary>Start point x.</summary>
    public double X0 { get; init; }

    /// <summary>Start point y.</summary>
    public double Y0 { get; init; }

    /// <summary>First control point x.</summary>
    public double X1 { get; init; }

    /// <summary>First control point y.</summary>
    public double Y1 { get; init; }

    /// <summary>Second control point x.</summary>
    public double X2 { get; init; }

    /// <summary>Second control point y.</summary>
    public double Y2 { get; init; }

    /// <summary>End point x.</summary>
    public double X3 { get; init; }

    /// <summary>End point y.</summary>
    public double Y3 { get; init; }

    /// <summary>Final cubic SVG path (<c>M ... C ...</c>).</summary>
    public string CubicPath { get; init; } = string.Empty;

    /// <summary>Final sampled polyline SVG path (<c>M ... L ...</c>).</summary>
    public string PolylinePath { get; init; } = string.Empty;
}
