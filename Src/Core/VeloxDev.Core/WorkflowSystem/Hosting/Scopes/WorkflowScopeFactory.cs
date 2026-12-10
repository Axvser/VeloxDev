using System;
using System.Threading;

namespace VeloxDev.WorkflowSystem;


/// <summary>Creates tracked workflow scopes so diagnostics and disposal stay paired.</summary>
/// <remarks>
/// <para>Use this factory when a host implements <see cref="IGraphServiceHost"/> itself and creates its graph scope
/// from a bound <see cref="IWorkflowServiceRoot"/>; scopes created through it are visible to
/// <see cref="WorkflowScopeDiagnostics"/>.</para>
/// </remarks>
public static class WorkflowScopeFactory
{
    /// <summary>Creates a tracked scope of <paramref name="kind"/> from <paramref name="root"/>.</summary>
    /// <param name="kind">The scope family the new scope represents.</param>
    /// <param name="root">The root that owns the new scope.</param>
    /// <returns>The tracked scope; dispose it exactly once.</returns>
    public static IWorkflowServiceScope Create(WorkflowScopeKind kind, IWorkflowServiceRoot root)
    {
        var scope = root.CreateScope(kind);
        WorkflowScopeDiagnostics.OnCreated(kind);
        return new TrackedWorkflowScope(scope, kind);
    }

    /// <summary>Creates a tracked child scope when a parent exists; returns <c>null</c> otherwise.</summary>
    /// <param name="kind">The scope family the new scope represents.</param>
    /// <param name="parent">The parent scope, or <c>null</c> when the host has no bound tree.</param>
    /// <returns>The tracked child scope, or <c>null</c>.</returns>
    public static IWorkflowServiceScope? TryCreate(WorkflowScopeKind kind, IWorkflowServiceScope? parent)
        => parent is null ? null : Create(kind, parent);

    private static IWorkflowServiceScope Create(WorkflowScopeKind kind, IWorkflowServiceScope parent)
    {
        var scope = parent.CreateScope(kind);
        WorkflowScopeDiagnostics.OnCreated(kind);
        return new TrackedWorkflowScope(scope, kind);
    }

    private sealed class TrackedWorkflowScope(IWorkflowServiceScope inner, WorkflowScopeKind kind) : IWorkflowServiceScope
    {
        private int disposed;

        public object? GetService(Type serviceType) => inner.GetService(serviceType);

        public bool TryGet<T>(out T service) where T : class => inner.TryGet(out service);

        // 子 scope 由 WorkflowScopeFactory.TryCreate 统一包装，这里不能再包一层，否则计数翻倍。
        public IWorkflowServiceScope CreateScope(WorkflowScopeKind childKind) => inner.CreateScope(childKind);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            inner.Dispose();
            WorkflowScopeDiagnostics.OnDisposed(kind);
        }
    }
}
