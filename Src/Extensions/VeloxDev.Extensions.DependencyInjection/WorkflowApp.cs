using System;
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Snapshots;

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

    // 计划通道的默认实现登记在最早的位置：宿主之后注册同名契约即可覆盖（DI 取最后一个）。
    static WorkflowApp()
    {
        CompileTimeServices.AddSingleton<IGraphTopologyBuilder>(GraphTopologyBuilder.Instance);
        CompileTimeServices.AddSingleton<IGraphAnalyzer>(GraphAnalyzer.Instance);
        CompileTimeServices.AddSingleton<IPlanCompilerFactory>(DefaultPlanCompilerFactory.Instance);
        RuntimeServices.AddSingleton<INodeDriver>(DefaultNodeDriver.Instance);
        RuntimeServices.AddSingleton<IPlanExecutorFactory>(DefaultPlanExecutorFactory.Instance);
        // 快照还原按类型键激活组件；默认工厂先用登记表，再看容器，最后用生成的读写器构造。
        GraphServices.AddSingleton<IComponentFactory, DefaultComponentFactory>();
        // 信号端口默认值必须早于宿主注册：宿主通过 ApplicationServices 覆盖它时 DI 才能取到后注册的那个。
        DefaultServices.AddSingleton<IEngineSignalPort>(DefaultEngineSignalPort.Instance);
    }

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
        var kinds = FindKindMap(services) ?? new WorkflowServiceKindMap();
        var configuration = new WorkflowServiceConfiguration(services, kinds);
        services.AddSingleton<IEngineSignalPort>(DefaultEngineSignalPort.Instance);

        // 先登记计划通道的默认实现，configure 里的同名注册再覆盖它们。
        configuration.CompileTimeServices.AddSingleton<IGraphTopologyBuilder>(GraphTopologyBuilder.Instance);
        configuration.CompileTimeServices.AddSingleton<IGraphAnalyzer>(GraphAnalyzer.Instance);
        configuration.CompileTimeServices.AddSingleton<IPlanCompilerFactory>(DefaultPlanCompilerFactory.Instance);
        configuration.RuntimeServices.AddSingleton<INodeDriver>(DefaultNodeDriver.Instance);
        configuration.RuntimeServices.AddSingleton<IPlanExecutorFactory>(DefaultPlanExecutorFactory.Instance);
        configuration.GraphServices.AddSingleton<IComponentFactory, DefaultComponentFactory>();

        configure?.Invoke(configuration);
        if (FindKindMap(services) is null)
            services.AddSingleton(configuration.KindMap);
        if (!HasServiceRoot(services))
        {
            services.AddSingleton<IWorkflowServiceRoot>(sp =>
                new MicrosoftWorkflowServiceRoot(sp, sp.GetRequiredService<WorkflowServiceKindMap>()));
        }
        return services;
    }

    // 重复 AddVeloxDev 必须共用一张 kind map；否则后注册的 map 胜出，前一组 builder 的类型会变成不受门禁的宿主服务。
    private static WorkflowServiceKindMap? FindKindMap(IServiceCollection services)
    {
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType == typeof(WorkflowServiceKindMap))
                return descriptor.ImplementationInstance as WorkflowServiceKindMap;
        }
        return null;
    }

    private static bool HasServiceRoot(IServiceCollection services)
    {
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType == typeof(IWorkflowServiceRoot)) return true;
        }
        return false;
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
