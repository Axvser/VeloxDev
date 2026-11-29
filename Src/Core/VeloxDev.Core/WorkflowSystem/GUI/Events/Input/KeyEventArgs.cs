using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// What every routed key event carries: which key, on which component, from which view, and the handle that decides
/// what the framework and the rest of the route do with it.
/// </summary>
/// <remarks>
/// <para>
/// One instance travels the whole route, so every subscriber on it shares one <see cref="WorkflowEventHandle"/>.
/// The concrete subclasses are <see cref="KeyDownEventArgs"/> and <see cref="KeyUpEventArgs"/> — a down and an up
/// are two separate events, not two phases of one.
/// </para>
/// <para>
/// A key event's <see cref="PointerEventArgs.Target"/> is whatever the adapter decided the key applies to,
/// which for the Delete key is the component the pointer is on — a key has no position of its own.
/// </para>
/// </remarks>
/// <seealso cref="WorkflowInput"/>
public abstract class KeyEventArgs : EventArgs
{
    /// <summary>Creates the argument. Called by the concrete subclasses.</summary>
    /// <param name="key">The key, or <see cref="InputKey.Unknown"/> when this enum does not name it.</param>
    /// <param name="rawKeyCode">The platform's own key code; not comparable across adapters.</param>
    /// <param name="modifiers">The modifier keys held.</param>
    /// <param name="isRepeat">Whether the platform reports this as an auto-repeat.</param>
    /// <param name="source">The view that had the keyboard focus, or <see langword="null"/>.</param>
    /// <param name="target">The component the adapter applies this key to, or <see langword="null"/>.</param>
    /// <param name="handle">The handle for this action, shared with the whole route.</param>
    protected KeyEventArgs(
        InputKey key, int rawKeyCode, InputModifiers modifiers, bool isRepeat,
        object? source, IWorkflowComponent? target, WorkflowEventHandle handle)
    {
        Key = key;
        RawKeyCode = rawKeyCode;
        Modifiers = modifiers;
        IsRepeat = isRepeat;
        Source = source;
        Target = target;
        Handle = handle ?? throw new ArgumentNullException(nameof(handle));
    }

    /// <summary>Creates the reusable shape used by <see cref="KeyEventPool"/>.</summary>
    internal KeyEventArgs()
    {
        Handle = new WorkflowEventHandle();
    }

    /// <summary>The key, or <see cref="InputKey.Unknown"/> when <see cref="InputKey"/> does not name it.</summary>
    public InputKey Key { get; internal set; }

    /// <summary>
    /// The platform's own key code. Only meaningful together with <see cref="Key"/> being
    /// <see cref="InputKey.Unknown"/>, and only on the platform that produced it.
    /// </summary>
    public int RawKeyCode { get; internal set; }

    /// <summary>The modifier keys held while the event happened.</summary>
    public InputModifiers Modifiers { get; internal set; }

    /// <summary>Whether the platform reports this as an auto-repeat rather than a fresh press.</summary>
    /// <remarks>
    /// Best effort. An adapter passes <see langword="true"/> only where its platform actually distinguishes a
    /// repeat; where it cannot tell, it passes <see langword="false"/> for every press rather than guessing — so
    /// <see langword="false"/> means "not reported as a repeat", not "definitely a fresh press". Each adapter's own
    /// notes say which side of that line its platform is on, and <see cref="RawKeyCode"/> is there for a host that
    /// needs to tell repeats apart on its own.
    /// </remarks>
    public bool IsRepeat { get; internal set; }

    /// <summary>The view that had the keyboard focus when the key was handled.</summary>
    public object? Source { get; internal set; }

    /// <summary>The component the adapter applies this key to, or <see langword="null"/> when none applies.</summary>
    public IWorkflowComponent? Target { get; internal set; }

    /// <summary>
    /// The handle for this action. <see cref="WorkflowEventHandle.PreventDefault"/> suppresses the framework's own
    /// reaction — for a Delete key that means the link is not deleted — and
    /// <see cref="WorkflowEventHandle.StopPropagation"/> keeps the event from reaching the target's ancestors.
    /// </summary>
    public WorkflowEventHandle Handle { get; internal set; }

    /// <summary>
    /// Returns a detached copy of this event — a fresh handle with the same flags — for a subscriber that needs to
    /// keep it past the route.
    /// </summary>
    /// <remarks>
    /// An instance rented from <see cref="KeyEventPool"/> is reused by the next event, so a subscriber must either
    /// read it synchronously or retain this copy. The copy is never pooled. A subclass Core does not know degrades
    /// to the base fields; override this method to copy its own.
    /// </remarks>
    public virtual KeyEventArgs Snapshot()
    {
        var handle = new WorkflowEventHandle
        {
            PreventDefault = Handle.PreventDefault,
            StopPropagation = Handle.StopPropagation,
        };

        return this switch
        {
            KeyDownEventArgs => new KeyDownEventArgs(Key, RawKeyCode, Modifiers, IsRepeat, Source, Target, handle),
            KeyUpEventArgs => new KeyUpEventArgs(Key, RawKeyCode, Modifiers, IsRepeat, Source, Target, handle),
            _ => new KeyCapturedEventArgs(Key, RawKeyCode, Modifiers, IsRepeat, Source, Target, handle),
        };
    }

    // 池化实例的重置：字段就地写回，句柄的否决位清零。句柄本身属于这个参数实例（池里只创建一次）。
    internal void Reset(
        InputKey key, int rawKeyCode, InputModifiers modifiers, bool isRepeat,
        object? source, IWorkflowComponent? target)
    {
        Key = key;
        RawKeyCode = rawKeyCode;
        Modifiers = modifiers;
        IsRepeat = isRepeat;
        Source = source;
        Target = target;
        Handle.PreventDefault = false;
        Handle.StopPropagation = false;
    }
}

/// <summary>The shape a retained <see cref="KeyEventArgs.Snapshot"/> takes when the event's concrete type is unknown to Core.</summary>
internal sealed class KeyCapturedEventArgs(
    InputKey key, int rawKeyCode, InputModifiers modifiers, bool isRepeat,
    object? source, IWorkflowComponent? target, WorkflowEventHandle handle)
    : KeyEventArgs(key, rawKeyCode, modifiers, isRepeat, source, target, handle)
{
}
