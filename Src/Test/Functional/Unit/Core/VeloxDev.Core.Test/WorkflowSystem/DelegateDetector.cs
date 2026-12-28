using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Test.WorkflowSystem;

internal sealed class DelegateDetector : ISurfaceOverflowRegionDetector
{
    private readonly Func<SurfaceOverflowContext, SurfaceOverflowTarget, SurfaceOverflowRegion> _detect;
    public DelegateDetector(Func<SurfaceOverflowContext, SurfaceOverflowTarget, SurfaceOverflowRegion> detect) => _detect = detect;
    public SurfaceOverflowContext? LastContext { get; private set; }
    public SurfaceOverflowTarget LastTarget { get; private set; }
    public SurfaceOverflowRegion Detect(SurfaceOverflowContext context, SurfaceOverflowTarget target)
    {
        LastContext = context;
        LastTarget = target;
        return _detect(context, target);
    }
}
