using System;
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection;

/// <summary>Application-level registration defaults for a process-wide container.</summary>
public static class WorkflowApp
{
    private static readonly ServiceCollection DefaultServices = new();
    private static readonly WorkflowServiceKindMap DefaultKinds = new();
    private static readonly object DefaultGate = new();
    private static bool defaultsRegistered;

    /// <summary>Application-scoped defaults.</summary>
    public static WorkflowServiceBuilder ApplicationServices { get; } = new(DefaultServices, WorkflowScopeKind.Application, DefaultKinds);

    /// <summary>Run-scoped defaults.</summary>
    public static WorkflowServiceBuilder RuntimeServices { get; } = new(DefaultServices, WorkflowScopeKind.Runtime, DefaultKinds);

    /// <summary>Compile-scoped defaults.</summary>
    public static WorkflowServiceBuilder CompileTimeServices { get; } = new(DefaultServices, WorkflowScopeKind.Compile, DefaultKinds);

    /// <summary>Graph-scoped defaults.</summary>
    public static WorkflowServiceBuilder GraphServices { get; } = new(DefaultServices, WorkflowScopeKind.Graph, DefaultKinds);

    /// <summary>Builds the default provider; bind it to a tree with <see cref="WorkflowTreeExtensions.Services{TTree}(TTree, IServiceProvider)"/>.</summary>
    /// <returns>The built provider, owned by the caller.</returns>
    public static IServiceProvider Build()
    {
        lock (DefaultGate)
        {
            if (!defaultsRegistered)
            {
                DefaultServices.AddSingleton(DefaultKinds);
                DefaultServices.AddSingleton<IWorkflowServiceRoot>(sp =>
                    new MicrosoftWorkflowServiceRoot(sp, sp.GetRequiredService<WorkflowServiceKindMap>()));
                defaultsRegistered = true;
            }
        }

        return DefaultServices.BuildServiceProvider();
    }
}

/// <summary>Host-container registration helpers.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers the VeloxDev workflow default scopes on a host container.</summary>
    public static IServiceCollection AddVeloxDev(
        this IServiceCollection services,
        Action<WorkflowServiceConfiguration>? configure = null)
    {
        if (services is null) throw new ArgumentNullException(nameof(services));
        var configuration = new WorkflowServiceConfiguration(services);
        configure?.Invoke(configuration);
        services.AddSingleton(configuration.KindMap);
        services.AddSingleton<IWorkflowServiceRoot>(sp =>
            new MicrosoftWorkflowServiceRoot(sp, sp.GetRequiredService<WorkflowServiceKindMap>()));
        return services;
    }
}

/// <summary>Binds a Microsoft DI provider to a workflow tree.</summary>
public static class WorkflowTreeExtensions
{
    /// <summary>Binds the provider's registered <see cref="IWorkflowServiceRoot"/> to <paramref name="tree"/>.</summary>
    /// <typeparam name="TTree">The tree type, returned for chaining.</typeparam>
    /// <param name="tree">The tree to bind.</param>
    /// <param name="provider">The provider built from services configured with <c>AddVeloxDev</c> or <see cref="WorkflowApp.Build"/>.</param>
    /// <returns>The same tree.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> or <paramref name="provider"/> is <c>null</c>.</exception>
    /// <exception cref="InvalidOperationException">The provider has no registered workflow service root.</exception>
    public static TTree Services<TTree>(this TTree tree, IServiceProvider provider)
        where TTree : ITreeComponent
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (provider is null) throw new ArgumentNullException(nameof(provider));

        if (provider.GetService(typeof(IWorkflowServiceRoot)) is not IWorkflowServiceRoot root)
            throw new InvalidOperationException(
                "The provider has no workflow service root; call AddVeloxDev (or WorkflowApp.Build) before binding a tree.");

        return tree.Services(root);
    }
}
