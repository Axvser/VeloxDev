using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Test.WorkflowSystem;

internal sealed class DelegateHandler : ISurfaceOverflowHandler
{
    private readonly Func<SurfaceOverflowContext, SurfaceOverflowTarget, SurfaceOverflowResult> _handle;
    public DelegateHandler(Func<SurfaceOverflowContext, SurfaceOverflowTarget, SurfaceOverflowResult> handle) => _handle = handle;
    public SurfaceOverflowResult Handle(SurfaceOverflowContext context, SurfaceOverflowTarget target) => _handle(context, target);
}
