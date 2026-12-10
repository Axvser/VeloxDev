using System;

namespace VeloxDev.WorkflowSystem.Input;


/// <summary>The shape a retained <see cref="PointerEventArgs.Snapshot"/> takes when the event's concrete type is unknown to Core.</summary>
internal sealed class PointerCapturedEventArgs(
    Anchor position, InputModifiers modifiers, object? source, IWorkflowComponent? target, WorkflowEventHandle handle)
    : PointerEventArgs(position, modifiers, source, target, handle)
{
}
