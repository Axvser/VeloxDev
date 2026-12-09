using System;
using System.Threading;

namespace VeloxDev.WorkflowSystem;

/// <summary>The binding phase of one workflow component.</summary>
public enum GraphBindingPhase
{
    /// <summary>No graph host has been offered yet.</summary>
    Unbound = 0,

    /// <summary>A graph host is currently effective.</summary>
    Bound = 1,

    /// <summary>A graph host was bound and has since been removed.</summary>
    Detached = 2,
}

/// <summary>One graph-host transition for a component.</summary>
public sealed class GraphBindingChangedEventArgs : EventArgs
{
    public GraphBindingChangedEventArgs(IGraphServiceHost? host, int generation)
    {
        Host = host;
        Generation = generation;
    }

    /// <summary>The effective graph host, or <c>null</c> when it was removed.</summary>
    public IGraphServiceHost? Host { get; }

    /// <summary>The monotonic generation of this transition.</summary>
    public int Generation { get; }
}

/// <summary>The read/observe side of one component's graph-host binding.</summary>
public interface IGraphBinding
{
    /// <summary>The effective graph host, or <c>null</c>.</summary>
    IGraphServiceHost? Host { get; }

    /// <summary>The latest transition generation.</summary>
    int Generation { get; }

    /// <summary>The current phase.</summary>
    GraphBindingPhase Phase { get; }

    /// <summary>Whether <paramref name="value"/> is still the latest generation.</summary>
    bool IsCurrent(int value);

    /// <summary>Raised synchronously after the effective host changes.</summary>
    event EventHandler<GraphBindingChangedEventArgs>? Changed;
}

/// <summary>The write side of one component's graph-host binding.</summary>
public interface IGraphBindingControl
{
    /// <summary>Sets the effective graph host; <c>null</c> detaches.</summary>
    void SetGraphHost(IGraphServiceHost? value);

    /// <summary>Removes the effective graph host.</summary>
    void Detach();
}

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

/// <summary>Carries the binding that a component just resolved.</summary>
public sealed class GraphBindingResolvedEventArgs : EventArgs
{
    /// <summary>Creates the event payload.</summary>
    public GraphBindingResolvedEventArgs(IGraphBinding binding) => Binding = binding;

    /// <summary>The resolved binding.</summary>
    public IGraphBinding Binding { get; }
}

/// <summary>A component that exposes its binding state to helpers and the generator.</summary>
public interface IWorkflowBindingHost
{
    /// <summary>The component's graph-host binding.</summary>
    IGraphBinding Binding { get; }

    /// <summary>Raised when the binding is resolved; helpers subscribe without touching the getter.</summary>
    event EventHandler<GraphBindingResolvedEventArgs>? BindingResolved;
}

/// <summary>Provides the binding instance for one component; the component resolves it from the graph/application scope.</summary>
public interface IBindingLocator
{
    /// <summary>Returns a binding for the component, or <c>null</c> to use the default.</summary>
    IGraphBindingControl? Locate(IWorkflowComponent component);
}

/// <summary>Resolves a component's binding from its graph scope, then the application root.</summary>
public static class WorkflowBindingResolver
{
    /// <summary>Locates a custom binding or returns <c>null</c> when the default should be used.</summary>
    public static IGraphBindingControl? Resolve(IWorkflowComponent component)
    {
        if (HostOf(component)?.Services is { } graph &&
            TryGet(graph, out IBindingLocator graphLocator))
            return graphLocator.Locate(component);

        if (WorkflowServices.Root is { } root &&
            TryGet(root, out IBindingLocator applicationLocator))
            return applicationLocator.Locate(component);

        return null;
    }

    private static bool TryGet<T>(IWorkflowServiceProvider provider, out T service)
        where T : class
    {
        try
        {
            return provider.TryGet(out service);
        }
        catch (InvalidOperationException)
        {
            service = null!;
            return false;
        }
    }

    private static IGraphServiceHost? HostOf(IWorkflowComponent component) => component switch
    {
        IGraphServiceHost host => host,
        ITreeComponent tree => tree.GetHelper() as IGraphServiceHost,
        INodeComponent node => node.Parent as IGraphServiceHost
            ?? node.Parent?.GetHelper() as IGraphServiceHost,
        ISlotComponent slot => slot.Parent?.Parent as IGraphServiceHost
            ?? slot.Parent?.Parent?.GetHelper() as IGraphServiceHost,
        ILinkComponent link => (link.Sender?.Parent?.Parent ?? link.Receiver?.Parent?.Parent) as IGraphServiceHost
            ?? (link.Sender?.Parent?.Parent ?? link.Receiver?.Parent?.Parent)?.GetHelper() as IGraphServiceHost,
        _ => null,
    };
}

/// <summary>Marker for the container-aware default helpers; a locator must not return one as a replacement.</summary>
public interface IWorkflowContainerHelper
{
}
