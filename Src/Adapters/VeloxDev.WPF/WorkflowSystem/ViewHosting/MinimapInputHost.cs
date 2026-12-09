using System;
using System.Windows.Controls;
using System.Windows.Media;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.WorkflowSystem.ViewHosting;


/// <summary>
/// Reports the WPF pointer state to the minimap pipeline. The overlay sets <see cref="PointerPosition"/> and
/// <see cref="IsPressed"/> from its mouse handlers; the capture calls go back to the overlay.
/// </summary>
public sealed class MinimapInputHost : IMinimapInputHost
{
    private readonly WorkflowMinimapOverlay? owner;

    /// <summary>Creates a detached host for tests and custom surfaces.</summary>
    public MinimapInputHost()
    {
    }

    internal MinimapInputHost(WorkflowMinimapOverlay owner)
        => this.owner = owner ?? throw new ArgumentNullException(nameof(owner));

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
        IsCaptured = owner?.CaptureMouse() ?? true;
        return IsCaptured;
    }

    /// <inheritdoc />
    public void Release()
    {
        owner?.ReleaseMouseCapture();
        IsCaptured = false;
    }
}
