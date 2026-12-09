using System;
using System.Collections.Generic;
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
    public async Task CompileAsync_Tree_CachesEntryPointUntilNotified()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        var entry = Add(tree, new CountingEntryNode());

        await WorkflowEngine.CompileAsync(tree);
        Assert.AreEqual(1, entry.Calls);

        await WorkflowEngine.CompileAsync(tree);
        Assert.AreEqual(1, entry.Calls);

        entry.Value = false;
        await CompileEntryPointRegistry.NotifyChangedAsync(entry);
        Assert.AreEqual(2, entry.Calls);

        await Assert.ThrowsExactlyAsync<WorkflowCompilationException>(
            () => WorkflowEngine.CompileAsync(tree));
        Assert.AreEqual(2, entry.Calls);

        entry.Value = true;
        await CompileEntryPointRegistry.NotifyChangedAsync(entry);
        Assert.AreEqual(3, entry.Calls);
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
    public async Task CompileAsync_Tree_SkipsEntriesWhoseIsEntryPointIsFalse()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        Add(tree, new ConditionalEntryNode { Value = false });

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

        await WorkflowEngine.CompileAsync(tree, new CompileOptions
        {
            ConfigureContext = context => context.Offset = 42,
        });

        Assert.IsNotNull(entry.CompileContext);
        Assert.AreEqual(42, entry.CompileContext!.Offset);
    }

    [TestMethod]
    public async Task RouteKeyResolver_ReplacesTheCompileTimePayload()
    {
        using var provider = BuildProvider();
        using var tree = CreateTree(provider);
        Add(tree, new RouterEntryNode());
        var calls = 0;

        await WorkflowEngine.CompileAsync(tree, new CompileOptions
        {
            RouteKeyResolver = _ =>
            {
                calls++;
                return Task.FromResult<object?>("forced");
            },
        });

        Assert.AreEqual(1, calls);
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
public partial class EntryTestNode : ICompileEntryPoint, ICompileTimeAware
{
    public EntryTestNode() => InitializeWorkflow();

    public Task<bool> IsEntryPoint() => Task.FromResult(true);

    public ICompileContext? CompileContext { get; private set; }

    public void AttachCompileTimeContext(ICompileContext context) => CompileContext = context;
}

[WorkflowBuilder.Node]
public partial class OtherEntryTestNode : ICompileEntryPoint, ICompileTimeAware
{
    public OtherEntryTestNode() => InitializeWorkflow();

    public Task<bool> IsEntryPoint() => Task.FromResult(true);

    public ICompileContext? CompileContext { get; private set; }

    public void AttachCompileTimeContext(ICompileContext context) => CompileContext = context;
}

[WorkflowBuilder.Node]
public partial class BaseEntryNode : ICompileEntryPoint
{
    public BaseEntryNode() => InitializeWorkflow();

    public Task<bool> IsEntryPoint() => Task.FromResult(true);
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
public partial class CountingEntryNode : ICompileEntryPoint
{
    public CountingEntryNode() => InitializeWorkflow();

    public int Calls { get; private set; }

    public bool Value { get; set; } = true;

    public Task<bool> IsEntryPoint()
    {
        Calls++;
        return Task.FromResult(Value);
    }
}

[WorkflowBuilder.Node]
public partial class ConditionalEntryNode : ICompileEntryPoint
{
    public ConditionalEntryNode() => InitializeWorkflow();

    public bool Value { get; set; }

    public Task<bool> IsEntryPoint() => Task.FromResult(Value);
}

[WorkflowBuilder.Node]
public partial class RouterEntryNode : ICompileTimeRouter, ICompileEntryPoint
{
    public RouterEntryNode() => InitializeWorkflow();

    public Task<bool> IsEntryPoint() => Task.FromResult(true);

    public Task<IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>>> GetRouteTable()
        => Task.FromResult<IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>>>(
            new Dictionary<object, IReadOnlyList<INodeComponent>>());

    public Task<object?> ResolveRouteKey(object? payload) => Task.FromResult<object?>("default");
}

[WorkflowBuilder.Node]
public partial class ThrowingRouterEntryNode : ICompileTimeRouter, ICompileEntryPoint
{
    public ThrowingRouterEntryNode() => InitializeWorkflow();

    public Task<bool> IsEntryPoint() => Task.FromResult(true);

    public Task<IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>>> GetRouteTable()
        => throw new InvalidOperationException("router failed");

    public Task<object?> ResolveRouteKey(object? payload) => Task.FromResult<object?>(null);
}
