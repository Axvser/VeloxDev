using System;

namespace VeloxDev.WorkflowSystem;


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
