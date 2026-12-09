using System;
using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// Binds one part role to its attach and detach callbacks, so the subscriptions a part owns follow the registry.
/// </summary>
/// <typeparam name="T">The part type the surface resolved.</typeparam>
/// <remarks>
/// <para>
/// The binding attaches whatever is already registered when it is created, then keeps <b>at most one</b> part
/// attached: a replacement detaches the old value before attaching the new one, and <see cref="Dispose"/> detaches the
/// current value and stops listening. That is the invariant a surface restart needs — the set of live subscriptions
/// equals the set of resolved parts, whatever order resolution and binding happen in.
/// </para>
/// <para>
/// Must be used on the host's UI thread, like the registry it belongs to.
/// </para>
/// </remarks>
public sealed class SurfacePartBinding<T> : IDisposable where T : class
{
    private readonly SurfacePartRegistry registry;
    private readonly WorkflowSurfacePart part;
    private readonly Action<T> attach;
    private readonly Action<T> detach;
    private IDisposable? subscription;
    private T? current;

    /// <summary>Creates a binding for one role and attaches the part already registered for it, if any.</summary>
    /// <param name="registry">The surface's registry.</param>
    /// <param name="part">The role this binding owns.</param>
    /// <param name="attach">Subscribes to one resolved part.</param>
    /// <param name="detach">Unsubscribes from one resolved part; always the value this binding attached.</param>
    /// <exception cref="ArgumentNullException">Any argument is <see langword="null"/>.</exception>
    public SurfacePartBinding(
        SurfacePartRegistry registry, WorkflowSurfacePart part, Action<T> attach, Action<T> detach)
    {
        this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
        this.part = part;
        this.attach = attach ?? throw new ArgumentNullException(nameof(attach));
        this.detach = detach ?? throw new ArgumentNullException(nameof(detach));

        subscription = registry.OnChanged(part, OnChanged);
        AttachCurrent(registry.Get<T>(part));
    }

    /// <summary>Gets the part this binding currently holds, or <see langword="null"/>.</summary>
    public T? Current => current;

    /// <inheritdoc />
    public void Dispose()
    {
        subscription?.Dispose();
        subscription = null;
        DetachCurrent();
    }

    private void OnChanged(object? oldValue, object? newValue)
    {
        // 以本绑定实际接上的值为准：注册表视角的 oldValue 可能早于绑定创建。
        if (ReferenceEquals(current, newValue))
        {
            return;
        }

        DetachCurrent();
        AttachCurrent(newValue as T);
    }

    private void AttachCurrent(T? value)
    {
        if (value is null)
        {
            return;
        }

        current = value;
        attach(value);
    }

    private void DetachCurrent()
    {
        if (current is null)
        {
            return;
        }

        var value = current;
        current = null;
        detach(value);
    }
}
