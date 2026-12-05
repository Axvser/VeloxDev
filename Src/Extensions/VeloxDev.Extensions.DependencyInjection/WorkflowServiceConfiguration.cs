using System;
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection;

/// <summary>Per-kind registration surface for host-owned containers.</summary>
public sealed class WorkflowServiceConfiguration
{
    private readonly WorkflowServiceKindMap kinds;

    internal WorkflowServiceConfiguration(IServiceCollection services)
    {
        kinds = new WorkflowServiceKindMap();
        ApplicationServices = new WorkflowServiceBuilder(services, WorkflowScopeKind.Application, kinds);
        RuntimeServices = new WorkflowServiceBuilder(services, WorkflowScopeKind.Runtime, kinds);
        CompileTimeServices = new WorkflowServiceBuilder(services, WorkflowScopeKind.Compile, kinds);
        GraphServices = new WorkflowServiceBuilder(services, WorkflowScopeKind.Graph, kinds);
    }

    /// <summary>Application-scoped defaults.</summary>
    public WorkflowServiceBuilder ApplicationServices { get; }

    /// <summary>Run-scoped defaults.</summary>
    public WorkflowServiceBuilder RuntimeServices { get; }

    /// <summary>Compile-scoped defaults.</summary>
    public WorkflowServiceBuilder CompileTimeServices { get; }

    /// <summary>Graph-scoped defaults.</summary>
    public WorkflowServiceBuilder GraphServices { get; }

    internal WorkflowServiceKindMap KindMap => kinds;
}
