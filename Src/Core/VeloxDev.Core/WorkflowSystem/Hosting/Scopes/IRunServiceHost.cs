using System;

namespace VeloxDev.WorkflowSystem;


/// <summary>A runtime session that owns a run-scoped service provider.</summary>
public interface IRunServiceHost
{
    /// <summary>The run scope, or <c>null</c> when the host attached no container.</summary>
    IWorkflowServiceProvider? Services { get; }
}
