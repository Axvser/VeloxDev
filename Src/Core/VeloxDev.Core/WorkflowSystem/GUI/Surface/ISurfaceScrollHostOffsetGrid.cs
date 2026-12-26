namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Optional companion capability for an <see cref="ISurfaceScrollHost"/> that wants to override the overflow
/// pipeline's default one-unit offset grid (for example a scroller that only lands on whole units, or a host that
/// opts out with a zero step). The overflow pipeline snaps its target offset to this grid before reading
/// reachability and applying it, so the returned viewport delta is exactly the offset the host can display;
/// callers that follow the viewport do not accumulate sub-pixel rounding jitter.
/// </summary>
public interface ISurfaceScrollHostOffsetGrid
{
    /// <summary>The horizontal offset step; zero or negative opts out of snapping (continuous offsets).</summary>
    double HorizontalOffsetStep { get; }

    /// <summary>The vertical offset step; zero or negative opts out of snapping (continuous offsets).</summary>
    double VerticalOffsetStep { get; }
}
