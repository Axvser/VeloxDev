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
    public void Cleanup() => WorkflowScopeDiagnostics.Reset();

    [TestMethod]
    public void BindingAfterTheTreeAndNode_StartsForwarding()
    {
        var handler = new NodeProbe { ShortCircuitResult = "late" };
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(handler));

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        tree.Services(provider);

        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.AreEqual("late", result);
        Assert.AreEqual(1, handler.ReceiveCalls);
    }

    [TestMethod]
    public void RebindingTheTree_UsesTheNewProvider()
    {
        var first = new NodeProbe { ShortCircuitResult = "first" };
        var second = new NodeProbe { ShortCircuitResult = "second" };

        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(first));

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        tree.Services(provider);

        using var replacement = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(second));
        tree.Services(replacement);

        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.AreEqual("second", result);
        Assert.AreEqual(0, first.ReceiveCalls);
    }

    [TestMethod]
    public void DisposingOneTree_DoesNotAffectAnother()
    {
        var handler = new NodeProbe { ShortCircuitResult = "kept" };
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(handler));

        var first = new TreeDefaultViewModel();
        first.Services(provider);
        using var second = new TreeDefaultViewModel();
        second.Services(provider);

        first.Dispose();

        var node = new NodeDefaultViewModel();
        second.GetHelper().CreateNode(node);
        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.AreEqual("kept", result);
    }

    [TestMethod]
    public void ConcurrentTreeBinding_CreatesOneScopePerTree()
    {
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(new NodeProbe()));
        WorkflowScopeDiagnostics.Reset();

        const int count = 8;
        var trees = new TreeDefaultViewModel[count];
        Parallel.For(0, count, index =>
        {
            var tree = new TreeDefaultViewModel();
            tree.Services(provider);
            trees[index] = tree;
        });

        Assert.AreEqual(count, WorkflowScopeDiagnostics.Snapshot.GraphCreated);
        foreach (var tree in trees) tree.Dispose();
        Assert.AreEqual(0, WorkflowScopeDiagnostics.Snapshot.Live);
    }

    [TestMethod]
    public void NoHandlers_ReceiveAllocatesNothing()
    {
        using var provider = Build(configuration => { });

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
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

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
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
