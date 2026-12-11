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
public sealed class WorkflowCompileFacadeTests
{
    [TestCleanup]
    public void Cleanup() => WorkflowScopeDiagnostics.Reset();

    [TestMethod]
    public async Task CompileAsync_Tree_CompilesRegisteredEntries()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        var entry = Add(tree, new EntryTestNode());

        var graphs = await WorkflowEngine.CompileAsync(tree);

        Assert.IsTrue(graphs.Count > 0);
        Assert.IsNotNull(entry.CompileContext);
    }

    [TestMethod]
    public async Task CompileAsync_Tree_CompilesEveryRegisteredEntry()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        var first = Add(tree, new EntryTestNode());
        var second = Add(tree, new OtherEntryTestNode());

        var graphs = await WorkflowEngine.CompileAsync(tree);

        Assert.IsTrue(graphs.Count >= 2);
        Assert.IsNotNull(first.CompileContext);
        Assert.IsNotNull(second.CompileContext);
    }

    [TestMethod]
    public async Task CompileAsync_Tree_IgnoresEntryPointsOfOtherTrees()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        using var other = CreateTree(provider);
        var entry = Add(tree, new EntryTestNode());
        var otherEntry = Add(other, new OtherEntryTestNode());

        await WorkflowEngine.CompileAsync(tree);

        Assert.IsNotNull(entry.CompileContext);
        Assert.IsNull(otherEntry.CompileContext);
    }

    [TestMethod]
    public async Task CompileAsync_Tree_FollowsExplicitOpenAndClose()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        var entry = Add(tree, new EntryTestNode());

        Assert.IsTrue((await WorkflowEngine.CompileAsync(tree)).Count > 0);

        entry.CloseEntryPoint();
        await Assert.ThrowsExactlyAsync<WorkflowCompilationException>(
            () => WorkflowEngine.CompileAsync(tree));

        entry.OpenEntryPoint();
        Assert.IsTrue((await WorkflowEngine.CompileAsync(tree)).Count > 0);
    }

    [TestMethod]
    public async Task CompileAsync_Tree_FollowsParentChanges()
    {
        using var provider = BuildProvider();
        using var first = CreateTree(provider);
        using var second = CreateTree(provider);
        var entry = new EntryTestNode();

        var missing = await Assert.ThrowsExactlyAsync<WorkflowCompilationException>(
            () => WorkflowEngine.CompileAsync(first));
        Assert.AreEqual("EntryNotFound", missing.Errors[0].Code);

        entry.Parent = first;
        Assert.IsTrue((await WorkflowEngine.CompileAsync(first)).Count > 0);

        entry.Parent = second;
        var moved = await Assert.ThrowsExactlyAsync<WorkflowCompilationException>(
            () => WorkflowEngine.CompileAsync(first));
        Assert.AreEqual("EntryNotFound", moved.Errors[0].Code);
        Assert.IsTrue((await WorkflowEngine.CompileAsync(second)).Count > 0);
    }

    [TestMethod]
    public async Task CompileAsync_Tree_ThrowsEntryNotFound_WhenNoEntryPointIsRegistered()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        Add(tree, new PlainTestNode());

        var exception = await Assert.ThrowsExactlyAsync<WorkflowCompilationException>(
            () => WorkflowEngine.CompileAsync(tree));

        Assert.AreEqual(1, exception.Errors.Count);
        Assert.AreEqual("EntryNotFound", exception.Errors[0].Code);
    }

    [TestMethod]
    public async Task CompileAsync_Tree_SkipsClosedEntries()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        Add(tree, new ConditionalEntryNode());

        var exception = await Assert.ThrowsExactlyAsync<WorkflowCompilationException>(
            () => WorkflowEngine.CompileAsync(tree));

        Assert.AreEqual("EntryNotFound", exception.Errors[0].Code);
    }

    [TestMethod]
    public async Task CompileAsync_Nodes_CompilesOnlyEntryPointsInTheBatch()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        var entry = Add(tree, new EntryTestNode());
        var plain = Add(tree, new PlainTestNode());

        var graphs = await WorkflowEngine.CompileAsync(new INodeComponent[] { entry, plain });

        Assert.IsTrue(graphs.Count > 0);
        Assert.IsNotNull(entry.CompileContext);
    }

    [TestMethod]
    public async Task CompileAsync_Nodes_ThrowsEntryNotFound_WhenNoCandidateIsAnEntryPoint()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        var plain = Add(tree, new PlainTestNode());

        var exception = await Assert.ThrowsExactlyAsync<WorkflowCompilationException>(
            () => WorkflowEngine.CompileAsync(new INodeComponent[] { plain }));

        Assert.AreEqual("EntryNotFound", exception.Errors[0].Code);
    }

    [TestMethod]
    public async Task CompileAsync_Nodes_ThrowsEntryNotMounted()
    {
        var exception = await Assert.ThrowsExactlyAsync<WorkflowCompilationException>(
            () => WorkflowEngine.CompileAsync(new INodeComponent[] { new EntryTestNode() }));

        Assert.AreEqual(1, exception.Errors.Count);
        Assert.AreEqual("EntryNotMounted", exception.Errors[0].Code);
    }

    [TestMethod]
    public async Task ConfigureContext_RunsBeforeTheNodeReceivesIt()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        var entry = Add(tree, new EntryTestNode());

        await WorkflowEngine.CompileAsync(tree, new WorkflowCompileOptions
        {
            ConfigureContext = context => context.Order = 42,
        });

        Assert.IsNotNull(entry.CompileContext);
        Assert.AreEqual(42, entry.CompileContext!.Order);
    }

    [TestMethod]
    public async Task RouteKeyResolver_ReplacesTheCompileTimePayload()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        Add(tree, new RouterEntryNode());
        var calls = 0;

        await WorkflowEngine.CompileAsync(tree, new WorkflowCompileOptions
        {
            RouteKeyResolver = _ =>
            {
                calls++;
                return Task.FromResult<object?>("forced");
            },
        });

        Assert.IsTrue(calls >= 1,
            "the host resolver supplies the compile-time key (the PNFJ shape proof and the emission each ask it)");
    }

    [TestMethod]
    public async Task CompileAsync_WrapsCompilerFailures()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        Add(tree, new ThrowingRouterEntryNode());

        var exception = await Assert.ThrowsExactlyAsync<WorkflowCompilationException>(
            () => WorkflowEngine.CompileAsync(tree));

        Assert.AreEqual(1, exception.Errors.Count);
        Assert.AreEqual("CompileFailed", exception.Errors[0].Code);
        Assert.IsNotNull(exception.Errors[0].Inner);
    }

    [TestMethod]
    public async Task Registry_RegistersDerivedInstancesThroughTheBaseChain()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        var entry = Add(tree, new DerivedEntryNode());

        Assert.IsTrue(CompileEntryPointRegistry.Contains(entry));

        var graphs = await WorkflowEngine.CompileAsync(tree);
        Assert.IsTrue(graphs.Count > 0);
    }

    [TestMethod]
    public async Task Registry_RegistersAttributeLessSubclassesOfAnEntryBase()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        var entry = Add(tree, new EntryOnlySubclass());

        Assert.IsTrue(CompileEntryPointRegistry.Contains(entry));

        var graphs = await WorkflowEngine.CompileAsync(tree);
        Assert.IsTrue(graphs.Count > 0);
    }

    [TestMethod]
    public void Registry_RegistersGeneratedInstancesOnce()
    {
        var entry = new EntryTestNode();

        Assert.IsTrue(CompileEntryPointRegistry.Contains(entry));
        Assert.AreEqual(1, Count(entry));

        CompileEntryPointRegistry.Register(entry);
        Assert.AreEqual(1, Count(entry));
    }

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddVeloxDev(_ => { });
        return services.BuildServiceProvider();
    }

    private static TreeDefaultViewModel CreateTree(IServiceProvider provider)
    {
        var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        return tree;
    }

    private static T Add<T>(ITreeComponent tree, T node) where T : INodeComponent
    {
        tree.GetHelper().CreateNode(node);
        return node;
    }

    private static int Count(ICompileEntryPoint entry)
    {
        var count = 0;
        foreach (var candidate in CompileEntryPointRegistry.Snapshot())
        {
            if (ReferenceEquals(candidate, entry)) count++;
        }
        return count;
    }
}

[WorkflowBuilder.Node]
public partial class EntryTestNode : ICompileEntryPoint
{
    public EntryTestNode()
    {
        InitializeWorkflow();
        this.OpenEntryPoint();
    }

    public ICompileContext? CompileContext { get; private set; }

    partial void OnNodeCompiled(PipelineObservation observation)
        => CompileContext = observation.Compile;
}

[WorkflowBuilder.Node]
public partial class OtherEntryTestNode : ICompileEntryPoint
{
    public OtherEntryTestNode()
    {
        InitializeWorkflow();
        this.OpenEntryPoint();
    }

    public ICompileContext? CompileContext { get; private set; }

    partial void OnNodeCompiled(PipelineObservation observation)
        => CompileContext = observation.Compile;
}

[WorkflowBuilder.Node]
public partial class BaseEntryNode : ICompileEntryPoint
{
    public BaseEntryNode()
    {
        InitializeWorkflow();
        this.OpenEntryPoint();
    }
}

[WorkflowBuilder.Node]
public partial class DerivedEntryNode : BaseEntryNode
{
    public DerivedEntryNode() => InitializeWorkflow();
}

public partial class EntryOnlySubclass : BaseEntryNode
{
    public EntryOnlySubclass() => InitializeWorkflow();
}

[WorkflowBuilder.Node]
public partial class PlainTestNode
{
    public PlainTestNode() => InitializeWorkflow();
}

[WorkflowBuilder.Node]
public partial class ConditionalEntryNode : ICompileEntryPoint
{
    public ConditionalEntryNode() => InitializeWorkflow();
}

[WorkflowBuilder.Node]
public partial class RouterEntryNode : ICompileEntryPoint
{
    public RouterEntryNode()
    {
        InitializeWorkflow();
        this.OpenEntryPoint();
    }

    partial void OnProvideRouterContext(
        EngineSignalContext context,
        CancellationToken cancellationToken,
        ref AsyncSignalResult<RouteTable?> result)
        => result = AsyncSignalResult<RouteTable?>.From(new RouteTable());

    partial void OnCompileResolveRouteKey(
        EngineSignalContext context,
        CancellationToken cancellationToken,
        ref AsyncSignalResult<object?> result)
        => result = AsyncSignalResult<object?>.From("default");

    partial void OnRuntimeResolveRouteKey(
        EngineSignalContext context,
        CancellationToken cancellationToken,
        ref AsyncSignalResult<object?> result)
        => result = AsyncSignalResult<object?>.From("default");
}

[WorkflowBuilder.Node]
public partial class ThrowingRouterEntryNode : ICompileEntryPoint
{
    public ThrowingRouterEntryNode()
    {
        InitializeWorkflow();
        this.OpenEntryPoint();
    }

    partial void OnProvideRouterContext(
        EngineSignalContext context,
        CancellationToken cancellationToken,
        ref AsyncSignalResult<RouteTable?> result)
        => throw new InvalidOperationException("router failed");

    partial void OnCompileResolveRouteKey(
        EngineSignalContext context,
        CancellationToken cancellationToken,
        ref AsyncSignalResult<object?> result)
        => result = AsyncSignalResult<object?>.From((object?)null);
}
