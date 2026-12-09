using System;

namespace VeloxDev.WorkflowSystem;


/// <summary>The process-wide root a host attaches to <see cref="WorkflowServices"/>.</summary>
public interface IWorkflowServiceRoot : IWorkflowServiceProvider
{
    /// <summary>Creates a child scope owned by the graph, run or compile that asked for it.</summary>
    IWorkflowServiceScope CreateScope(WorkflowScopeKind kind);
}
