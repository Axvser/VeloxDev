using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.WorkflowSystem.ViewHosting;


/// <summary>
/// Reports the Avalonia pointer state to the minimap pipeline. The overlay sets <see cref="PointerPosition"/> and
/// <see cref="IsPressed"/> from its pointer handlers and tracks the active <see cref="IPointer"/> for capture.
/// </summary>
public sealed class MinimapInputHost : IMinimapInputHost
{
    private readonly WorkflowMinimapOverlay? owner;
    private IPointer? pointer;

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

    // 捕获按 IPointer 逐实例：同一浮层上多指针都能各自拖拽，释放时也只放掉自己那一只。
    internal void TrackPointer(IPointer? value) => pointer = value;

    /// <inheritdoc />
    public bool Capture()
    {
        if (owner is null)
        {
            // 无浮层的测试/自定义表面没有平台指针可捕获，与 WPF/Jalium 的宿主一样视为捕获成功。
            IsCaptured = true;
            return true;
        }

        if (pointer is null)
        {
            IsCaptured = false;
            return false;
        }

        // Avalonia 的 IPointer.Capture 不返回成败；失败时平台会发 PointerCaptureLost，覆盖层据此收尾。
        pointer.Capture(owner);
        IsCaptured = true;
        return true;
    }

    /// <inheritdoc />
    public void Release()
    {
        pointer?.Capture(null);
        IsCaptured = false;
    }
}
