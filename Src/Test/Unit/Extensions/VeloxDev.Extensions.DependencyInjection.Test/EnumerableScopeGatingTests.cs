using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection.Test;

[TestClass]
[DoNotParallelize]
public sealed class EnumerableScopeGatingTests
{
    [TestCleanup]
    public void Cleanup()
    {
        if (WorkflowServices.Detach() is IDisposable disposable)
            disposable.Dispose();
        WorkflowScopeDiagnostics.Reset();
    }

    [TestMethod]
    public void GraphOnlyHandler_IsHiddenFromTheApplicationRoot()
    {
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IProbeHandler>(new ProbeHandler("graph")));
        provider.UseVeloxDev();

        var root = WorkflowServices.Root!;
        Assert.IsTrue(root.TryGet<IEnumerable<IProbeHandler>>(out var handlers));
        Assert.AreEqual(0, handlers.Count());
    }

    [TestMethod]
    public void GraphOnlyHandler_IsVisibleInGraphAndRun()
    {
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IProbeHandler>(new ProbeHandler("graph")));
        provider.UseVeloxDev();

        using var graph = WorkflowServices.CreateScope(WorkflowScopeKind.Graph);
        Assert.IsTrue(graph!.TryGet<IEnumerable<IProbeHandler>>(out var graphHandlers));
        var graphHandler = graphHandlers.Single();

        using var run = WorkflowServices.CreateScope(WorkflowScopeKind.Runtime, graph);
        Assert.IsTrue(run!.TryGet<IEnumerable<IProbeHandler>>(out var runHandlers));
        Assert.AreSame(graphHandler, runHandlers.Single());
    }

    [TestMethod]
    public void RuntimeOnlyHandler_IsHiddenFromGraphAndVisibleInRun()
    {
        using var provider = Build(configuration =>
            configuration.RuntimeServices.AddSingleton<IProbeHandler>(new ProbeHandler("run")));
        provider.UseVeloxDev();

        using var graph = WorkflowServices.CreateScope(WorkflowScopeKind.Graph);
        Assert.IsTrue(graph!.TryGet<IEnumerable<IProbeHandler>>(out var graphHandlers));
        Assert.AreEqual(0, graphHandlers.Count());

        using var run = WorkflowServices.CreateScope(WorkflowScopeKind.Runtime, graph);
        Assert.IsTrue(run!.TryGet<IEnumerable<IProbeHandler>>(out var runHandlers));
        Assert.AreEqual("run", runHandlers.Single().Name);
    }

    [TestMethod]
    public void CompileOnlyHandler_IsHiddenFromGraphAndRun()
    {
        using var provider = Build(configuration =>
            configuration.CompileTimeServices.AddSingleton<IProbeHandler>(new ProbeHandler("compile")));
        provider.UseVeloxDev();

        using var graph = WorkflowServices.CreateScope(WorkflowScopeKind.Graph);
        Assert.IsTrue(graph!.TryGet<IEnumerable<IProbeHandler>>(out var graphHandlers));
        Assert.AreEqual(0, graphHandlers.Count());

        using var run = WorkflowServices.CreateScope(WorkflowScopeKind.Runtime, graph);
        Assert.IsTrue(run!.TryGet<IEnumerable<IProbeHandler>>(out var runHandlers));
        Assert.AreEqual(0, runHandlers.Count());

        using var compile = WorkflowServices.CreateScope(WorkflowScopeKind.Compile, graph);
        Assert.IsTrue(compile!.TryGet<IEnumerable<IProbeHandler>>(out var compileHandlers));
        Assert.AreEqual("compile", compileHandlers.Single().Name);
    }

    [TestMethod]
    public void MultipleHandlersUnderOneKind_KeepRegistrationOrder()
    {
        using var provider = Build(configuration =>
        {
            configuration.GraphServices.AddSingleton<IProbeHandler>(new ProbeHandler("first"));
            configuration.GraphServices.AddSingleton<IProbeHandler>(new ProbeHandler("second"));
            configuration.GraphServices.AddSingleton<IProbeHandler>(new ProbeHandler("third"));
        });
        provider.UseVeloxDev();

        using var graph = WorkflowServices.CreateScope(WorkflowScopeKind.Graph);
        Assert.IsTrue(graph!.TryGet<IEnumerable<IProbeHandler>>(out var handlers));
        CollectionAssert.AreEqual(
            new[] { "first", "second", "third" },
            handlers.Select(handler => handler.Name).ToArray());
    }

    [TestMethod]
    public void RegisteringTheSameTypeUnderTwoKinds_ThrowsAtRegistration()
    {
        var services = new ServiceCollection();

        var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            services.AddVeloxDev(configuration =>
            {
                configuration.GraphServices.AddSingleton<IProbeHandler>(new ProbeHandler("graph"));
                configuration.RuntimeServices.AddSingleton<IProbeHandler>(new ProbeHandler("run"));
            }));

        StringAssert.Contains(error.Message, typeof(IProbeHandler).FullName!);
    }

    [TestMethod]
    public void UngatedHostEnumerable_IsVisibleFromEveryScope()
    {
        var hostHandler = new ProbeHandler("host");
        using var provider = Build(configuration => { }, services =>
            services.AddSingleton<IProbeHandler>(hostHandler));
        provider.UseVeloxDev();

        Assert.IsTrue(WorkflowServices.Root!.TryGet<IEnumerable<IProbeHandler>>(out var rootHandlers));
        Assert.AreSame(hostHandler, rootHandlers.Single());

        using var graph = WorkflowServices.CreateScope(WorkflowScopeKind.Graph);
        Assert.IsTrue(graph!.TryGet<IEnumerable<IProbeHandler>>(out var graphHandlers));
        Assert.AreSame(hostHandler, graphHandlers.Single());
    }

    private static ServiceProvider Build(
        Action<WorkflowServiceConfiguration> configure,
        Action<IServiceCollection>? hostServices = null)
    {
        var services = new ServiceCollection();
        services.AddVeloxDev(configure);
        hostServices?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private interface IProbeHandler
    {
        string Name { get; }
    }

    private sealed class ProbeHandler(string name) : IProbeHandler
    {
        public string Name { get; } = name;
    }
}
