using System;

namespace VeloxDev.WorkflowSystem;


/// <summary>A compilation that owns a compile-scoped service provider.</summary>
public interface ICompileServiceHost
{
    /// <summary>The compile scope, or <c>null</c> when the host attached no container.</summary>
    IWorkflowServiceProvider? Services { get; }
}
