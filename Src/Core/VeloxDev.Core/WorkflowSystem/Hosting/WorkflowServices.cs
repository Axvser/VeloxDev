using System;
using System.Collections.Generic;
using System.Threading;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The process-wide bridge the DI extension attaches to. Core never references a container implementation;
/// helpers and pipelines ask this facade for the current root or a child scope.
/// </summary>
public static class WorkflowServices
{
    private static readonly object rootListenersGate = new();
    private static readonly List<WeakReference<Action>> rootListeners = [];
    private static IWorkflowServiceRoot? root;

    /// <summary>The attached root, or <c>null</c>.</summary>
    public static IWorkflowServiceRoot? Root => Volatile.Read(ref root);

    /// <summary>Attaches the process root. Replacing a root does not dispose the previous one.</summary>
    public static void Attach(IWorkflowServiceRoot services)
    {
        Interlocked.Exchange(ref root, services ?? throw new ArgumentNullException(nameof(services)));
        NotifyRootChanged();
    }

    /// <summary>Detaches the current root and returns it; the caller owns its disposal.</summary>
    public static IWorkflowServiceRoot? Detach()
    {
        var previous = Interlocked.Exchange(ref root, null);
        NotifyRootChanged();
        return previous;
    }

    /// <summary>
    /// Subscribes to root attach/detach without keeping the subscriber alive. Dispose the token when the
    /// component or helper is uninstalled.
    /// </summary>
    public static IDisposable SubscribeRootChanged(Action listener)
    {
        if (listener is null) throw new ArgumentNullException(nameof(listener));
        var reference = new WeakReference<Action>(listener);
        lock (rootListenersGate) rootListeners.Add(reference);
        return new RootSubscription(listener, reference);
    }

    private static void NotifyRootChanged()
    {
        Action[] live;
        lock (rootListenersGate)
        {
            var targets = new List<Action>(rootListeners.Count);
            for (var i = rootListeners.Count - 1; i >= 0; i--)
            {
                if (rootListeners[i].TryGetTarget(out var target)) targets.Add(target);
                else rootListeners.RemoveAt(i);
            }
            live = [.. targets];
        }

        foreach (var listener in live)
        {
            try
            {
                listener();
            }
            catch
            {
                // A root listener is a diagnostic/rebind hook; it must not break attach/detach.
            }
        }
    }

    private sealed class RootSubscription(Action listener, WeakReference<Action> reference) : IDisposable
    {
        // Held by the component/helper that owns the subscription; the static table only points weakly.
        private readonly Action listener = listener;

        public void Dispose()
        {
            lock (rootListenersGate)
            {
                for (var i = rootListeners.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(rootListeners[i], reference)) rootListeners.RemoveAt(i);
                }
            }
        }
    }

    /// <summary>Creates a child scope, or returns <c>null</c> when no root is attached.</summary>
    public static IWorkflowServiceScope? CreateScope(WorkflowScopeKind kind)
        => CreateScope(kind, null);

    /// <summary>Creates a child of <paramref name="parent"/>, or a root scope when it is null.</summary>
    public static IWorkflowServiceScope? CreateScope(WorkflowScopeKind kind, IWorkflowServiceScope? parent)
    {
        if (parent is not null) return parent.CreateScope(kind);
        var scope = Root?.CreateScope(kind);
        if (scope is null) return null;
        WorkflowScopeDiagnostics.OnCreated(kind);
        return new TrackedWorkflowScope(scope, kind);
    }

    /// <summary>Resolves from the process root, or returns <c>false</c>.</summary>
    public static bool TryGet<T>(out T service) where T : class
    {
        var current = Root;
        if (current is null)
        {
            service = null!;
            return false;
        }
        return current.TryGet(out service);
    }

    private sealed class TrackedWorkflowScope(IWorkflowServiceScope inner, WorkflowScopeKind kind) : IWorkflowServiceScope
    {
        private int disposed;

        public object? GetService(Type serviceType) => inner.GetService(serviceType);

        public bool TryGet<T>(out T service) where T : class => inner.TryGet(out service);

        public IWorkflowServiceScope CreateScope(WorkflowScopeKind kind)
        {
            var child = inner.CreateScope(kind);
            WorkflowScopeDiagnostics.OnCreated(kind);
            return new TrackedWorkflowScope(child, kind);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            inner.Dispose();
            WorkflowScopeDiagnostics.OnDisposed(kind);
        }
    }
}
