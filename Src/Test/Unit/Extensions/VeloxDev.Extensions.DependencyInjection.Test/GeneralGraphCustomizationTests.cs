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

/// <summary>
/// The general path resolves its seams from the existing scope kinds: a host-registered factory/compiler/executor
/// or policy replaces the built-in one, and the run context carries the resolved driver, executor and policies.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class GeneralGraphCustomizationTests
{
    [TestCleanup]
    public void Cleanup() => WorkflowScopeDiagnostics.Reset();

    private sealed class RecordingCompiler : IPlanCompiler
    {
        private readonly IPlanCompiler _inner = new CompilerViewModel();

        public int Calls { get; private set; }

        public Task<CompiledGraph> CompileAsync(CompilePlanRequest request, CancellationToken ct = default)
        {
            Calls++;
            return _inner.CompileAsync(request, ct);
        }
    }

    private sealed class RecordingCompilerFactory : IPlanCompilerFactory
    {
        public RecordingCompiler Compiler { get; } = new();

        public int Creates { get; private set; }

        public IPlanCompiler Create()
        {
            Creates++;
            return Compiler;
        }
    }

    private sealed class RecordingExecutor : IPlanExecutor
    {
        private readonly IPlanExecutor _inner;

        public RecordingExecutor(INodeDriver driver) => _inner = new GeneralGraphExecutor(driver);

        public int Calls { get; private set; }

        public Task<RunOutcome> ExecuteAsync(
            IExecutionPlan plan, IRuntimeContext context, CancellationToken ct, ExecutionCheckpoint? resumeFrom = null)
        {
            Calls++;
            return _inner.ExecuteAsync(plan, context, ct, resumeFrom);
        }
    }

    private sealed class RecordingExecutorFactory : IPlanExecutorFactory
    {
        public RecordingExecutor? Executor { get; private set; }

        public int Creates { get; private set; }

        public IPlanExecutor Create(INodeDriver driver)
        {
            Creates++;
            return Executor = new RecordingExecutor(driver);
        }
    }

    private sealed class RecordingDriver : INodeDriver
    {
        public int Calls { get; private set; }

        public Task<NodeDriveResult> DriveAsync(
            INodeComponent node, INodeComponent? entry, IRuntimeContext context, NodePlan? plan, CancellationToken ct)
        {
            Calls++;
            return DefaultNodeDriver.Instance.DriveAsync(node, entry, context, plan, ct);
        }
    }

    private sealed class RecordingAnalyzer : IGraphAnalyzer
    {
        private readonly GraphMode? _forcedMode;

        public RecordingAnalyzer(GraphMode? forcedMode = null) => _forcedMode = forcedMode;

        public int Calls { get; private set; }

        public GraphAnalysis Analyze(IGraphTopology topology, WorkflowCompileOptions? options = null)
        {
            Calls++;
            var baseline = GraphAnalyzer.Analyze(topology, options);
            if (_forcedMode is not { } mode) return baseline;

            return new GraphAnalysis(
                topology,
                mode,
                mode == GraphMode.Cyclic ? GraphShape.Cyclic : GraphShape.SeriesParallel,
                baseline.Components,
                baseline.Diagnostics);
        }
    }

    private sealed class FixedJoinPolicy : IJoinPolicy
    {
        public JoinDecision Decide(in JoinContext context) => new(JoinOutcome.Wait);
    }

    private sealed class FixedLoopPolicy : ILoopPolicy
    {
        public LoopDecision Decide(in LoopContext context) => new(LoopDecisionKind.Continue);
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
    public async Task CompileScope_PlanCompilerFactory_ReplacesTheBuiltInCompiler()
    {
        var factory = new RecordingCompilerFactory();
        using var provider = BuildProvider(configuration =>
            configuration.CompileTimeServices.AddSingleton<IPlanCompilerFactory>(factory));
        var entry = new EntryTestNode();
        using var tree = CreateTree(provider, entry);

        var graphs = await WorkflowEngine.CompileAsync(
            tree, new WorkflowCompileOptions { RequestedMode = GraphMode.Dag });

        Assert.HasCount(1, graphs);
        Assert.AreEqual(GraphMode.Dag, graphs[0].Mode);
        Assert.AreEqual(1, factory.Creates, "the host factory created the compiler");
        Assert.AreEqual(1, factory.Compiler.Calls, "the host compiler performed the compilation");
    }

    [TestMethod]
    public async Task CompileScope_Analyzer_ReplacesTheBuiltInAnalyzer()
    {
        var analyzer = new RecordingAnalyzer();
        using var provider = BuildProvider(configuration =>
            configuration.CompileTimeServices.AddSingleton<IGraphAnalyzer>(analyzer));
        var entry = new EntryTestNode();
        using var tree = CreateTree(provider, entry);

        var graphs = await WorkflowEngine.CompileAsync(
            tree, new WorkflowCompileOptions { RequestedMode = GraphMode.Dag });

        Assert.HasCount(1, graphs);
        Assert.AreEqual(1, analyzer.Calls, "the host analyzer performed the shape analysis");
    }

    [TestMethod]
    public async Task CompileScope_Analyzer_DecidesTheAutomaticMode()
    {
        var analyzer = new RecordingAnalyzer(GraphMode.SeriesParallel);
        using var provider = BuildProvider(configuration =>
            configuration.CompileTimeServices.AddSingleton<IGraphAnalyzer>(analyzer));
        var entry = new EntryTestNode();
        using var tree = CreateTree(provider, entry);

        var graphs = await WorkflowEngine.CompileAsync(tree, new WorkflowCompileOptions());

        Assert.HasCount(1, graphs);
        Assert.AreEqual(GraphMode.SeriesParallel, graphs[0].Mode,
            "the analyzer's mode, not the built-in PNFJ result, selects the plan channel");
        Assert.AreEqual(1, analyzer.Calls);
    }

    [TestMethod]
    public async Task CompileScope_CompiledGraphCarriesInspectablePlanEntries()
    {
        using var provider = BuildProvider(_ => { });
        var entry = new EntryTestNode();
        using var tree = CreateTree(provider, entry);

        var graph = (await WorkflowEngine.CompileAsync(
            tree, new WorkflowCompileOptions { RequestedMode = GraphMode.Dag }))[0];

        Assert.IsNotNull(graph.Plan, "the compiled graph carries its plan");
        Assert.IsTrue(graph.TryGetNodePlan(entry, out var plan), "the entry has a node plan");
        Assert.IsNotNull(plan);
        Assert.AreEqual(0, plan!.Order);
        Assert.IsTrue(graph.TryGetCompileInfo(entry, out var info), "the entry has compile identity");
        Assert.IsNotNull(info);
    }

    [TestMethod]
    public async Task CompileScope_APlanCompiler_BeatsTheFactory()
    {
        var compiler = new RecordingCompiler();
        var factory = new RecordingCompilerFactory();
        using var provider = BuildProvider(configuration =>
        {
            configuration.CompileTimeServices.AddSingleton<IPlanCompiler>(compiler);
            configuration.CompileTimeServices.AddSingleton<IPlanCompilerFactory>(factory);
        });
        var entry = new EntryTestNode();
        using var tree = CreateTree(provider, entry);

        var graphs = await WorkflowEngine.CompileAsync(
            tree, new WorkflowCompileOptions { RequestedMode = GraphMode.Dag });

        Assert.HasCount(1, graphs);
        Assert.AreEqual(1, compiler.Calls, "a directly registered compiler wins over the factory");
        Assert.AreEqual(0, factory.Creates, "the compiler factory is not consulted when IPlanCompiler is registered");
    }

    [TestMethod]
    public async Task RuntimeScope_APlanExecutor_BeatsTheFactory()
    {
        var executor = new RecordingExecutor(DefaultNodeDriver.Instance);
        var factory = new RecordingExecutorFactory();
        using var provider = BuildProvider(configuration =>
        {
            configuration.RuntimeServices.AddSingleton<IPlanExecutor>(executor);
            configuration.RuntimeServices.AddSingleton<IPlanExecutorFactory>(factory);
        });
        var entry = new EntryTestNode();
        using var tree = CreateTree(provider, entry);

        var graph = (await WorkflowEngine.CompileAsync(
            tree, new WorkflowCompileOptions { RequestedMode = GraphMode.Dag }))[0];

        using var run = WorkflowRunContext.Create(tree);
        Assert.AreSame(executor, run.Context.PlanExecutor, "a directly registered executor wins over the factory");
        Assert.AreEqual(0, factory.Creates, "the executor factory is not consulted when IPlanExecutor is registered");

        await new RuntimeEngine().RunAsync(graph, run.Context, CancellationToken.None);

        Assert.AreEqual("Completed", run.Context.Status);
        Assert.AreEqual(1, executor.Calls);
    }

    [TestMethod]
    public async Task RuntimeScope_PlanExecutorFactory_ReplacesTheBuiltInExecutor()
    {
        var factory = new RecordingExecutorFactory();
        using var provider = BuildProvider(configuration =>
            configuration.RuntimeServices.AddSingleton<IPlanExecutorFactory>(factory));
        var entry = new EntryTestNode();
        using var tree = CreateTree(provider, entry);

        var graph = (await WorkflowEngine.CompileAsync(
            tree, new WorkflowCompileOptions { RequestedMode = GraphMode.Dag }))[0];

        using var run = WorkflowRunContext.Create(tree);
        Assert.IsNotNull(factory.Executor, "the factory ran while the run scope was built");
        Assert.AreSame(factory.Executor, run.Context.PlanExecutor, "the run context carries the resolved executor");

        await new RuntimeEngine().RunAsync(graph, run.Context, CancellationToken.None);

        Assert.AreEqual("Completed", run.Context.Status);
        Assert.AreEqual(1, factory.Executor!.Calls, "the host executor drove the plan");
    }

    [TestMethod]
    public async Task RuntimeScope_NodeDriver_ReplacesTheBuiltInDriver()
    {
        var driver = new RecordingDriver();
        using var provider = BuildProvider(configuration =>
            configuration.RuntimeServices.AddSingleton<INodeDriver>(driver));
        var entry = new EntryTestNode();
        using var tree = CreateTree(provider, entry);

        var graph = (await WorkflowEngine.CompileAsync(
            tree, new WorkflowCompileOptions { RequestedMode = GraphMode.Dag }))[0];

        using var run = WorkflowRunContext.Create(tree);
        Assert.AreSame(driver, run.Context.NodeDriver, "the run context carries the resolved driver");

        await new RuntimeEngine().RunAsync(graph, run.Context, CancellationToken.None);

        Assert.AreEqual("Completed", run.Context.Status);
        Assert.IsTrue(driver.Calls > 0, "the plan executor drove nodes through the host driver");
    }

    [TestMethod]
    public void RuntimeScope_JoinAndLoopPolicies_AreResolvedIntoTheContext()
    {
        var join = new FixedJoinPolicy();
        var loop = new FixedLoopPolicy();
        using var provider = BuildProvider(configuration =>
        {
            configuration.RuntimeServices.AddSingleton<IJoinPolicy>(join);
            configuration.RuntimeServices.AddSingleton<ILoopPolicy>(loop);
        });
        var entry = new EntryTestNode();
        using var tree = CreateTree(provider, entry);

        using var run = WorkflowRunContext.Create(tree);

        Assert.AreSame(join, run.Context.JoinPolicy);
        Assert.AreSame(loop, run.Context.LoopPolicy);
    }
}
