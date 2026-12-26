using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection.Test;

internal sealed class StubDetector : ISurfaceOverflowRegionDetector
{
    public SurfaceOverflowRegion Detect(SurfaceOverflowContext context, SurfaceOverflowTarget target)
        => SurfaceOverflowRegion.None;
}
