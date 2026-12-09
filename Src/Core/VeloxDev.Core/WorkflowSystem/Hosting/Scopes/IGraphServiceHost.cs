using System;

namespace VeloxDev.WorkflowSystem;


/// <summary>A tree that owns a graph-scoped service provider.</summary>
public interface IGraphServiceHost
{
    /// <summary>The graph scope, or <c>null</c> when the host attached no container.</summary>
    IWorkflowServiceProvider? Services { get; }
}
