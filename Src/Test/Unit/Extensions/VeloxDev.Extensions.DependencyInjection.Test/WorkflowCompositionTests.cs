using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection.Test;

[TestClass]
[DoNotParallelize]
public sealed class WorkflowCompositionTests
{
    [TestCleanup]
    public void Cleanup() => WorkflowScopeDiagnostics.Reset();

    [TestMethod]
    public void WorkflowAppBuild_BindsItsProviderToATree()
    {
        var marker = new AppProbe();
        WorkflowApp.ApplicationServices.AddSingleton<IAppProbe>(marker);
        var provider = WorkflowApp.Build();
        using var providerScope = provider as IDisposable;

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);

        var services = ((IGraphServiceHost)tree).Services;
        Assert.IsNotNull(services);
        Assert.IsTrue(services.TryGet<IAppProbe>(out var resolved));
        Assert.AreSame(marker, resolved);
    }

    [TestMethod]
    public void WorkflowAppBuild_HostEngineSignalPortWins()
    {
        var port = new SignalPortProbe();
        WorkflowApp.ApplicationServices.AddSingleton<IEngineSignalPort>(port);

        var provider = WorkflowApp.Build();
        using var providerScope = provider as IDisposable;

        Assert.AreSame(port, provider.GetRequiredService<IEngineSignalPort>(),
            "a host registration made through ApplicationServices must win over the default");
    }

    [TestMethod]
    public void CustomRoot_BindsThroughTheCoreExtension()
    {
        var handler = new ShortCircuitNodeHandler("custom");
        using var tree = new TreeDefaultViewModel();
        tree.Services(new ProbeRoot(handler));

        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        var result = node.GetHelper()
            .ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        Assert.AreEqual("custom", result);
    }

    private interface IAppProbe
    {
    }

    private sealed class AppProbe : IAppProbe
    {
    }

    private sealed class SignalPortProbe : IEngineSignalPort
    {
        public Task<EngineSignalResponse<TResult>> SendAsync<TResult>(
            INodeComponent node, IEngineSignal<TResult> signal, EngineSignalContext context,
            CancellationToken cancellationToken)
            => Task.FromResult(new EngineSignalResponse<TResult>(false, default, null));

        public Task SendObservationAsync(
            INodeComponent node, PipelineObservation observation, EngineSignalContext context,
            CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class ShortCircuitNodeHandler(string marker) : NodeScopeHandlerBase
    {
        public override Task<object?> ReceiveAsync(
            INodeComponent node, ITaskContext context, NodeReceiveNext next, CancellationToken cancellationToken)
            => Task.FromResult<object?>(marker);
    }

    private sealed class ProbeRoot(INodeScopeHandler nodeHandler) : IWorkflowServiceRoot
    {
        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(INodeScopeHandler)) return nodeHandler;
            if (serviceType == typeof(IEnumerable<INodeScopeHandler>))
                return new[] { nodeHandler };
            return null;
        }

        public bool TryGet<T>(out T service) where T : class
        {
            var value = GetService(typeof(T)) as T;
            service = value!;
            return value is not null;
        }

        public IWorkflowServiceScope CreateScope(WorkflowScopeKind kind) => new ProbeScope(this);
    }

    private sealed class ProbeScope(ProbeRoot root) : IWorkflowServiceScope
    {
        public object? GetService(Type serviceType) => root.GetService(serviceType);

        public bool TryGet<T>(out T service) where T : class => root.TryGet(out service);

        public IWorkflowServiceScope CreateScope(WorkflowScopeKind kind) => new ProbeScope(root);

        public void Dispose()
        {
        }
    }
}
