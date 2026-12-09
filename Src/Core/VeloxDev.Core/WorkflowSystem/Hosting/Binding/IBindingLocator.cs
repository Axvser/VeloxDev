using System;
using System.Threading;

namespace VeloxDev.WorkflowSystem;


/// <summary>Provides the binding instance for one component; the component resolves it from the graph/application scope.</summary>
public interface IBindingLocator
{
    /// <summary>Returns a binding for the component, or <c>null</c> to use the default.</summary>
    IGraphBindingControl? Locate(IWorkflowComponent component);
}
