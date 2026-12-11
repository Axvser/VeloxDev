using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection.Test;

/// <summary>
/// The topology-builder registration: both registration paths install the stateless singleton in the compile scope, and
/// a host registration in that scope replaces it for every plan compile.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PlanServiceRegistrationTests
{
    [TestCleanup]
    public void Cleanup() => WorkflowScopeDiagnostics.Reset();

    private sealed class RecordingTopologyBuilder : IGraphTopologyBuilder
    {
        public int Calls { get; private set; }

        public Task<IGraphTopology> BuildAsync(GraphTopologyRequest request, CancellationToken ct = default)
        {
            Calls++;
            return GraphTopologyBuilder.Instance.BuildAsync(request, ct);
        }
    }

    private static ServiceProvider BuildProvider(Action<WorkflowServiceConfiguration> configure)
    {
        var services = new ServiceCollection();
        services.AddVeloxDev(configure);
        return services.BuildServiceProvider();
    }

    private static TreeDefaultViewModel CreateTree(IServiceProvider provider, INodeComponent entry)
    {
        var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        tree.GetHelper().CreateNode(entry);
        return tree;
    }

    [TestMethod]
    public void DefaultRegistration_ResolvesTheSingletonFromTheCompileScope()
    {
        using var provider = BuildProvider(_ => { });
        var entry = new EntryTestNode();
        using var tree = CreateTree(provider, entry);

        var graphScope = ((IGraphServiceHost)tree).Services as IWorkflowServiceScope;
        using var compileScope = WorkflowScopeFactory.TryCreate(WorkflowScopeKind.Compile, graphScope);

        Assert.IsNotNull(compileScope);
        Assert.IsTrue(compileScope!.TryGet<IGraphTopologyBuilder>(out var builder));
        Assert.AreSame(GraphTopologyBuilder.Instance, builder);
    }

    [TestMethod]
    public async Task HostTopologyBuilder_ReplacesTheDefault_InTheCompileScope()
    {
        var builder = new RecordingTopologyBuilder();
        using var provider = BuildProvider(
            configuration => configuration.CompileTimeServices.AddSingleton<IGraphTopologyBuilder>(builder));
        var entry = new EntryTestNode();
        using var tree = CreateTree(provider, entry);

        var graphs = await WorkflowEngine.CompilePlanAsync(
            tree, new CompilePlanOptions { RequestedMode = GraphMode.Dag });

        Assert.HasCount(1, graphs);
        Assert.AreEqual(1, builder.Calls, "the host builder produced the topology for the plan compile");
    }

    [TestMethod]
    public async Task AbsentTopologyBuilder_FallsBackToTheConcreteDefault()
    {
        // 没有容器时 Compile scope 为 null；CompilerViewModel 必须回落到 GraphTopologyBuilder.Instance。
        using var tree = new TreeDefaultViewModel();
        var entry = new EntryTestNode();
        tree.GetHelper().CreateNode(entry);

        var graphs = await WorkflowEngine.CompilePlanAsync(
            tree, new CompilePlanOptions { RequestedMode = GraphMode.Dag });

        Assert.HasCount(1, graphs);
        Assert.AreEqual(GraphMode.Dag, graphs[0].Mode);
    }
}
