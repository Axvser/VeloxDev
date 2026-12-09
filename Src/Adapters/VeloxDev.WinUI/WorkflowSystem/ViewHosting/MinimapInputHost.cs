using Microsoft.UI.Xaml.Input;
using System;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.WorkflowSystem.ViewHosting;


/// <summary>
/// Reports the WinUI pointer state to the minimap pipeline. The overlay sets <see cref="PointerPosition"/>,
/// <see cref="IsPressed"/> and <see cref="CurrentPointer"/> from its pointer handlers; capture goes back to
/// the overlay, which is the element the platform captures.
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
    public bool IsCaptured => owner?.PointerCaptures is { Count: > 0 };

    /// <inheritdoc />
    public WorkflowBounds ClampRect { get; set; }

    // 按下时由覆盖层写入，捕获点必须是同一枚指针。
    internal Pointer? CurrentPointer { get; set; }

    /// <inheritdoc />
    public bool Capture()
    {
        if (owner is null || CurrentPointer is null)
        {
            return false;
        }

        return owner.CapturePointer(CurrentPointer);
    }

    /// <inheritdoc />
    public void Release()
    {
        owner?.ReleasePointerCaptures();
        CurrentPointer = null;
    }
}
