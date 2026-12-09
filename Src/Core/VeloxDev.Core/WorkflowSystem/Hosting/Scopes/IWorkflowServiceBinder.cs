using System;

namespace VeloxDev.WorkflowSystem;


/// <summary>A tree or tree helper that can bind the workflow service root it creates its graph scope from.</summary>
public interface IWorkflowServiceBinder
{
    /// <summary>Binds <paramref name="services"/> and rebuilds the graph scope from it.</summary>
    /// <param name="services">The root that owns the graph, run and compile scopes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <c>null</c>.</exception>
    void BindServices(IWorkflowServiceRoot services);
}
