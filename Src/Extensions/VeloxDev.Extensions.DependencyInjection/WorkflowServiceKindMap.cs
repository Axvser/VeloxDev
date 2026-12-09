using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection;

// 一个服务类型只属于一个 scope kind；同一 kind 的多次注册构成该 scope 的 handler 链。
// 跨 kind 注册会让 GetService 的 last-wins 与 scope 门禁产生歧义，因此直接在注册时拒绝。
internal sealed class WorkflowServiceKindMap
{
    private readonly Dictionary<Type, WorkflowScopeKind> kinds = new();

    internal void Add(Type serviceType, WorkflowScopeKind kind)
    {
        lock (kinds)
        {
            if (kinds.TryGetValue(serviceType, out var existing))
            {
                if (existing != kind)
                    throw new InvalidOperationException(
                        $"Service '{serviceType.FullName}' is registered for the {existing} scope; " +
                        $"it cannot also be registered for the {kind} scope. " +
                        "Register it once or use a distinct contract.");
                return;
            }

            kinds[serviceType] = kind;
        }
    }

    internal bool IsGraphOwned(Type serviceType)
    {
        lock (kinds)
            return kinds.TryGetValue(serviceType, out var kind) && kind == WorkflowScopeKind.Graph;
    }

    internal bool Allows(WorkflowScopeKind scope, Type serviceType)
    {
        WorkflowScopeKind registered;
        lock (kinds)
        {
            if (!kinds.TryGetValue(serviceType, out registered)) return true;
        }

        foreach (var kind in Chain(scope))
        {
            if (kind == registered) return true;
        }
        return false;
    }

    internal static IEnumerable<WorkflowScopeKind> Chain(WorkflowScopeKind scope)
    {
        yield return scope;
        switch (scope)
        {
            case WorkflowScopeKind.Runtime:
                yield return WorkflowScopeKind.Graph;
                yield return WorkflowScopeKind.Application;
                break;
            case WorkflowScopeKind.Compile:
                yield return WorkflowScopeKind.Graph;
                yield return WorkflowScopeKind.Application;
                break;
            case WorkflowScopeKind.Graph:
                yield return WorkflowScopeKind.Application;
                break;
        }
    }
}
