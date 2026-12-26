using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Decides whether an element has entered an overflow detection region and returns a signed drive for each axis.
/// The pipeline smooths this drive and turns it into scroll movement; canvas expansion still follows the existing
/// proportional cover policy.
/// </summary>
public interface ISurfaceOverflowRegionDetector
{
    /// <summary>Detects the overflow-region drive for <paramref name="context"/> against <paramref name="target"/>.</summary>
    /// <param name="context">The overflow signal carrying the expected element viewport.</param>
    /// <param name="target">The core surface objects.</param>
    /// <returns>Signed drives in <c>[-1, 1]</c> per axis; <see cref="SurfaceOverflowRegion.None"/> when outside all regions.</returns>
    SurfaceOverflowRegion Detect(SurfaceOverflowContext context, SurfaceOverflowTarget target);
}
