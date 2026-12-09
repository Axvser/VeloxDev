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
    public void Cleanup()
    {
        if (WorkflowServices.Detach() is IDisposable disposable)
            disposable.Dispose();
        WorkflowScopeDiagnostics.Reset();
    }

    [TestMethod]
    public async Task Compile_ReturnsUncompiledObject_AndResolvesTheMarkedEntry()
    {
        using var provider = BuildProvider();
        using var tree = new TreeDefaultViewModel();
        var entry = Add(tree, new EntryTestNode());

        var compilation = WorkflowApp.Compile(tree);

        Assert.IsFalse(compilation.IsCompiled);
        Assert.AreSame(entry, compilation.Entry);

        var graphs = await compilation.CompileAsync();

        Assert.IsTrue(compilation.IsCompiled);
        Assert.IsTrue(graphs.Count > 0);
        Assert.AreSame(graphs, compilation.Graphs);
    }

    [TestMethod]
    public async Task CompileFromEntryNode_UsesItsParentTree()
    {
        using var provider = BuildProvider();
        using var tree = new TreeDefaultViewModel();
        var entry = Add(tree, new EntryTestNode());

        var compilation = WorkflowApp.Compile(entry);
        await compilation.CompileAsync();

        Assert.AreSame(tree, compilation.Tree);
        Assert.AreSame(entry, compilation.Entry);
    }

    [TestMethod]
    public void Compile_WithoutEntry_ThrowsEntryNotFound()
    {
        using var provider = BuildProvider();
        using var tree = new TreeDefaultViewModel();
        Add(tree, new PlainTestNode());

        var exception = Assert.ThrowsExactly<WorkflowCompilationException>(() => WorkflowApp.Compile(tree));

        Assert.AreEqual(1, exception.Errors.Count);
        Assert.AreEqual("EntryNotFound", exception.Errors[0].Code);
    }

    [TestMethod]
    public void Compile_WithTwoEntries_ThrowsEntryAmbiguous()
    {
        using var provider = BuildProvider();
        using var tree = new TreeDefaultViewModel();
        Add(tree, new EntryTestNode());
        Add(tree, new OtherEntryTestNode());

        var exception = Assert.ThrowsExactly<WorkflowCompilationException>(() => WorkflowApp.Compile(tree));

        Assert.AreEqual(1, exception.Errors.Count);
        Assert.AreEqual("EntryAmbiguous", exception.Errors[0].Code);
    }

    [TestMethod]
    public void Compile_FromUnmountedEntry_ThrowsEntryNotMounted()
    {
        using var provider = BuildProvider();
        var exception = Assert.ThrowsExactly<WorkflowCompilationException>(
            () => WorkflowApp.Compile(new EntryTestNode()));

        Assert.AreEqual(1, exception.Errors.Count);
        Assert.AreEqual("EntryNotMounted", exception.Errors[0].Code);
    }

    [TestMethod]
    public async Task RunAsync_CreatesOneRunScopePerCall()
    {
        using var provider = BuildProvider();
        using var tree = new TreeDefaultViewModel();
        Add(tree, new EntryTestNode());
        using var compilation = await WorkflowApp.CompileAsync(tree);
        WorkflowScopeDiagnostics.Reset();

        var first = await compilation.RunAsync();
        var second = await compilation.RunAsync();

        Assert.AreNotEqual(RunOutcome.Unknown, first);
        Assert.AreNotEqual(RunOutcome.Unknown, second);
        Assert.AreEqual(2, WorkflowScopeDiagnostics.Snapshot.RuntimeCreated);
        Assert.AreEqual(2, WorkflowScopeDiagnostics.Snapshot.RuntimeDisposed);
    }

    [TestMethod]
    public async Task RunAsync_CompilesLazily()
    {
        using var provider = BuildProvider();
        using var tree = new TreeDefaultViewModel();
        Add(tree, new EntryTestNode());
        using var compilation = WorkflowApp.Compile(tree);

        Assert.IsFalse(compilation.IsCompiled);
        await compilation.RunAsync();
        Assert.IsTrue(compilation.IsCompiled);
    }

    [TestMethod]
    public async Task ConfigureContext_RunsBeforeTheNodeReceivesIt()
    {
        using var provider = BuildProvider();
        using var tree = new TreeDefaultViewModel();
        var entry = Add(tree, new AwareEntryNode());
        using var compilation = WorkflowApp.Compile(tree, new WorkflowCompileOptions
        {
            ConfigureContext = context => context.Offset = 42,
        });

        await compilation.CompileAsync();

        Assert.IsNotNull(entry.CompileContext);
        Assert.AreEqual(42, entry.CompileContext!.Offset);
    }

    [TestMethod]
    public async Task RouteKeyResolver_ReplacesTheCompileTimePayload()
    {
        using var provider = BuildProvider();
        using var tree = new TreeDefaultViewModel();
        Add(tree, new RouterEntryNode());
        var calls = 0;
        using var compilation = WorkflowApp.Compile(tree, new WorkflowCompileOptions
        {
            RouteKeyResolver = _ =>
            {
                calls++;
                return Task.FromResult<object?>("forced");
            },
        });

        await compilation.CompileAsync();

        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public async Task CompileAsync_WrapsCompilerFailures()
    {
        using var provider = BuildProvider();
        using var tree = new TreeDefaultViewModel();
        Add(tree, new ThrowingRouterEntryNode());
        using var compilation = WorkflowApp.Compile(tree);

        var exception = await Assert.ThrowsExactlyAsync<WorkflowCompilationException>(
            () => compilation.CompileAsync());

        Assert.AreEqual(1, exception.Errors.Count);
        Assert.AreEqual("CompileFailed", exception.Errors[0].Code);
        Assert.IsNotNull(exception.Errors[0].Inner);
    }

    private static ServiceProvider BuildProvider()
    {
        WorkflowServices.Detach();
        var services = new ServiceCollection();
        services.AddVeloxDev(_ => { });
        var provider = services.BuildServiceProvider();
        provider.UseVeloxDev();
        return provider;
    }

    private static T Add<T>(ITreeComponent tree, T node) where T : INodeComponent
    {
        tree.GetHelper().CreateNode(node);
        return node;
    }
}

[WorkflowEntry]
[WorkflowBuilder.Node]
public partial class EntryTestNode
{
    public EntryTestNode() => InitializeWorkflow();
}

[WorkflowEntry]
[WorkflowBuilder.Node]
public partial class OtherEntryTestNode
{
    public OtherEntryTestNode() => InitializeWorkflow();
}

[WorkflowBuilder.Node]
public partial class PlainTestNode
{
    public PlainTestNode() => InitializeWorkflow();
}

[WorkflowEntry]
[WorkflowBuilder.Node]
public partial class AwareEntryNode : ICompileTimeAware
{
    public AwareEntryNode() => InitializeWorkflow();

    public ICompileContext? CompileContext { get; private set; }

    public void AttachCompileTimeContext(ICompileContext context) => CompileContext = context;
}

[WorkflowEntry]
[WorkflowBuilder.Node]
public partial class RouterEntryNode : ICompileTimeRouter
{
    public RouterEntryNode() => InitializeWorkflow();

    public Task<IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>>> GetRouteTable()
        => Task.FromResult<IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>>>(
            new Dictionary<object, IReadOnlyList<INodeComponent>>());

    public Task<object?> ResolveRouteKey(object? payload) => Task.FromResult<object?>("default");
}

[WorkflowEntry]
[WorkflowBuilder.Node]
public partial class ThrowingRouterEntryNode : ICompileTimeRouter
{
    public ThrowingRouterEntryNode() => InitializeWorkflow();

    public Task<IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>>> GetRouteTable()
        => throw new InvalidOperationException("router failed");

    public Task<object?> ResolveRouteKey(object? payload) => Task.FromResult<object?>(null);
}
