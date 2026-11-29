using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Marks a pointer argument that came from <see cref="PointerEventPool"/> and is therefore reused by a later event.
/// </summary>
/// <remarks>
/// The marker is what lets <see cref="WorkflowInput.Route(PointerEventArgs)"/> return the instance to its pool once
/// the synchronous route ends. A subscriber must not keep an instance that carries it; call
/// <see cref="PointerEventArgs.Snapshot"/> for a copy that may be retained.
/// </remarks>
public interface IPooledPointerEventArgs
{
}

/// <summary>
/// Reuses pointer event arguments, their positions and their handles, so a pointer move over a surface stops
/// allocating them.
/// </summary>
/// <remarks>
/// <para>
/// <b>Lifetime contract.</b> An instance returned by a <c>Rent…</c> method belongs to the pool. It stays valid only
/// until the next <c>Rent…</c> of the same kind on the same thread, or until
/// <see cref="WorkflowInput.Route(PointerEventArgs)"/> returns it — whichever comes first. A subscriber that needs
/// the values after the route must call <see cref="PointerEventArgs.Snapshot"/> and keep that; it is a detached,
/// never-pooled copy. Keeping the rented instance itself is a contract violation: its position and handle will be
/// overwritten by the next event.
/// </para>
/// <para>
/// <b>Threading.</b> Each thread owns its pool. Rent and route on the same thread — the UI thread — which is where
/// adapters raise input anyway. Re-entrant routes are safe: an instance in flight has already left the pool, so a
/// nested <c>Rent…</c> takes a different one.
/// </para>
/// <para>
/// The handle flags are cleared when the instance is rented, not when it is returned, so an adapter can still read
/// the verdict from <see cref="PointerEventArgs.Handle"/> immediately after
/// <see cref="WorkflowInput.Route(PointerEventArgs)"/> returns — the same thing the non-pooled path allows.
/// </para>
/// </remarks>
/// <seealso cref="IPooledPointerEventArgs"/>
public static class PointerEventPool
{
    // 每条线程每种事件最多留这几个：正常情况下同时在飞的只有一两具，留多了只是内存。
    private const int Capacity = 8;

    [ThreadStatic] private static Stack<PointerMovedEventArgs>? s_moved;
    [ThreadStatic] private static Stack<PointerEnteredEventArgs>? s_entered;
    [ThreadStatic] private static Stack<PointerExitedEventArgs>? s_exited;
    [ThreadStatic] private static Stack<PointerPressedEventArgs>? s_pressed;
    [ThreadStatic] private static Stack<PointerReleasedEventArgs>? s_released;
    [ThreadStatic] private static Stack<PointerWheelEventArgs>? s_wheel;

    /// <summary>Rents a pointer-moved argument, reset to the given state.</summary>
    public static PointerMovedEventArgs RentMoved(
        double horizontal, double vertical, int layer,
        InputModifiers modifiers, object? source, IWorkflowComponent? target)
    {
        var stack = s_moved ??= new Stack<PointerMovedEventArgs>();
        var args = stack.Count > 0 ? stack.Pop() : new PointerMovedEventArgs();
        args.Reset(horizontal, vertical, layer, modifiers, source, target);
        return args;
    }

    /// <summary>Rents a pointer-entered argument, reset to the given state.</summary>
    public static PointerEnteredEventArgs RentEntered(
        double horizontal, double vertical, int layer,
        InputModifiers modifiers, object? source, IWorkflowComponent? target)
    {
        var stack = s_entered ??= new Stack<PointerEnteredEventArgs>();
        var args = stack.Count > 0 ? stack.Pop() : new PointerEnteredEventArgs();
        args.Reset(horizontal, vertical, layer, modifiers, source, target);
        return args;
    }

    /// <summary>Rents a pointer-exited argument, reset to the given state.</summary>
    public static PointerExitedEventArgs RentExited(
        double horizontal, double vertical, int layer,
        InputModifiers modifiers, object? source, IWorkflowComponent? target)
    {
        var stack = s_exited ??= new Stack<PointerExitedEventArgs>();
        var args = stack.Count > 0 ? stack.Pop() : new PointerExitedEventArgs();
        args.Reset(horizontal, vertical, layer, modifiers, source, target);
        return args;
    }

    /// <summary>Rents a pointer-pressed argument, reset to the given state.</summary>
    public static PointerPressedEventArgs RentPressed(
        double horizontal, double vertical, int layer,
        InputModifiers modifiers, object? source, IWorkflowComponent? target,
        MouseButton button, int clickCount)
    {
        var stack = s_pressed ??= new Stack<PointerPressedEventArgs>();
        var args = stack.Count > 0 ? stack.Pop() : new PointerPressedEventArgs();
        args.Reset(horizontal, vertical, layer, modifiers, source, target, button, clickCount);
        return args;
    }

    /// <summary>Rents a pointer-released argument, reset to the given state.</summary>
    public static PointerReleasedEventArgs RentReleased(
        double horizontal, double vertical, int layer,
        InputModifiers modifiers, object? source, IWorkflowComponent? target,
        MouseButton button, int clickCount)
    {
        var stack = s_released ??= new Stack<PointerReleasedEventArgs>();
        var args = stack.Count > 0 ? stack.Pop() : new PointerReleasedEventArgs();
        args.Reset(horizontal, vertical, layer, modifiers, source, target, button, clickCount);
        return args;
    }

    /// <summary>Rents a pointer-wheel argument, reset to the given state.</summary>
    public static PointerWheelEventArgs RentWheel(
        double horizontal, double vertical, int layer,
        InputModifiers modifiers, object? source, IWorkflowComponent? target,
        double deltaX, double deltaY)
    {
        var stack = s_wheel ??= new Stack<PointerWheelEventArgs>();
        var args = stack.Count > 0 ? stack.Pop() : new PointerWheelEventArgs();
        args.Reset(horizontal, vertical, layer, modifiers, source, target, deltaX, deltaY);
        return args;
    }

    /// <summary>
    /// Returns a rented argument to its pool. <see cref="WorkflowInput.Route(PointerEventArgs)"/> calls this for
    /// every <see cref="IPooledPointerEventArgs"/>; call it directly only when an exception prevented the route.
    /// </summary>
    public static void Return(PointerEventArgs args)
    {
        switch (args)
        {
            case PointerMovedEventArgs moved: Push(s_moved ??= new Stack<PointerMovedEventArgs>(), moved); break;
            case PointerEnteredEventArgs entered: Push(s_entered ??= new Stack<PointerEnteredEventArgs>(), entered); break;
            case PointerExitedEventArgs exited: Push(s_exited ??= new Stack<PointerExitedEventArgs>(), exited); break;
            case PointerPressedEventArgs pressed: Push(s_pressed ??= new Stack<PointerPressedEventArgs>(), pressed); break;
            case PointerReleasedEventArgs released: Push(s_released ??= new Stack<PointerReleasedEventArgs>(), released); break;
            case PointerWheelEventArgs wheel: Push(s_wheel ??= new Stack<PointerWheelEventArgs>(), wheel); break;
        }
    }

    private static void Push<T>(Stack<T> stack, T args)
    {
        if (stack.Count < Capacity)
        {
            stack.Push(args);
        }
    }
}
