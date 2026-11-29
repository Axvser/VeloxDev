using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Marks a key argument that came from <see cref="KeyEventPool"/> and is therefore reused by a later event.
/// </summary>
/// <remarks>
/// The marker is what lets <see cref="WorkflowInput.Route(KeyEventArgs)"/> return the instance to its pool once the
/// synchronous route ends. A subscriber must not keep an instance that carries it; call
/// <see cref="KeyEventArgs.Snapshot"/> for a copy that may be retained.
/// </remarks>
public interface IPooledKeyEventArgs
{
}

/// <summary>
/// Reuses key event arguments and their handles, so a key press over a surface stops allocating them.
/// </summary>
/// <remarks>
/// <para>
/// <b>Lifetime contract.</b> An instance returned by a <c>Rent…</c> method belongs to the pool. It stays valid only
/// until the next <c>Rent…</c> of the same kind on the same thread, or until
/// <see cref="WorkflowInput.Route(KeyEventArgs)"/> returns it — whichever comes first. A subscriber that needs the
/// values after the route must call <see cref="KeyEventArgs.Snapshot"/> and keep that; it is a detached,
/// never-pooled copy. Keeping the rented instance itself is a contract violation.
/// </para>
/// <para>
/// <b>Threading.</b> Each thread owns its pool. Rent and route on the same thread — the UI thread — which is where
/// adapters raise input anyway. Re-entrant routes are safe: an instance in flight has already left the pool, so a
/// nested <c>Rent…</c> takes a different one.
/// </para>
/// <para>
/// The handle flags are cleared when the instance is rented, not when it is returned, so an adapter can still read
/// the verdict from <see cref="KeyEventArgs.Handle"/> immediately after
/// <see cref="WorkflowInput.Route(KeyEventArgs)"/> returns.
/// </para>
/// </remarks>
/// <seealso cref="IPooledKeyEventArgs"/>
public static class KeyEventPool
{
    // 每条线程每种事件最多留这几个：同时在飞的正常只有一两具，留多了只是内存。
    private const int Capacity = 8;

    [ThreadStatic] private static Stack<KeyDownEventArgs>? s_down;
    [ThreadStatic] private static Stack<KeyUpEventArgs>? s_up;

    /// <summary>Rents a key-down argument, reset to the given state.</summary>
    public static KeyDownEventArgs RentKeyDown(
        InputKey key, int rawKeyCode, InputModifiers modifiers, bool isRepeat,
        object? source, IWorkflowComponent? target)
    {
        var stack = s_down ??= new Stack<KeyDownEventArgs>();
        var args = stack.Count > 0 ? stack.Pop() : new KeyDownEventArgs();
        args.Reset(key, rawKeyCode, modifiers, isRepeat, source, target);
        return args;
    }

    /// <summary>Rents a key-up argument, reset to the given state.</summary>
    public static KeyUpEventArgs RentKeyUp(
        InputKey key, int rawKeyCode, InputModifiers modifiers, bool isRepeat,
        object? source, IWorkflowComponent? target)
    {
        var stack = s_up ??= new Stack<KeyUpEventArgs>();
        var args = stack.Count > 0 ? stack.Pop() : new KeyUpEventArgs();
        args.Reset(key, rawKeyCode, modifiers, isRepeat, source, target);
        return args;
    }

    /// <summary>
    /// Returns a rented argument to its pool. <see cref="WorkflowInput.Route(KeyEventArgs)"/> calls this for every
    /// <see cref="IPooledKeyEventArgs"/>; call it directly only when an exception prevented the route.
    /// </summary>
    public static void Return(KeyEventArgs args)
    {
        switch (args)
        {
            case KeyDownEventArgs down: Push(s_down ??= new Stack<KeyDownEventArgs>(), down); break;
            case KeyUpEventArgs up: Push(s_up ??= new Stack<KeyUpEventArgs>(), up); break;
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
