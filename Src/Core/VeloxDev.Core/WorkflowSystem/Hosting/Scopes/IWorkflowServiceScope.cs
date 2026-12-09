using System;

namespace VeloxDev.WorkflowSystem;


/// <summary>A disposable child scope of a workflow service root.</summary>
public interface IWorkflowServiceScope : IWorkflowServiceProvider, IDisposable
{
    /// <summary>Creates a child scope, preserving this provider as the parent for graph-owned services.</summary>
    IWorkflowServiceScope CreateScope(WorkflowScopeKind kind);
}
