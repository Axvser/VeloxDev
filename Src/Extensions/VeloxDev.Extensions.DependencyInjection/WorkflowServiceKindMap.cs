using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection;

/// <summary>
/// Marks which scope kind registered a service. Unknown types are host services and are visible everywhere;
/// known types are visible only along the kind's resolution chain.
/// </summary>
internal sealed class WorkflowServiceKindMap
{
    private readonly Dictionary<Type, HashSet<WorkflowScopeKind>> kinds = new();

    internal void Add(Type serviceType, WorkflowScopeKind kind)
    {
        lock (kinds)
        {
            if (!kinds.TryGetValue(serviceType, out var set))
                kinds[serviceType] = set = new HashSet<WorkflowScopeKind>();
            set.Add(kind);
        }
    }

    internal bool IsGraphOwned(Type serviceType)
    {
        HashSet<WorkflowScopeKind>? registered;
        lock (kinds)
        {
            if (!kinds.TryGetValue(serviceType, out registered)) return false;
            return registered.Contains(WorkflowScopeKind.Graph)
                && !registered.Contains(WorkflowScopeKind.Runtime)
                && !registered.Contains(WorkflowScopeKind.Compile);
        }
    }

    internal bool Allows(WorkflowScopeKind scope, Type serviceType)
    {
        HashSet<WorkflowScopeKind>? registered;
        lock (kinds)
        {
            if (!kinds.TryGetValue(serviceType, out registered)) return true;
        }

        foreach (var kind in Chain(scope))
        {
            if (registered.Contains(kind)) return true;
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
