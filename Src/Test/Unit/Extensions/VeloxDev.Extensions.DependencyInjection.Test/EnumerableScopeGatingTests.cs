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
    public void Cleanup() => WorkflowScopeDiagnostics.Reset();

    [TestMethod]
    public void GraphOnlyHandler_IsHiddenFromTheApplicationRoot()
    {
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IProbeHandler>(new ProbeHandler("graph")));

        var root = RootOf(provider);
        Assert.IsTrue(root.TryGet<IEnumerable<IProbeHandler>>(out var handlers));
        Assert.AreEqual(0, handlers.Count());
    }

    [TestMethod]
    public void GraphOnlyHandler_IsVisibleInGraphAndRun()
    {
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IProbeHandler>(new ProbeHandler("graph")));

        using var graph = RootOf(provider).CreateScope(WorkflowScopeKind.Graph);
        Assert.IsTrue(graph.TryGet<IEnumerable<IProbeHandler>>(out var graphHandlers));
        var graphHandler = graphHandlers.Single();

        using var run = graph.CreateScope(WorkflowScopeKind.Runtime);
        Assert.IsTrue(run.TryGet<IEnumerable<IProbeHandler>>(out var runHandlers));
        Assert.AreSame(graphHandler, runHandlers.Single());
    }

    [TestMethod]
    public void RuntimeOnlyHandler_IsHiddenFromGraphAndVisibleInRun()
    {
        using var provider = Build(configuration =>
            configuration.RuntimeServices.AddSingleton<IProbeHandler>(new ProbeHandler("run")));

        using var graph = RootOf(provider).CreateScope(WorkflowScopeKind.Graph);
        Assert.IsTrue(graph.TryGet<IEnumerable<IProbeHandler>>(out var graphHandlers));
        Assert.AreEqual(0, graphHandlers.Count());

        using var run = graph.CreateScope(WorkflowScopeKind.Runtime);
        Assert.IsTrue(run.TryGet<IEnumerable<IProbeHandler>>(out var runHandlers));
        Assert.AreEqual("run", runHandlers.Single().Name);
    }

    [TestMethod]
    public void CompileOnlyHandler_IsHiddenFromGraphAndRun()
    {
        using var provider = Build(configuration =>
            configuration.CompileTimeServices.AddSingleton<IProbeHandler>(new ProbeHandler("compile")));

        using var graph = RootOf(provider).CreateScope(WorkflowScopeKind.Graph);
        Assert.IsTrue(graph.TryGet<IEnumerable<IProbeHandler>>(out var graphHandlers));
        Assert.AreEqual(0, graphHandlers.Count());

        using var run = graph.CreateScope(WorkflowScopeKind.Runtime);
        Assert.IsTrue(run.TryGet<IEnumerable<IProbeHandler>>(out var runHandlers));
        Assert.AreEqual(0, runHandlers.Count());

        using var compile = graph.CreateScope(WorkflowScopeKind.Compile);
        Assert.IsTrue(compile.TryGet<IEnumerable<IProbeHandler>>(out var compileHandlers));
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

        using var graph = RootOf(provider).CreateScope(WorkflowScopeKind.Graph);
        Assert.IsTrue(graph.TryGet<IEnumerable<IProbeHandler>>(out var handlers));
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

        var root = RootOf(provider);
        Assert.IsTrue(root.TryGet<IEnumerable<IProbeHandler>>(out var rootHandlers));
        Assert.AreSame(hostHandler, rootHandlers.Single());

        using var graph = root.CreateScope(WorkflowScopeKind.Graph);
        Assert.IsTrue(graph.TryGet<IEnumerable<IProbeHandler>>(out var graphHandlers));
        Assert.AreSame(hostHandler, graphHandlers.Single());
    }

    [TestMethod]
    public void CallingAddVeloxDevTwice_SharesOneKindMap()
    {
        var services = new ServiceCollection();
        services.AddVeloxDev(configuration =>
            configuration.GraphServices.AddSingleton<IProbeHandler>(new ProbeHandler("graph")));
        services.AddVeloxDev(configuration =>
            configuration.RuntimeServices.AddSingleton<IRunProbe>(new RunProbe()));

        Assert.AreEqual(1, services.Count(descriptor => descriptor.ServiceType == typeof(WorkflowServiceKindMap)));
        Assert.AreEqual(1, services.Count(descriptor => descriptor.ServiceType == typeof(IWorkflowServiceRoot)));

        using var provider = services.BuildServiceProvider();
        var root = RootOf(provider);
        using var application = root.CreateScope(WorkflowScopeKind.Application);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
        {
            application.TryGet<IProbeHandler>(out _);
        });
        using var graph = root.CreateScope(WorkflowScopeKind.Graph);
        using var run = graph.CreateScope(WorkflowScopeKind.Runtime);
        Assert.IsTrue(run.TryGet<IProbeHandler>(out _));
        Assert.IsTrue(run.TryGet<IRunProbe>(out _));
    }

    private static IWorkflowServiceRoot RootOf(IServiceProvider provider)
        => provider.GetRequiredService<IWorkflowServiceRoot>();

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

    private interface IRunProbe
    {
    }

    private sealed class RunProbe : IRunProbe
    {
    }
}
