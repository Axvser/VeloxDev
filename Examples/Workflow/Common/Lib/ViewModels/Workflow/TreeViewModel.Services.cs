using System;
using System.Threading;
using VeloxDev.WorkflowSystem;

namespace Demo.ViewModels;

// 树自己持有 graph scope：AgentHelper 是普通 TreeHelper，Helper 被 locator 换掉后 scope 仍然可达。
public partial class TreeViewModel : IGraphServiceHost, IWorkflowServiceBinder, IDisposable
{
    private IWorkflowServiceScope? __graphScope;
    private readonly object __graphScopeGate = new();
    private IWorkflowServiceRoot? __servicesRoot;
    private int __closeState;

    IWorkflowServiceProvider? IGraphServiceHost.Services
    {
        get
        {
            if (Volatile.Read(ref __closeState) != 0) return null;

            var currentRoot = Volatile.Read(ref __servicesRoot);
            if (__graphScope is null && currentRoot is not null)
            {
                lock (__graphScopeGate)
                {
                    if (__graphScope is null && currentRoot is not null)
                        __graphScope = WorkflowScopeFactory.Create(WorkflowScopeKind.Graph, currentRoot);
                }
            }

            return __graphScope is not null ? __graphScope : currentRoot;
        }
    }

    void IWorkflowServiceBinder.BindServices(IWorkflowServiceRoot services)
    {
        if (services is null) throw new ArgumentNullException(nameof(services));
        if (Volatile.Read(ref __closeState) != 0)
            throw new ObjectDisposedException(nameof(TreeViewModel));

        IWorkflowServiceScope? previous;
        lock (__graphScopeGate)
        {
            if (ReferenceEquals(__servicesRoot, services)) return;
            __servicesRoot = services;
            previous = __graphScope;
            __graphScope = null;
        }

        previous?.Dispose();
    }

    /// <summary>Releases the tree's graph scope. Safe to call more than once.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref __closeState, 1) != 0) return;

        IWorkflowServiceScope? scope;
        lock (__graphScopeGate)
        {
            scope = __graphScope;
            __graphScope = null;
            __servicesRoot = null;
        }

        scope?.Dispose();
    }
}
