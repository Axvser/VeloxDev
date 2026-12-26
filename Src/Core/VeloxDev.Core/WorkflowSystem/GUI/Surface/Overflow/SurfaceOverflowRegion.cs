using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>Signed overflow-region drive returned by an <see cref="ISurfaceOverflowRegionDetector"/>.</summary>
public readonly struct SurfaceOverflowRegion
{
    /// <summary>Creates a drive result.</summary>
    /// <param name="horizontalDrive">Signed horizontal drive in <c>[-1, 1]</c>; positive scrolls right.</param>
    /// <param name="verticalDrive">Signed vertical drive in <c>[-1, 1]</c>; positive scrolls down.</param>
    public SurfaceOverflowRegion(double horizontalDrive, double verticalDrive)
    {
        HorizontalDrive = IsFinite(horizontalDrive) ? Math.Max(-1d, Math.Min(1d, horizontalDrive)) : 0d;
        VerticalDrive = IsFinite(verticalDrive) ? Math.Max(-1d, Math.Min(1d, verticalDrive)) : 0d;
    }

    /// <summary>Signed horizontal drive: positive scrolls right, negative scrolls left.</summary>
    public double HorizontalDrive { get; }

    /// <summary>Signed vertical drive: positive scrolls down, negative scrolls up.</summary>
    public double VerticalDrive { get; }

    /// <summary>Whether neither axis is driven.</summary>
    public bool IsEmpty => HorizontalDrive == 0d && VerticalDrive == 0d;

    /// <summary>The no-drive result.</summary>
    public static SurfaceOverflowRegion None => new(0d, 0d);

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
