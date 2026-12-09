using System;
using System.Threading;

namespace VeloxDev.WorkflowSystem;


/// <summary>A component that exposes its binding state to helpers and the generator.</summary>
public interface IWorkflowBindingHost
{
    /// <summary>The component's graph-host binding.</summary>
    IGraphBinding Binding { get; }

    /// <summary>Raised when the binding is resolved; helpers subscribe without touching the getter.</summary>
    event EventHandler<GraphBindingResolvedEventArgs>? BindingResolved;
}
