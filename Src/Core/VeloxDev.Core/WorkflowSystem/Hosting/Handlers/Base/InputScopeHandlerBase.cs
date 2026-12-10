using System;
using System.Threading;
using System.Threading.Tasks;

using VeloxDev.WorkflowSystem.Input;
namespace VeloxDev.WorkflowSystem;


/// <summary>Base input handler that ignores every input event.</summary>
public abstract class InputScopeHandlerBase : IInputScopeHandler
{
    /// <inheritdoc />
    public virtual void PointerEntered(IWorkflowComponent component, PointerEnteredEventArgs args) { }

    /// <inheritdoc />
    public virtual void PointerExited(IWorkflowComponent component, PointerExitedEventArgs args) { }

    /// <inheritdoc />
    public virtual void PointerMoved(IWorkflowComponent component, PointerMovedEventArgs args) { }

    /// <inheritdoc />
    public virtual void PointerPressed(IWorkflowComponent component, PointerPressedEventArgs args) { }

    /// <inheritdoc />
    public virtual void PointerReleased(IWorkflowComponent component, PointerReleasedEventArgs args) { }

    /// <inheritdoc />
    public virtual void PointerWheelChanged(IWorkflowComponent component, PointerWheelEventArgs args) { }

    /// <inheritdoc />
    public virtual void KeyDown(IWorkflowComponent component, KeyDownEventArgs args) { }

    /// <inheritdoc />
    public virtual void KeyUp(IWorkflowComponent component, KeyUpEventArgs args) { }
}
