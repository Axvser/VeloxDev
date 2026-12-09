using System;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.WorkflowSystem.ViewHosting;


/// <summary>
/// Reports the MAUI pointer state to the minimap pipeline. The overlay's gesture and native pointer
/// handlers set <see cref="PointerPosition"/> and <see cref="IsPressed"/>; capture bookkeeping stays
/// here because MAUI-driven drags are kept alive by the platform gesture pipeline, not by this host.
/// </summary>
public sealed class MinimapInputHost : IMinimapInputHost
{
    /// <inheritdoc />
    public (double X, double Y) PointerPosition { get; set; }

    /// <inheritdoc />
    public bool IsPressed { get; set; }

    /// <inheritdoc />
    public bool IsCaptured { get; private set; }

    /// <inheritdoc />
    public WorkflowBounds ClampRect { get; set; }

    /// <inheritdoc />
    public bool Capture()
    {
        IsCaptured = true;
        return true;
    }

    /// <inheritdoc />
    public void Release() => IsCaptured = false;
}
