using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>The scope a workflow service provider represents.</summary>
public enum WorkflowScopeKind
{
    /// <summary>The process-wide application scope.</summary>
    Application = 0,

    /// <summary>One workflow tree/graph.</summary>
    Graph,

    /// <summary>One compiled run.</summary>
    Runtime,

    /// <summary>One compilation.</summary>
    Compile,
}

/// <summary>
/// A read-only view over a workflow service scope. The core assembly only knows this shape; the concrete
/// container lives in an extension package.
/// </summary>
public interface IWorkflowServiceProvider
{
    /// <summary>Resolves <paramref name="serviceType"/>, or returns <c>null</c>.</summary>
    object? GetService(Type serviceType);

    /// <summary>Resolves <typeparamref name="T"/>, or returns <c>false</c> when it is not registered.</summary>
    bool TryGet<T>(out T service) where T : class;
}

/// <summary>A disposable child scope of a workflow service root.</summary>
public interface IWorkflowServiceScope : IWorkflowServiceProvider, IDisposable
{
    /// <summary>Creates a child scope, preserving this provider as the parent for graph-owned services.</summary>
    IWorkflowServiceScope CreateScope(WorkflowScopeKind kind);
}

/// <summary>The process-wide root a host attaches to <see cref="WorkflowServices"/>.</summary>
public interface IWorkflowServiceRoot : IWorkflowServiceProvider
{
    /// <summary>Creates a child scope owned by the graph, run or compile that asked for it.</summary>
    IWorkflowServiceScope CreateScope(WorkflowScopeKind kind);
}

/// <summary>A tree that owns a graph-scoped service provider.</summary>
public interface IGraphServiceHost
{
    /// <summary>The graph scope, or <c>null</c> when the host attached no container.</summary>
    IWorkflowServiceProvider? Services { get; }
}

/// <summary>A runtime session that owns a run-scoped service provider.</summary>
public interface IRunServiceHost
{
    /// <summary>The run scope, or <c>null</c> when the host attached no container.</summary>
    IWorkflowServiceProvider? Services { get; }
}

/// <summary>A compilation that owns a compile-scoped service provider.</summary>
public interface ICompileServiceHost
{
    /// <summary>The compile scope, or <c>null</c> when the host attached no container.</summary>
    IWorkflowServiceProvider? Services { get; }
}
