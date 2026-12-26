using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection.Test;

internal sealed class StubHandler : ISurfaceOverflowHandler
{
    public SurfaceOverflowResult Handle(SurfaceOverflowContext context, SurfaceOverflowTarget target)
        => SurfaceOverflowResult.None;
}
