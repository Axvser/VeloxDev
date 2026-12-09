using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Base lifecycle handler that forwards or ignores every hook.</summary>
public abstract class WorkflowScopeLifecycleHandlerBase : IWorkflowScopeLifecycleHandler
{
    /// <inheritdoc />
    public virtual void Installed(IWorkflowComponent component) { }

    /// <inheritdoc />
    public virtual void Uninstalling(IWorkflowComponent component) { }

    /// <inheritdoc />
    public virtual void Closing(IWorkflowComponent component) { }

    /// <inheritdoc />
    public virtual Task CloseAsync(IWorkflowComponent component, Func<Task> next) => next();

    /// <inheritdoc />
    public virtual void Closed(IWorkflowComponent component) { }
}
