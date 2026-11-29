using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// What every routed pointer event carries: where it happened, on which component, from which view, and the handle
/// that decides what the framework and the rest of the route do with it.
/// </summary>
/// <remarks>
/// <para>
/// A concrete subclass is raised per pointer action (<see cref="PointerEnteredEventArgs"/> and friends); the
/// adapter creates exactly one instance, and the same instance travels the whole route, so every subscriber sees
/// one <see cref="WorkflowEventHandle"/> for one action.
/// </para>
/// <para>
/// <see cref="Position"/> is in the surface's own coordinates, and its <see cref="Anchor.Layer"/> is the layer of
/// the view the input came from — the Z the route resolves against. A pointer has no layer of its own; adapters
/// pass <c>0</c> wherever a layerless position is required (the virtual-link endpoint takes the start endpoint's
/// layer instead).
/// </para>
/// </remarks>
/// <seealso cref="WorkflowInput"/>
public abstract class PointerEventArgs : EventArgs
{
    /// <summary>Creates the argument. Called by the concrete subclasses.</summary>
    /// <param name="position">Where the pointer is, layer included.</param>
    /// <param name="modifiers">The modifier keys held.</param>
    /// <param name="source">The view the input came from, or <see langword="null"/> when the platform has none.</param>
    /// <param name="target">The component the pointer is on, or <see langword="null"/> for empty canvas.</param>
    /// <param name="handle">The handle for this action, shared with the whole route.</param>
    protected PointerEventArgs(
        Anchor position, InputModifiers modifiers, object? source, IWorkflowComponent? target, WorkflowEventHandle handle)
    {
        Position = position ?? throw new ArgumentNullException(nameof(position));
        Modifiers = modifiers;
        Source = source;
        Target = target;
        Handle = handle ?? throw new ArgumentNullException(nameof(handle));
    }

    /// <summary>Creates the reusable shape used by <see cref="PointerEventPool"/>.</summary>
    internal PointerEventArgs()
    {
        Position = new Anchor();
        Handle = new WorkflowEventHandle();
    }

    /// <summary>Where the pointer is, in the surface's coordinates; its <see cref="Anchor.Layer"/> is the
    /// source view's layer.</summary>
    public Anchor Position { get; internal set; }

    /// <summary>The modifier keys held while the event happened.</summary>
    public InputModifiers Modifiers { get; internal set; }

    /// <summary>
    /// The view the input came from — the link view that caught the pointer, or the surface itself when the
    /// platform owns the hit region. This is what used to be the event's <c>sender</c>.
    /// </summary>
    public object? Source { get; internal set; }

    /// <summary>
    /// The component the adapter resolved the pointer onto, or <see langword="null"/> when it is over empty canvas.
    /// </summary>
    /// <remarks>
    /// The route hands this same value to every element it bubbles through — an ancestor sees the original target,
    /// not itself.
    /// </remarks>
    public IWorkflowComponent? Target { get; internal set; }

    /// <summary>
    /// The handle for this action. Set <see cref="WorkflowEventHandle.PreventDefault"/> to keep the framework's own
    /// reaction from happening, and <see cref="WorkflowEventHandle.StopPropagation"/> to keep the event from
    /// reaching the target's ancestors.
    /// </summary>
    public WorkflowEventHandle Handle { get; internal set; }

    /// <summary>
    /// Returns a detached copy of this event — a fresh position and a fresh handle with the same flags — for a
    /// subscriber that needs to keep it past the route.
    /// </summary>
    /// <remarks>
    /// An instance rented from <see cref="PointerEventPool"/> is reused by the next event, so a subscriber must
    /// either read it synchronously or retain this copy. The copy is never pooled. A subclass Core does not know
    /// degrades to the base fields; override this method to copy its own.
    /// </remarks>
    public virtual PointerEventArgs Snapshot()
    {
        var position = new Anchor(Position.Horizontal, Position.Vertical, Position.Layer);
        var handle = new WorkflowEventHandle
        {
            PreventDefault = Handle.PreventDefault,
            StopPropagation = Handle.StopPropagation,
        };

        return this switch
        {
            PointerPressedEventArgs pressed => new PointerPressedEventArgs(
                position, Modifiers, Source, Target, pressed.Button, pressed.ClickCount, handle),
            PointerReleasedEventArgs released => new PointerReleasedEventArgs(
                position, Modifiers, Source, Target, released.Button, released.ClickCount, handle),
            PointerWheelEventArgs wheel => new PointerWheelEventArgs(
                position, Modifiers, Source, Target, wheel.DeltaX, wheel.DeltaY, handle),
            PointerMovedEventArgs => new PointerMovedEventArgs(position, Modifiers, Source, Target, handle),
            PointerEnteredEventArgs => new PointerEnteredEventArgs(position, Modifiers, Source, Target, handle),
            PointerExitedEventArgs => new PointerExitedEventArgs(position, Modifiers, Source, Target, handle),
            _ => new PointerCapturedEventArgs(position, Modifiers, Source, Target, handle),
        };
    }

    // 池化实例的重置：位置就地写回池里那只 Anchor，句柄的否决位清零。句柄本身不复位到池外可见的状态，
    // 因为适配器（例如 Avalonia）会在 Route 返回后立刻读它。
    internal void ResetBase(
        double horizontal, double vertical, int layer,
        InputModifiers modifiers, object? source, IWorkflowComponent? target)
    {
        Position.SetPooledPosition(horizontal, vertical, layer);
        Modifiers = modifiers;
        Source = source;
        Target = target;
        Handle.PreventDefault = false;
        Handle.StopPropagation = false;
    }
}

/// <summary>The shape a retained <see cref="PointerEventArgs.Snapshot"/> takes when the event's concrete type is unknown to Core.</summary>
internal sealed class PointerCapturedEventArgs(
    Anchor position, InputModifiers modifiers, object? source, IWorkflowComponent? target, WorkflowEventHandle handle)
    : PointerEventArgs(position, modifiers, source, target, handle)
{
}
