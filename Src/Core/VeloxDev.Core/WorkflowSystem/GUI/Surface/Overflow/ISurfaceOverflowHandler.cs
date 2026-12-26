using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>Custom handler for one overflow signal; receives the context and the core objects it may use.</summary>
public interface ISurfaceOverflowHandler
{
    /// <summary>Handles <paramref name="context"/> against <paramref name="target"/>.</summary>
    /// <param name="context">The overflow signal to handle.</param>
    /// <param name="target">The core objects the handler may use.</param>
    /// <returns>What the handler changed.</returns>
    SurfaceOverflowResult Handle(SurfaceOverflowContext context, SurfaceOverflowTarget target);
}
