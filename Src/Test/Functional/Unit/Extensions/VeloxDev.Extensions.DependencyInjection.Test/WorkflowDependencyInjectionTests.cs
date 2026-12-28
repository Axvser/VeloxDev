using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Snapshots;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Extensions.DependencyInjection.Test;

[TestClass]
[DoNotParallelize]
public sealed class WorkflowDependencyInjectionTests
{
    [TestCleanup]
    public void Cleanup() => WorkflowScopeDiagnostics.Reset();

    [TestMethod]
    public void NoContainer_ContainerHelperFallsBackToStandardBehaviour()
    {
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

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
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

        var first = CreateNodeInNewTree(provider);
        var second = CreateNodeInNewTree(provider);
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
            services.AddSingleton(new RuntimeOptions
            {
                MaxParallelBranches = 7,
                RunTimeout = TimeSpan.FromMinutes(3),
            });
        });

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);

        using var run = WorkflowRunContext.Create(tree);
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

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        var graphScope = ((IGraphServiceHost)tree).Services!;
        Assert.IsTrue(graphScope.TryGet<GraphScopedProbe>(out var graphProbe));

        using var run = WorkflowRunContext.Create(tree);
        Assert.IsTrue(run.Context.Services!.TryGet<GraphScopedProbe>(out var runProbe));
        Assert.AreSame(graphProbe, runProbe);
    }

    [TestMethod]
    public async Task CompileScope_IsVisibleToCompileTimeAwareNodes()
    {
        using var provider = Build(_ => { });
        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);

        var entry = new EntryTestNode();
        tree.GetHelper().CreateNode(entry);
        await WorkflowEngine.CompileAsync(tree);

        Assert.IsNotNull(entry.CompileContext);
        Assert.IsNotNull(((ICompileServiceHost)entry.CompileContext!).Services);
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

        using var graph = provider.GetRequiredService<IWorkflowServiceRoot>().CreateScope(WorkflowScopeKind.Graph);
        Assert.IsTrue(graph.TryGet<INodeReceiveBehavior>(out _));
        Assert.ThrowsExactly<InvalidOperationException>(() => graph.TryGet<IExecutionCheckpointStore>(out _));

        using var run = graph.CreateScope(WorkflowScopeKind.Runtime);
        Assert.IsTrue(run.TryGet<IExecutionCheckpointStore>(out var resolved));
        Assert.AreSame(store, resolved);
        Assert.IsTrue(run.TryGet<INodeReceiveBehavior>(out _));
    }

    [TestMethod]
    public void RunHandle_DisposesTheRuntimeScopeExactlyOnce()
    {
        using var provider = Build(_ => { });
        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);

        var run = WorkflowRunContext.Create(tree);
        run.Dispose();
        run.Dispose();
        Assert.AreEqual(1, WorkflowScopeDiagnostics.Snapshot.RuntimeDisposed);
    }

    [TestMethod]
    public void RunScope_NodeLookupsSeeRuntimeAndGraphServices()
    {
        var graphProbe = new GraphScopedProbe();
        var runtimeProbe = new RuntimeScopedProbe();
        using var provider = BuildConfigured(configuration =>
        {
            configuration.GraphServices.AddSingleton(graphProbe);
            configuration.RuntimeServices.AddSingleton(runtimeProbe);
        });

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        using var run = WorkflowRunContext.Create(tree);
        var services = ((IRunServiceHost)run.Context).Services;
        Assert.IsNotNull(services);

        Assert.IsTrue(services.TryGet<GraphScopedProbe>(out var resolvedGraph), "the run scope reaches its graph parent");
        Assert.AreSame(graphProbe, resolvedGraph);
        Assert.IsTrue(services.TryGet<RuntimeScopedProbe>(out var resolvedRuntime), "and its own runtime registrations");
        Assert.AreSame(runtimeProbe, resolvedRuntime);
    }

    [TestMethod]
    public void ReplacingServices_DoesNotMakeTheRunDisposeAScopeItDidNotCreate()
    {
        // The CLI used to put the tree's graph scope into context.Services. The run still owns the run scope,
        // so disposing it must release that scope — never the longer-lived graph scope a host put there.
        WorkflowScopeDiagnostics.Reset();
        using var provider = BuildConfigured(configuration =>
            configuration.GraphServices.AddSingleton<GraphScopedProbe>(_ => new GraphScopedProbe()));
        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        var graphScope = ((IGraphServiceHost)tree).Services!;
        Assert.IsTrue(graphScope.TryGet<GraphScopedProbe>(out _));

        var run = WorkflowRunContext.Create(tree);
        run.Context.Services = graphScope;   // a host session configuration replacing the service view
        run.Dispose();

        Assert.AreEqual(1, WorkflowScopeDiagnostics.Snapshot.RuntimeDisposed, "the run scope it created is released");
        Assert.AreEqual(0, WorkflowScopeDiagnostics.Snapshot.GraphDisposed, "the graph scope outlives the run");
        Assert.IsTrue(graphScope.TryGet<GraphScopedProbe>(out _), "and remains usable after the run");
    }

    [TestMethod]
    public void Tree_Dispose_ClosesAndDisposesTheGraphScopeExactlyOnce()
    {
        using var provider = Build(_ => { });
        WorkflowScopeDiagnostics.Reset();
        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        _ = ((IGraphServiceHost)tree).Services;

        Assert.AreEqual(1, WorkflowScopeDiagnostics.Snapshot.GraphCreated);

        tree.Dispose();
        tree.Dispose();
        Assert.AreEqual(1, WorkflowScopeDiagnostics.Snapshot.GraphDisposed);
        Assert.AreEqual(0, WorkflowScopeDiagnostics.Snapshot.Live);
    }

    private static NodeDefaultViewModel CreateNodeInNewTree(IServiceProvider provider)
    {
        var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        return node;
    }

    [TestMethod]
    public void RunScope_PopulatesEveryCapabilityAndOption()
    {
        var gate = new GateProbe();
        var observer = new ObserverProbe();
        var retry = new RetryProbe();
        var sink = new ErrorSinkProbe();
        var compensation = new CompensationProbe();
        var store = new RecordingCheckpointStore();
        var writer = new LogWriterProbe();
        var timeoutPolicy = new TimeoutPolicyProbe();
        Func<IRuntimeContext, INodeComponent, INodeComponent?> redirect = (_, node) => node;
        var order = new List<string>();

        using var provider = BuildConfigured(configuration =>
        {
            configuration.RuntimeServices.AddSingleton<IExecutionGate>(gate);
            configuration.RuntimeServices.AddSingleton<IExecutionObserver>(observer);
            configuration.RuntimeServices.AddSingleton<INodeRetryPolicy>(retry);
            configuration.RuntimeServices.AddSingleton<IExecutionErrorSink>(sink);
            configuration.RuntimeServices.AddSingleton<IExecutionCompensation>(compensation);
            configuration.RuntimeServices.AddSingleton<IExecutionCheckpointStore>(store);
            configuration.RuntimeServices.AddSingleton(new RuntimeOptions
            {
                MaxParallelBranches = 3,
                RunTimeout = TimeSpan.FromMinutes(2),
                NodeTimeout = TimeSpan.FromSeconds(30),
                NodeTimeoutPolicy = timeoutPolicy,
                LogWriter = writer,
                MaxRetainedLogs = 5,
                HostRedirect = redirect,
            });
            configuration.RuntimeServices.AddSingleton<IRuntimeContextConfigurator>(
                new ConfiguratorProbe("first", order));
            configuration.RuntimeServices.AddSingleton<IRuntimeContextConfigurator>(
                new ConfiguratorProbe("second", order));
        });

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        using var run = WorkflowRunContext.Create(tree);

        Assert.AreSame(gate, run.Context.ExecutionGate);
        Assert.AreSame(observer, run.Context.Observer);
        Assert.AreSame(retry, run.Context.RetryPolicy);
        Assert.AreSame(sink, run.Context.ErrorSink);
        Assert.AreSame(compensation, run.Context.Compensation);
        Assert.AreSame(store, run.Context.CheckpointStore);
        Assert.AreEqual(3, run.Context.MaxParallelBranches);
        Assert.AreEqual(TimeSpan.FromMinutes(2), run.Context.RunTimeout);
        Assert.AreEqual(TimeSpan.FromSeconds(30), run.Context.NodeTimeout);
        Assert.AreSame(timeoutPolicy, run.Context.NodeTimeoutPolicy);
        Assert.AreSame(writer, run.Context.LogWriter);
        Assert.AreEqual(5, run.Context.MaxRetainedLogs);
        Assert.AreSame(redirect, run.Context.HostRedirect);
        CollectionAssert.AreEqual(new[] { "first:run", "second:run" }, order);
    }

    [TestMethod]
    public void RunScope_BuildsTheTransactionCoordinatorFromStoreAndOptions()
    {
        var store = new InMemoryTransactionStore();
        var resolver = new ResourceResolverProbe(new TransactionResourceProbe("r"));
        using var provider = BuildConfigured(configuration =>
        {
            configuration.RuntimeServices.AddSingleton<ITransactionStore>(store);
            configuration.RuntimeServices.AddSingleton(new TransactionOptions { Enabled = true });
            configuration.RuntimeServices.AddSingleton<ITransactionResourceResolver>(resolver);
        });

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        using var run = WorkflowRunContext.Create(tree);

        Assert.IsTrue(run.Context.TransactionsEnabled, "an enabled option plus a store turns 2PC on for the run");
        Assert.IsNotNull(run.Context.Transactions, "the coordinator is built into context.Transactions");
    }

    [TestMethod]
    public async Task RunScope_PassesTheResolverIntoTheTransactionCoordinator()
    {
        var store = new InMemoryTransactionStore();
        var resource = new TransactionResourceProbe("r");
        var resolver = new ResourceResolverProbe(resource);
        using var provider = BuildConfigured(configuration =>
        {
            configuration.RuntimeServices.AddSingleton<ITransactionStore>(store);
            configuration.RuntimeServices.AddSingleton(new TransactionOptions { Enabled = true });
            configuration.RuntimeServices.AddSingleton<ITransactionResourceResolver>(resolver);
        });

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        using var run = WorkflowRunContext.Create(tree);
        Assert.IsNotNull(run.Context.Transactions);

        // A durable decision left behind by an earlier process: recovery can only finish it through the
        // resolver, so a successful commit proves the resolver reached the coordinator.
        await store.SaveAsync(
            new TransactionRecord
            {
                TransactionId = "tx",
                RunId = "run",
                IdempotencyKey = "run:0:0:1",
                NodeKey = "ProbeNode#0",
                State = TransactionState.Committing,
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow,
                Resources = [new TransactionResourceRecord { ResourceId = "r", PrepareOrder = 0 }],
            },
            CancellationToken.None);

        var report = await run.Context.Transactions.RecoverAsync("run", CancellationToken.None);

        Assert.AreEqual(1, report.Committed.Count);
        Assert.AreEqual(1, resource.Commits, "the record's resource was committed through the resolver");
        Assert.AreEqual(1, resolver.Calls);
    }

    [TestMethod]
    public void RunScope_KeepsTransactionsOffWithoutAnEnabledOptionAndStore()
    {
        using (var disabled = BuildConfigured(configuration =>
               {
                   configuration.RuntimeServices.AddSingleton<ITransactionStore>(new InMemoryTransactionStore());
                   configuration.RuntimeServices.AddSingleton(new TransactionOptions { Enabled = false });
               }))
        using (var tree = new TreeDefaultViewModel())
        {
            tree.Services(disabled);
            using var run = WorkflowRunContext.Create(tree);
            Assert.IsFalse(run.Context.TransactionsEnabled, "an option that is not enabled is a no-op");
            Assert.IsNull(run.Context.Transactions);
        }

        using (var missingStore = BuildConfigured(configuration =>
               {
                   configuration.RuntimeServices.AddSingleton(new TransactionOptions { Enabled = true });
               }))
        using (var tree = new TreeDefaultViewModel())
        {
            tree.Services(missingStore);
            using var run = WorkflowRunContext.Create(tree);
            Assert.IsFalse(run.Context.TransactionsEnabled, "enabled without a store keeps at-least-once behaviour");
            Assert.IsNull(run.Context.Transactions);
        }
    }

    [TestMethod]
    public void GraphScope_HostComponentFactoryRegistrationWins()
    {
        var factory = new ComponentFactoryProbe();
        using var provider = BuildConfigured(configuration =>
            configuration.GraphServices.AddSingleton<IComponentFactory>(factory));

        using var graph = provider.GetRequiredService<IWorkflowServiceRoot>().CreateScope(WorkflowScopeKind.Graph);

        Assert.IsTrue(graph.TryGet<IComponentFactory>(out var resolved));
        Assert.AreSame(factory, resolved, "the host's Graph-scope factory replaces the default");
    }

    private static ServiceProvider Build(Action<IServiceCollection> configure)    {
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

    private sealed class RuntimeScopedProbe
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

    private sealed class GateProbe : IExecutionGate
    {
        public Task WaitAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ObserverProbe : IExecutionObserver
    {
        public Task OnObservedAsync(ExecutionObservation observation, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class RetryProbe : INodeRetryPolicy
    {
        public Task<TimeSpan?> NextRetryAsync(NodeFailure failure, CancellationToken cancellationToken)
            => Task.FromResult<TimeSpan?>(null);
    }

    private sealed class ErrorSinkProbe : IExecutionErrorSink
    {
        public Task OnErrorAsync(ExecutionError error, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class CompensationProbe : IExecutionCompensation
    {
        public Task CompensateAsync(NodeCompensation compensation, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class LogWriterProbe : ILogWriter
    {
        public void Write(string line)
        {
        }
    }

    private sealed class TimeoutPolicyProbe : INodeTimeoutPolicy
    {
        public TimeSpan? TimeoutFor(INodeComponent node, IRuntimeContext context) => TimeSpan.FromSeconds(1);
    }

    private sealed class ConfiguratorProbe(string name, List<string> order) : IRuntimeContextConfigurator
    {
        public void Configure(RuntimeContext context)
            => order.Add($"{name}:{(context.Services is null ? "none" : "run")}");
    }

    private sealed class TransactionResourceProbe(string id) : IEnlistableResource
    {
        public string ResourceId { get; } = id;
        public int Commits { get; private set; }
        public int Rollbacks { get; private set; }

        public Task PrepareAsync(TransactionContext context, CancellationToken ct) => Task.CompletedTask;

        public Task CommitAsync(TransactionContext context, CancellationToken ct)
        {
            Commits++;
            return Task.CompletedTask;
        }

        public Task RollbackAsync(TransactionContext context, CancellationToken ct)
        {
            Rollbacks++;
            return Task.CompletedTask;
        }
    }

    private sealed class ResourceResolverProbe(IEnlistableResource resource) : ITransactionResourceResolver
    {
        public int Calls { get; private set; }

        public IEnlistableResource? Resolve(string resourceId)
        {
            Calls++;
            return string.Equals(resourceId, resource.ResourceId, StringComparison.Ordinal) ? resource : null;
        }
    }

    private sealed class ComponentFactoryProbe : IComponentFactory
    {
        public bool CanCreate(string typeKey) => false;
        public INodeComponent CreateNode(string typeKey) => throw new NotSupportedException();
        public ISlotComponent CreateSlot(string typeKey) => throw new NotSupportedException();
        public ILinkComponent CreateLink(string typeKey) => throw new NotSupportedException();
        public ITreeComponent CreateTree(string typeKey) => throw new NotSupportedException();
        public INodeHelper? CreateNodeHelper(INodeComponent node, string? helperTypeKey) => null;
        public ISlotHelper? CreateSlotHelper(ISlotComponent slot, string? helperTypeKey) => null;
        public ILinkHelper? CreateLinkHelper(ILinkComponent link, string? helperTypeKey) => null;
        public ITreeHelper? CreateTreeHelper(ITreeComponent tree, string? helperTypeKey) => null;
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
