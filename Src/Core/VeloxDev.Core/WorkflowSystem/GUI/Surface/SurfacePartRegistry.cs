using System;
using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// Holds the parts of one workflow surface by role, and moves their subscribers when a part is replaced.
/// </summary>
/// <remarks>
/// <para>
/// The registry does not subscribe to anything itself. It is the single place that knows <b>which part is current</b>,
/// so a surface can re-resolve its parts on every pass without leaking or duplicating the handlers a part owns:
/// <see cref="Set"/> compares by reference and reports the change once, and <see cref="SurfacePartBinding{T}"/>
/// turns that report into "detach the old, attach the new".
/// </para>
/// <para>
/// Not thread-safe by design. A surface resolves and updates its parts on its host's UI thread; the registry adds no
/// lock that the callers would have to reason about.
/// </para>
/// <para>
/// Registering the same reference twice is a no-op, so a resolution pass that finds the same controls costs one
/// comparison per part and touches no subscription.
/// </para>
/// </remarks>
public sealed class SurfacePartRegistry
{
    private readonly Dictionary<WorkflowSurfacePart, object> parts = [];
    private readonly Dictionary<WorkflowSurfacePart, List<Action<object?, object?>>> handlers = [];

    /// <summary>Gets the current part for <paramref name="part"/>, or <see langword="null"/> when it is not resolved.</summary>
    /// <param name="part">The role to read.</param>
    public object? Get(WorkflowSurfacePart part)
        => parts.TryGetValue(part, out var value) ? value : null;

    /// <summary>Gets the current part for <paramref name="part"/> as <typeparamref name="T"/>, or <see langword="null"/>.</summary>
    /// <typeparam name="T">The part type the surface resolved.</typeparam>
    /// <param name="part">The role to read.</param>
    public T? Get<T>(WorkflowSurfacePart part) where T : class
        => Get(part) as T;

    /// <summary>Reads the current part when it is present and of type <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The part type the surface resolved.</typeparam>
    /// <param name="part">The role to read.</param>
    /// <param name="value">The current part, or <see langword="null"/>.</param>
    /// <returns>Whether a part of type <typeparamref name="T"/> is registered.</returns>
    public bool TryGet<T>(WorkflowSurfacePart part, out T? value) where T : class
    {
        value = Get(part) as T;
        return value is not null;
    }

    /// <summary>
    /// Replaces the part for <paramref name="part"/> and notifies its subscribers when the reference changed.
    /// </summary>
    /// <param name="part">The role being resolved.</param>
    /// <param name="value">The resolved part; <see langword="null"/> clears the role.</param>
    /// <returns>The part that was registered before this call, or <see langword="null"/>.</returns>
    /// <remarks>
    /// The same reference is not a change and produces no notification. Subscribers receive the old and the new value
    /// and are responsible for detaching the old before attaching the new — <see cref="SurfacePartBinding{T}"/> does
    /// that in that order.
    /// </remarks>
    public object? Set(WorkflowSurfacePart part, object? value)
    {
        parts.TryGetValue(part, out var previous);
        if (ReferenceEquals(previous, value))
        {
            return previous;
        }

        if (value is null)
        {
            parts.Remove(part);
        }
        else
        {
            parts[part] = value;
        }

        Notify(part, previous, value);
        return previous;
    }

    /// <summary>Clears every registered part, notifying each role once; calling it again does nothing.</summary>
    public void Clear()
    {
        if (parts.Count == 0)
        {
            return;
        }

        // Set 会改字典，先快照。
        var registered = new WorkflowSurfacePart[parts.Count];
        parts.Keys.CopyTo(registered, 0);
        foreach (var part in registered)
        {
            Set(part, null);
        }
    }

    /// <summary>Subscribes to changes of one role.</summary>
    /// <param name="part">The role to watch.</param>
    /// <param name="handler">Receives the previous and the new part; called with <see langword="null"/> as the new value on a clear.</param>
    /// <returns>A subscription that stops the notifications when disposed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <see langword="null"/>.</exception>
    public IDisposable OnChanged(WorkflowSurfacePart part, Action<object?, object?> handler)
    {
        if (handler is null) throw new ArgumentNullException(nameof(handler));

        if (!handlers.TryGetValue(part, out var list))
        {
            list = [];
            handlers[part] = list;
        }

        list.Add(handler);
        return new Subscription(() => list.Remove(handler));
    }

    private void Notify(WorkflowSurfacePart part, object? previous, object? current)
    {
        if (!handlers.TryGetValue(part, out var list) || list.Count == 0)
        {
            return;
        }

        if (list.Count == 1)
        {
            list[0](previous, current);
            return;
        }

        // 订阅者可能在回调里退订：遍历快照。
        var snapshot = list.ToArray();
        foreach (var handler in snapshot)
        {
            handler(previous, current);
        }
    }

    private sealed class Subscription : IDisposable
    {
        private Action? release;

        public Subscription(Action release) => this.release = release;

        public void Dispose()
        {
            var action = release;
            release = null;
            action?.Invoke();
        }
    }
}
