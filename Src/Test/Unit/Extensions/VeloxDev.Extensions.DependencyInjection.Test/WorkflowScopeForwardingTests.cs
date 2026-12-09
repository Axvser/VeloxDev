using System;
using System.Reflection;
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
public sealed class WorkflowScopeForwardingTests
{
    [TestCleanup]
    public void Cleanup()
    {
        if (WorkflowServices.Detach() is IDisposable disposable)
            disposable.Dispose();
        WorkflowScopeDiagnostics.Reset();
    }

    [TestMethod]
    public void GraphNodeHandler_DecoratesReceiveAndCallsTheBasePath()
    {
        var handler = new NodeProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(handler));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        Assert.IsInstanceOfType<IWorkflowScopeHost>(tree.GetHelper());
        Assert.AreEqual(1, ((IWorkflowScopeHost)tree.GetHelper()).Handlers.Node.Count);

        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.IsNull(result);
        Assert.AreEqual(1, handler.ReceiveCalls);
        Assert.AreEqual(1, handler.NextCalls);
    }

    [TestMethod]
    public void GraphNodeHandler_CanShortCircuitReceive()
    {
        var handler = new NodeProbe { ShortCircuitResult = "handled" };
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(handler));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.AreEqual("handled", result);
        Assert.AreEqual(0, handler.NextCalls);
    }

    [TestMethod]
    public void GraphNodeHandler_SeesAccess()
    {
        var handler = new NodeProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(handler));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        var result = node.GetHelper().AccessAsync(new AccessProbe(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.IsTrue(result);
        Assert.AreEqual(1, handler.AccessCalls);
    }

    [TestMethod]
    public void RuntimeNodeHandler_WinsOverTheGraphHandler()
    {
        var runHandler = new NodeProbe { ShortCircuitResult = "run" };
        using var provider = Build(configuration =>
            configuration.RuntimeServices.AddSingleton<INodeScopeHandler>(runHandler));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        using var run = WorkflowApp.CreateRun(tree);

        var result = node.GetHelper().ReceiveAsync(run.Context, CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.AreEqual("run", result);
        Assert.AreEqual(1, runHandler.ReceiveCalls);
    }

    [TestMethod]
    public void TreeHandler_SeesConnectionValidation()
    {
        var handler = new TreeProbe { ValidationResult = false };
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<ITreeScopeHandler>(handler));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var sender = new SlotDefaultViewModel();
        var receiver = new SlotDefaultViewModel();

        var result = tree.GetHelper().ValidateConnection(sender, receiver);

        Assert.IsFalse(result);
        Assert.AreEqual(1, handler.ValidationCalls);
    }

    [TestMethod]
    public void LifecycleHandler_SeesInstallAndClose()
    {
        var handler = new LifecycleProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IWorkflowScopeLifecycleHandler>(handler));
        provider.UseVeloxDev();

        var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        Assert.IsTrue(handler.InstalledCalls >= 2);
        tree.Dispose();

        Assert.IsTrue(handler.ClosingCalls >= 2);
        Assert.IsTrue(handler.ClosedCalls >= 2);
    }

    [TestMethod]
    public void TreeEventHandler_SeesNodeAdded()
    {
        var handler = new TreeEventsProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<ITreeScopeEvents>(handler));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        Assert.AreEqual(1, handler.NodeAddedCalls);
    }

    [TestMethod]
    public void NodeEventHandler_SeesSlotAdded()
    {
        var handler = new NodeEventsProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeEvents>(handler));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        node.GetHelper().CreateSlot(new SlotDefaultViewModel());

        Assert.AreEqual(1, handler.SlotAddedCalls);
    }

    [TestMethod]
    public void InputHandler_SeesRoutedPointerMove()
    {
        var handler = new InputProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IInputScopeHandler>(handler));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        var raise = typeof(InputRelay).GetMethod(
            "Raise",
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            types: [typeof(PointerEventArgs)],
            modifiers: null);
        Assert.IsNotNull(raise);

        var args = new PointerMovedEventArgs(
            new Anchor(10, 20, 0), default, null, node, new WorkflowEventHandle());
        raise!.Invoke(((IInputEvents)node.GetHelper()).Input, [args]);

        Assert.AreEqual(1, handler.PointerMovedCalls);
        Assert.AreSame(node, handler.LastComponent);
    }

    [TestMethod]
    public void ReplacingTheTreeHelper_RebindsForwardingToTheNewHelper()
    {
        var handler = new NodeProbe { ShortCircuitResult = "graph" };
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(handler));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        tree.SetHelper(new ContainerTreeHelper());

        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.AreEqual("graph", result);
    }

    [TestMethod]
    public void ReplacingWithAPlainTreeHelper_StopsForwarding()
    {
        var handler = new NodeProbe { ShortCircuitResult = "graph" };
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(handler));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        tree.SetHelper(new TreeHelper());

        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.IsNull(result);
        Assert.AreEqual(0, handler.ReceiveCalls);
    }

    [TestMethod]
    public void GeneratedTreeWithoutGraphHost_ForwardsThroughItsContainerHelper()
    {
        var handler = new NodeProbe { ShortCircuitResult = "tree" };
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(handler));
        provider.UseVeloxDev();

        var tree = new DiTree();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        Assert.IsFalse(tree is IGraphServiceHost);

        var result = node.GetHelper().ReceiveAsync(new RuntimeContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.AreEqual("tree", result);
        tree.GetHelper().CloseAsync().GetAwaiter().GetResult();
    }

    [TestMethod]
    public void NoInputHandlers_DoesNotSubscribeToTheRelay()
    {
        using var provider = Build(configuration => { });
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        var relay = ((IInputEvents)node.GetHelper()).Input;
        var field = typeof(InputRelay).GetField(
            "PointerMoved", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(field);
        Assert.IsNull(field!.GetValue(relay));
    }

    [TestMethod]
    public void Closing_UnsubscribesInputAndTreeEvents()
    {
        var input = new InputProbe();
        var events = new TreeEventsProbe();
        using var provider = Build(configuration =>
        {
            configuration.GraphServices.AddSingleton<IInputScopeHandler>(input);
            configuration.GraphServices.AddSingleton<ITreeScopeEvents>(events);
        });
        provider.UseVeloxDev();

        var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        Assert.AreEqual(1, events.NodeAddedCalls);

        tree.Dispose();

        var relay = ((IInputEvents)node.GetHelper()).Input;
        var field = typeof(InputRelay).GetField(
            "PointerMoved", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNull(field!.GetValue(relay));

        tree.Nodes.Add(new NodeDefaultViewModel());
        Assert.AreEqual(1, events.NodeAddedCalls);
    }

    [TestMethod]
    public void ExplicitHelper_DoesNotForwardToScopeHandlers()
    {
        var handler = new NodeProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(handler));
        provider.UseVeloxDev();

        var node = new ExplicitNode();
        node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.AreEqual(0, handler.ReceiveCalls);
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
        public int AccessCalls { get; private set; }
        public int NextCalls { get; private set; }
        public string? ShortCircuitResult { get; init; }

        public override Task<object?> ReceiveAsync(
            INodeComponent node, ITaskContext context, NodeReceiveNext next, CancellationToken cancellationToken)
        {
            ReceiveCalls++;
            if (ShortCircuitResult is not null) return Task.FromResult<object?>(ShortCircuitResult);

            NextCalls++;
            return next(node, context, cancellationToken);
        }

        public override Task<bool> AccessAsync(
            INodeComponent node, IAccessContext context, NodeAccessNext next, CancellationToken cancellationToken)
        {
            AccessCalls++;
            return next(node, context, cancellationToken);
        }
    }

    private sealed class TreeProbe : TreeScopeHandlerBase
    {
        public int ValidationCalls { get; private set; }
        public bool ValidationResult { get; init; } = true;

        public override bool ValidateConnection(
            ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver, TreeValidateNext next)
        {
            ValidationCalls++;
            return ValidationResult;
        }
    }

    private sealed class LifecycleProbe : WorkflowScopeLifecycleHandlerBase
    {
        public int InstalledCalls { get; private set; }
        public int UninstallingCalls { get; private set; }
        public int ClosingCalls { get; private set; }
        public int ClosedCalls { get; private set; }

        public override void Installed(IWorkflowComponent component) => InstalledCalls++;

        public override void Uninstalling(IWorkflowComponent component) => UninstallingCalls++;

        public override void Closing(IWorkflowComponent component) => ClosingCalls++;

        public override void Closed(IWorkflowComponent component) => ClosedCalls++;
    }

    private sealed class TreeEventsProbe : TreeScopeEventsBase
    {
        public int NodeAddedCalls { get; private set; }

        public override void NodeAdded(ITreeComponent tree, INodeComponent node) => NodeAddedCalls++;
    }

    private sealed class NodeEventsProbe : NodeScopeEventsBase
    {
        public int SlotAddedCalls { get; private set; }

        public override void SlotAdded(INodeComponent node, ISlotComponent slot) => SlotAddedCalls++;
    }

    private sealed class InputProbe : InputScopeHandlerBase
    {
        public int PointerMovedCalls { get; private set; }
        public IWorkflowComponent? LastComponent { get; private set; }

        public override void PointerMoved(IWorkflowComponent component, PointerMovedEventArgs args)
        {
            PointerMovedCalls++;
            LastComponent = component;
        }
    }

    private sealed class AccessProbe : IAccessContext
    {
        public bool IsCompilePhase => false;
        public ISlotComponent? Sender => null;
        public ISlotComponent? Receiver => null;
        public object? Data => null;
    }

}

[WorkflowBuilder.Node<ExplicitNodeHelper>]
public partial class ExplicitNode
{
    public ExplicitNode() => InitializeWorkflow();
}

public sealed class ExplicitNodeHelper : NodeHelper<INodeComponent>
{
}

[WorkflowBuilder.Tree]
public partial class DiTree
{
    public DiTree() => InitializeWorkflow();
}
