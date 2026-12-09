using System;
using System.Threading;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// Per-component graph-host binding. The latest host wins; an earlier asynchronous bind can check
/// <see cref="IsCurrent"/> and discard itself. The concrete type stays behind the interfaces.
/// </summary>
public sealed class GraphBinding : IGraphBinding, IGraphBindingControl
{
    private int generation;
    private int phase;
    private IGraphServiceHost? host;

    /// <inheritdoc />
    public event EventHandler<GraphBindingChangedEventArgs>? Changed;

    /// <inheritdoc />
    public IGraphServiceHost? Host => Volatile.Read(ref host);

    /// <inheritdoc />
    public int Generation => Volatile.Read(ref generation);

    /// <inheritdoc />
    public GraphBindingPhase Phase => (GraphBindingPhase)Volatile.Read(ref phase);

    /// <inheritdoc />
    public bool IsCurrent(int value) => value == Volatile.Read(ref generation);

    /// <inheritdoc />
    public void SetGraphHost(IGraphServiceHost? value)
    {
        var next = Interlocked.Increment(ref generation);
        Volatile.Write(ref host, value);
        Volatile.Write(ref phase, value is null
            ? (Phase == GraphBindingPhase.Bound ? (int)GraphBindingPhase.Detached : (int)GraphBindingPhase.Unbound)
            : (int)GraphBindingPhase.Bound);

        var handler = Changed;
        if (handler is null) return;

        try
        {
            handler(this, new GraphBindingChangedEventArgs(value, next));
        }
        catch
        {
            // A binding listener must never take down the property setter.
        }
    }

    /// <inheritdoc />
    public void Detach() => SetGraphHost(null);
}
