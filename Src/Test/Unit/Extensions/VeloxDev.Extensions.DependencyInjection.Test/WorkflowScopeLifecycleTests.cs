using System;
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
public sealed class WorkflowScopeLifecycleTests
{
    [TestCleanup]
    public void Cleanup()
    {
        if (WorkflowServices.Detach() is IDisposable disposable)
            disposable.Dispose();
        WorkflowScopeDiagnostics.Reset();
    }

    [TestMethod]
    public void RootAttachedAfterTheTreeAndNode_StartsForwarding()
    {
        var handler = new NodeProbe { ShortCircuitResult = "late" };
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(handler));

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        provider.UseVeloxDev();

        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.AreEqual("late", result);
        Assert.AreEqual(1, handler.ReceiveCalls);
    }

    [TestMethod]
    public void RootDetached_KeepsTheExistingTreeScope()
    {
        var handler = new NodeProbe { ShortCircuitResult = "kept" };
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(handler));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        WorkflowServices.Detach();

        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.AreEqual("kept", result);
    }

    [TestMethod]
    public void RootReplacement_DoesNotMigrateAnExistingTree()
    {
        var first = new NodeProbe { ShortCircuitResult = "first" };
        var second = new NodeProbe { ShortCircuitResult = "second" };

        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(first));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        using var replacement = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(second));
        replacement.UseVeloxDev();

        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.AreEqual("first", result);
        Assert.AreEqual(0, second.ReceiveCalls);
    }

    [TestMethod]
    public void ConcurrentTreeCreation_CreatesOneScopePerTree()
    {
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(new NodeProbe()));
        provider.UseVeloxDev();
        WorkflowScopeDiagnostics.Reset();

        const int count = 8;
        var trees = new TreeDefaultViewModel[count];
        Parallel.For(0, count, index => trees[index] = new TreeDefaultViewModel());

        Assert.AreEqual(count, WorkflowScopeDiagnostics.Snapshot.GraphCreated);
        foreach (var tree in trees) tree.Dispose();
        Assert.AreEqual(0, WorkflowScopeDiagnostics.Snapshot.Live);
    }

    [TestMethod]
    public void NoHandlers_ReceiveAllocatesNothing()
    {
        using var provider = Build(configuration => { });
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        var context = new RuntimeContext();

        long Measure()
        {
            node.GetHelper().ReceiveAsync(context, CancellationToken.None).GetAwaiter().GetResult();
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var index = 0; index < 1000; index++)
                node.GetHelper().ReceiveAsync(context, CancellationToken.None).GetAwaiter().GetResult();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Measure();
        var allocated = Measure();

        Assert.AreEqual(0, allocated);
    }

    [TestMethod]
    public void OneSynchronousHandler_ReceivesWithoutPerCallAllocation()
    {
        var handler = new NodeProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(handler));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        var context = new RuntimeContext();

        long Measure()
        {
            node.GetHelper().ReceiveAsync(context, CancellationToken.None).GetAwaiter().GetResult();
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var index = 0; index < 1000; index++)
                node.GetHelper().ReceiveAsync(context, CancellationToken.None).GetAwaiter().GetResult();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Measure();
        var allocated = Measure();

        Assert.AreEqual(0, allocated);
        Assert.AreEqual(2002, handler.ReceiveCalls);
    }

    private static ServiceProvider Build(Action<WorkflowServiceConfiguration> configure)
    {
        var services = new ServiceCollection();
        services.AddVeloxDev(configure);
        return services.BuildServiceProvider();
    }

    private sealed class NodeProbe : NodeScopeHandlerBase
    {
        public int ReceiveCalls { get; private set; }
        public string? ShortCircuitResult { get; init; }

        public override Task<object?> ReceiveAsync(
            INodeComponent node, ITaskContext context, NodeReceiveNext next,
            CancellationToken cancellationToken)
        {
            ReceiveCalls++;
            return ShortCircuitResult is not null
                ? Task.FromResult<object?>(ShortCircuitResult)
                : next(node, context, cancellationToken);
        }
    }
}
