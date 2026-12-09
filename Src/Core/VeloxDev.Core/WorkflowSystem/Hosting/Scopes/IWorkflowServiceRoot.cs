using System;

namespace VeloxDev.WorkflowSystem;


/// <summary>The root a tree binds to; it owns the graph, run and compile scopes.</summary>
public interface IWorkflowServiceRoot : IWorkflowServiceProvider
{
    /// <summary>Creates a child scope owned by the graph, run or compile that asked for it.</summary>
    IWorkflowServiceScope CreateScope(WorkflowScopeKind kind);
}
