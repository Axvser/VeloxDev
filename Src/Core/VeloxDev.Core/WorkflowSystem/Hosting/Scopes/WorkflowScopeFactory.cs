using System;
using System.Threading;

namespace VeloxDev.WorkflowSystem;


// 作用域创建的单一入口：保证诊断计数与 Dispose 计数一一对应。
internal static class WorkflowScopeFactory
{
    internal static IWorkflowServiceScope Create(WorkflowScopeKind kind, IWorkflowServiceRoot root)
    {
        var scope = root.CreateScope(kind);
        WorkflowScopeDiagnostics.OnCreated(kind);
        return new TrackedWorkflowScope(scope, kind);
    }

    internal static IWorkflowServiceScope? TryCreate(WorkflowScopeKind kind, IWorkflowServiceScope? parent)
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
