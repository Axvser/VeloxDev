using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection.Test;

[TestClass]
[DoNotParallelize]
public sealed class WorkflowDependencyInjectionTests
{
    [TestCleanup]
    public void Cleanup()
    {
        if (WorkflowServices.Detach() is IDisposable disposable)
            disposable.Dispose();
        WorkflowScopeDiagnostics.Reset();
    }

    [TestMethod]
    public void NoContainer_ContainerHelperFallsBackToStandardBehaviour()
    {
        WorkflowServices.Detach();
        var node = new NodeDefaultViewModel();

        Assert.IsInstanceOfType<ContainerNodeHelper>(node.GetHelper());
        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();
        Assert.IsNull(result);
    }

    [TestMethod]
    public void GraphScope_ResolvesTheRegisteredNodeBehaviour()
    {
        var behaviour = new RecordingBehaviour("root");
        using var provider = Build(services =>
        {
            services.AddSingleton<INodeReceiveBehavior>(behaviour);
        });
        WorkflowApp.Attach(provider);

        var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.AreEqual(behaviour.Marker, result);
        Assert.AreEqual(1, behaviour.Calls);
    }

    [TestMethod]
    public void GraphScopes_AreIsolated()
    {
        using var provider = Build(services =>
        {
            services.AddScoped<INodeReceiveBehavior>(_ => new RecordingBehaviour(Guid.NewGuid().ToString("N")));
        });
        WorkflowApp.Attach(provider);

        var first = CreateNodeInNewTree();
        var second = CreateNodeInNewTree();
        var firstResult = first.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();
        var secondResult = second.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.IsNotNull(firstResult);
        Assert.IsNotNull(secondResult);
        Assert.AreNotEqual(firstResult, secondResult);
    }

    [TestMethod]
    public void RunScope_PopulatesContextServicesAndExplicitValuesStillWin()
    {
        var store = new RecordingCheckpointStore();
        using var provider = Build(services =>
        {
            services.AddSingleton<IExecutionCheckpointStore>(store);
            services.AddSingleton(new WorkflowRuntimeOptions
            {
                MaxParallelBranches = 7,
                RunTimeout = TimeSpan.FromMinutes(3),
            });
        });
        WorkflowApp.Attach(provider);

        using var run = WorkflowApp.CreateRun();
        Assert.AreSame(store, run.Context.CheckpointStore);
        Assert.AreEqual(7, run.Context.MaxParallelBranches);
        Assert.AreEqual(TimeSpan.FromMinutes(3), run.Context.RunTimeout);

        run.Context.RunTimeout = TimeSpan.FromSeconds(9);
        Assert.AreEqual(TimeSpan.FromSeconds(9), run.Context.RunTimeout);
    }

    [TestMethod]
    public void RunScope_IsAChildOfTheTreesGraphScope()
    {
        using var provider = BuildConfigured(configuration =>
        {
            configuration.GraphServices.AddScoped<GraphScopedProbe>(_ => new GraphScopedProbe());
        });
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var graphScope = ((IGraphServiceHost)tree).Services!;
        Assert.IsTrue(graphScope.TryGet<GraphScopedProbe>(out var graphProbe));

        using var run = WorkflowApp.CreateRun(tree);
        Assert.IsTrue(run.Context.Services!.TryGet<GraphScopedProbe>(out var runProbe));
        Assert.AreSame(graphProbe, runProbe);
    }

    [TestMethod]
    public void CompileScope_IsVisibleToCompileTimeAwareNodes()
    {
        using var provider = Build(_ => { });
        WorkflowApp.Attach(provider);

        var start = new ProbeNode();
        var next = new ProbeNode();
        ProbeGraph.Wire(start, next);
        ProbeGraph.Compile(start);

        Assert.IsNotNull(start.CompileContext);
        Assert.IsNotNull(((ICompileServiceHost)start.CompileContext!).Services);
    }

    [TestMethod]
    public void GeneratedDefaultHelper_IsTheContainerHelper()
    {
        var node = new DefaultDiNode();
        Assert.IsInstanceOfType<ContainerNodeHelper>(node.GetHelper());
    }

    [TestMethod]
    public void ExplicitHelper_IsNotWrappedByContainerHelper()
    {
        var node = new ExplicitTestNode();
        Assert.IsInstanceOfType<ExplicitHelper>(node.GetHelper());
        Assert.IsNotInstanceOfType<ContainerNodeHelper>(node.GetHelper());
    }

    [TestMethod]
    public void ScopeKinds_AllowTheChain_AndRejectSiblings()
    {
        var store = new RecordingCheckpointStore();
        using var provider = BuildConfigured(configuration =>
        {
            configuration.RuntimeServices.AddSingleton<IExecutionCheckpointStore>(store);
            configuration.GraphServices.AddSingleton<INodeReceiveBehavior>(new RecordingBehaviour("graph"));
        });
        provider.UseVeloxDev();

        using var graph = WorkflowServices.CreateScope(WorkflowScopeKind.Graph);
        Assert.IsNotNull(graph);
        Assert.IsTrue(graph!.TryGet<INodeReceiveBehavior>(out _));
        Assert.ThrowsExactly<InvalidOperationException>(() => graph.TryGet<IExecutionCheckpointStore>(out _));

        using var run = WorkflowServices.CreateScope(WorkflowScopeKind.Runtime);
        Assert.IsNotNull(run);
        Assert.IsTrue(run!.TryGet<IExecutionCheckpointStore>(out var resolved));
        Assert.AreSame(store, resolved);
        Assert.IsTrue(run.TryGet<INodeReceiveBehavior>(out _));
    }

    [TestMethod]
    public void RunHandle_DisposesTheRuntimeScopeExactlyOnce()
    {
        using var provider = Build(_ => { });
        provider.UseVeloxDev();

        var run = WorkflowApp.CreateRun();
        run.Dispose();
        run.Dispose();
        Assert.AreEqual(1, WorkflowScopeDiagnostics.Snapshot.RuntimeDisposed);
    }

    [TestMethod]
    public void Tree_Dispose_ClosesAndDisposesTheGraphScopeExactlyOnce()
    {
        using var provider = Build(_ => { });
        provider.UseVeloxDev();
        WorkflowScopeDiagnostics.Reset();

        var tree = new TreeDefaultViewModel();
        _ = ((IGraphServiceHost)tree).Services;
        Assert.AreEqual(1, WorkflowScopeDiagnostics.Snapshot.GraphCreated);

        tree.Dispose();
        tree.Dispose();
        Assert.AreEqual(1, WorkflowScopeDiagnostics.Snapshot.GraphDisposed);
        Assert.AreEqual(0, WorkflowScopeDiagnostics.Snapshot.Live);
    }

    private static NodeDefaultViewModel CreateNodeInNewTree()
    {
        var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        return node;
    }

    private static ServiceProvider Build(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        services.AddVeloxDev();
        configure(services);
        return services.BuildServiceProvider();
    }

    private static ServiceProvider BuildConfigured(Action<WorkflowServiceConfiguration> configure)
    {
        var services = new ServiceCollection();
        services.AddVeloxDev(configure);
        return services.BuildServiceProvider();
    }

    private sealed class GraphScopedProbe
    {
    }

    private sealed class RecordingBehaviour(string marker) : INodeReceiveBehavior
    {
        public string Marker { get; } = marker;
        public int Calls { get; private set; }

        public Task<object?> ReceiveAsync(INodeHelper helper, ITaskContext context, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<object?>(Marker);
        }
    }

    private sealed class RecordingCheckpointStore : IExecutionCheckpointStore
    {
        public Task SaveAsync(ExecutionCheckpoint checkpoint, CancellationToken ct) => Task.CompletedTask;

        public Task<ExecutionCheckpoint?> LoadAsync(CancellationToken ct) => Task.FromResult<ExecutionCheckpoint?>(null);
    }
}

[WorkflowBuilder.Node<ExplicitHelper>]
public partial class ExplicitTestNode
{
    public ExplicitTestNode() => InitializeWorkflow();
}

[WorkflowBuilder.Node]
public partial class DefaultDiNode
{
    public int BindingCreated { get; private set; }
    public int BindingChanged { get; private set; }
    public DefaultDiNode() => InitializeWorkflow();
    partial void OnBindingCreated(IGraphBinding binding) => BindingCreated++;
    partial void OnGraphBindingChanged(IGraphBinding binding, IGraphServiceHost? host, int generation) => BindingChanged++;
}

public sealed class ExplicitHelper : NodeHelper<INodeComponent>
{
}
