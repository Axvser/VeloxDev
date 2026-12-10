using System;
using System.Threading;
using System.Threading.Tasks;

using VeloxDev.WorkflowSystem.Input;
namespace VeloxDev.WorkflowSystem;


/// <summary>Graph-scoped routed input subscription shared by every component helper.</summary>
public interface IInputScopeHandler
{
    /// <summary>Called when the pointer enters the component.</summary>
    void PointerEntered(IWorkflowComponent component, PointerEnteredEventArgs args);

    /// <summary>Called when the pointer leaves the component.</summary>
    void PointerExited(IWorkflowComponent component, PointerExitedEventArgs args);

    /// <summary>Called while the pointer moves over the component.</summary>
    void PointerMoved(IWorkflowComponent component, PointerMovedEventArgs args);

    /// <summary>Called when a pointer button goes down over the component.</summary>
    void PointerPressed(IWorkflowComponent component, PointerPressedEventArgs args);

    /// <summary>Called when a pointer button comes up over the component.</summary>
    void PointerReleased(IWorkflowComponent component, PointerReleasedEventArgs args);

    /// <summary>Called when the wheel turns over the component.</summary>
    void PointerWheelChanged(IWorkflowComponent component, PointerWheelEventArgs args);

    /// <summary>Called when a key goes down while the component is the target.</summary>
    void KeyDown(IWorkflowComponent component, KeyDownEventArgs args);

    /// <summary>Called when a key comes up while the component is the target.</summary>
    void KeyUp(IWorkflowComponent component, KeyUpEventArgs args);
}
