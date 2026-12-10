using System;

namespace VeloxDev.WorkflowSystem.Input;


/// <summary>The shape a retained <see cref="KeyEventArgs.Snapshot"/> takes when the event's concrete type is unknown to Core.</summary>
internal sealed class KeyCapturedEventArgs(
    InputKey key, int rawKeyCode, InputModifiers modifiers, bool isRepeat,
    object? source, IWorkflowComponent? target, WorkflowEventHandle handle)
    : KeyEventArgs(key, rawKeyCode, modifiers, isRepeat, source, target, handle)
{
}
