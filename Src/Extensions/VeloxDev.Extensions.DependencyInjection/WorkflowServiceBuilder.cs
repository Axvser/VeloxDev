using System;
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection;

/// <summary>Registration surface for one workflow scope family.</summary>
public sealed class WorkflowServiceBuilder
{
    private readonly WorkflowScopeKind kind;
    private readonly WorkflowServiceKindMap? kinds;

    internal WorkflowServiceBuilder(IServiceCollection services)
        : this(services, WorkflowScopeKind.Application, null)
    {
    }

    internal WorkflowServiceBuilder(IServiceCollection services, WorkflowScopeKind kind, WorkflowServiceKindMap? kinds)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
        this.kind = kind;
        this.kinds = kinds;
    }

    internal IServiceCollection Services { get; }

    /// <summary>Registers one existing singleton.</summary>
    public WorkflowServiceBuilder AddSingleton<TService>(TService instance) where TService : class
        => Add(ServiceDescriptor.Singleton(typeof(TService), instance));

    /// <summary>Registers a singleton factory.</summary>
    public WorkflowServiceBuilder AddSingleton<TService>(Func<IServiceProvider, TService> factory) where TService : class
        => Add(ServiceDescriptor.Singleton(typeof(TService), factory));

    /// <summary>Registers a singleton implementation type.</summary>
    public WorkflowServiceBuilder AddSingleton<TService, TImplementation>()
        where TService : class
        where TImplementation : class, TService
        => Add(ServiceDescriptor.Singleton<TService, TImplementation>());

    /// <summary>Registers a scoped factory.</summary>
    public WorkflowServiceBuilder AddScoped<TService>(Func<IServiceProvider, TService> factory) where TService : class
        => Add(ServiceDescriptor.Scoped(typeof(TService), factory));

    /// <summary>Registers a scoped implementation type.</summary>
    public WorkflowServiceBuilder AddScoped<TService, TImplementation>()
        where TService : class
        where TImplementation : class, TService
        => Add(ServiceDescriptor.Scoped<TService, TImplementation>());

    /// <summary>Registers a transient factory.</summary>
    public WorkflowServiceBuilder AddTransient<TService>(Func<IServiceProvider, TService> factory) where TService : class
        => Add(ServiceDescriptor.Transient(typeof(TService), factory));

    /// <summary>Registers a transient implementation type.</summary>
    public WorkflowServiceBuilder AddTransient<TService, TImplementation>()
        where TService : class
        where TImplementation : class, TService
        => Add(ServiceDescriptor.Transient<TService, TImplementation>());

    /// <summary>Adds an existing descriptor.</summary>
    public WorkflowServiceBuilder Add(ServiceDescriptor descriptor)
    {
        Services.Add(descriptor ?? throw new ArgumentNullException(nameof(descriptor)));
        kinds?.Add(descriptor.ServiceType, kind);
        return this;
    }
}
