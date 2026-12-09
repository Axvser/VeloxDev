using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection;

/// <summary>
/// The application-level registration facade. For a host-owned container, call
/// <see cref="ServiceCollectionExtensions.AddVeloxDev"/> or <see cref="Attach(IServiceProvider)"/> once after the provider is built.
/// </summary>
public static partial class WorkflowApp
{
    private static readonly ServiceCollection DefaultServices = new();
    private static readonly WorkflowServiceKindMap DefaultKinds = new();

    /// <summary>Application-scoped defaults.</summary>
    public static WorkflowServiceBuilder ApplicationServices { get; } = new(DefaultServices, WorkflowScopeKind.Application, DefaultKinds);

    /// <summary>Run-scoped defaults.</summary>
    public static WorkflowServiceBuilder RuntimeServices { get; } = new(DefaultServices, WorkflowScopeKind.Runtime, DefaultKinds);

    /// <summary>Compile-scoped defaults.</summary>
    public static WorkflowServiceBuilder CompileTimeServices { get; } = new(DefaultServices, WorkflowScopeKind.Compile, DefaultKinds);

    /// <summary>Graph-scoped defaults.</summary>
    public static WorkflowServiceBuilder GraphServices { get; } = new(DefaultServices, WorkflowScopeKind.Graph, DefaultKinds);

    /// <summary>Attaches an existing Microsoft DI provider to <see cref="WorkflowServices"/>.</summary>
    public static IServiceProvider Attach(IServiceProvider provider)
        => Attach(provider, null);

    internal static IServiceProvider Attach(IServiceProvider provider, WorkflowServiceKindMap? kinds)
        => Attach(new MicrosoftWorkflowServiceRoot(provider, kinds), provider);

    internal static IServiceProvider Attach(IWorkflowServiceRoot root, IServiceProvider provider)
    {
        // 同一个 provider 重复 Attach（例如 Host 已自动挂接后又调用 UseVeloxDev）不换 root 实例，
        // 否则 HostedService 的 StopAsync 会因为引用不同而漏摘。
        if (ReferenceEquals(WorkflowServices.Root, root)) return provider;

        if (WorkflowServices.Root is MicrosoftWorkflowServiceRoot existing &&
            ReferenceEquals(existing.Identity, MicrosoftWorkflowServiceRoot.IdentityOf(provider)))
        {
            return provider;
        }

        WorkflowServices.Attach(root);
        return provider;
    }

    /// <summary>Builds and attaches the standalone default provider.</summary>
    public static IServiceProvider Build()
    {
        var provider = DefaultServices.BuildServiceProvider();
        Attach(provider, DefaultKinds);
        return provider;
    }

    /// <summary>Creates a runtime context whose run-scoped services are populated from the tree's graph scope.</summary>
    public static RuntimeContext CreateRuntimeContext(ITreeComponent? tree = null)
    {
        var context = new RuntimeContext();
        var graphHost = tree as IGraphServiceHost ?? tree?.GetHelper() as IGraphServiceHost;
        var graph = graphHost?.Services as IWorkflowServiceScope;
        var scope = WorkflowServices.CreateScope(WorkflowScopeKind.Runtime, graph);
        if (scope is null) return context;

        context.Services = scope;
        context.ExecutionGate = Get<IExecutionGate>(scope);
        context.Observer = Get<IExecutionObserver>(scope);
        context.RetryPolicy = Get<INodeRetryPolicy>(scope);
        context.ErrorSink = Get<IExecutionErrorSink>(scope);
        context.Compensation = Get<IExecutionCompensation>(scope);
        context.CheckpointStore = Get<IExecutionCheckpointStore>(scope);

        var options = Get<WorkflowRuntimeOptions>(scope);
        if (options is not null)
        {
            if (options.MaxParallelBranches is { } max) context.MaxParallelBranches = max;
            if (options.RunTimeout is { } run) context.RunTimeout = run;
            if (options.NodeTimeout is { } node) context.NodeTimeout = node;
            if (options.NodeTimeoutPolicy is { } policy) context.NodeTimeoutPolicy = policy;
            if (options.LogWriter is { } writer) context.LogWriter = writer;
            if (options.MaxRetainedLogs is { } retained) context.MaxRetainedLogs = retained;
            if (options.HostRedirect is { } redirect) context.HostRedirect = redirect;
        }

        if (scope.TryGet<System.Collections.Generic.IEnumerable<IRuntimeContextConfigurator>>(out var configurators))
        {
            foreach (var configurator in configurators)
                configurator.Configure(context);
        }

        return context;
    }

    /// <summary>Creates a run context and ties its scope lifetime to the returned wrapper.</summary>
    public static WorkflowRunContext CreateRun(ITreeComponent? tree = null)
        => new(CreateRuntimeContext(tree));

    private static T? Get<T>(IWorkflowServiceProvider provider) where T : class
        => provider.TryGet<T>(out var value) ? value : null;
}

/// <summary>Owns a run-scoped provider together with the context it feeds.</summary>
public sealed class WorkflowRunContext : IDisposable
#if NET8_0_OR_GREATER
    , IAsyncDisposable
#endif
{
    private int disposed;

    internal WorkflowRunContext(RuntimeContext context) => Context = context;

    /// <summary>The context to pass to <see cref="RuntimeEngine.RunAsync"/>.</summary>
    public RuntimeContext Context { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        (Context.Services as IDisposable)?.Dispose();
    }

#if NET8_0_OR_GREATER
    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        if (Context.Services is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        else
            (Context.Services as IDisposable)?.Dispose();
    }
#endif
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
        services.AddHostedService<WorkflowRootHostedService>();
        return services;
    }

    /// <summary>Attaches a built host provider to the workflow helpers, reusing the registered <see cref="IWorkflowServiceRoot"/> when present.</summary>
    public static IServiceProvider UseVeloxDev(this IServiceProvider provider)
    {
        if (provider.GetService(typeof(IWorkflowServiceRoot)) is IWorkflowServiceRoot root)
            return WorkflowApp.Attach(root, provider);

        return WorkflowApp.Attach(provider, provider.GetService(typeof(WorkflowServiceKindMap)) as WorkflowServiceKindMap);
    }
}
