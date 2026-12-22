using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;

namespace VeloxDev.Extensions.DependencyInjection.Test;

[TestClass]
[DoNotParallelize]
public sealed class WorkflowScopeForwardingTests
{
    [TestCleanup]
    public void Cleanup() => WorkflowScopeDiagnostics.Reset();

    [TestMethod]
    public void GraphNodeHandler_DecoratesReceiveAndCallsTheBasePath()
    {
        var handler = new NodeProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(handler));

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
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

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.AreEqual("handled", result);
        Assert.AreEqual(0, handler.NextCalls);
    }

    [TestMethod]
    public void RuntimeNodeHandler_WinsOverTheGraphHandler()
    {
        var runHandler = new NodeProbe { ShortCircuitResult = "run" };
        using var provider = Build(configuration =>
            configuration.RuntimeServices.AddSingleton<INodeScopeHandler>(runHandler));

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        using var run = WorkflowRunContext.Create(tree);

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

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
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

        var tree = new TreeDefaultViewModel();
        tree.Services(provider);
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

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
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

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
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

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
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

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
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

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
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

        var tree = new DiTree();
        tree.Services(provider);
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

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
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

        var tree = new TreeDefaultViewModel();
        tree.Services(provider);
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

        var node = new ExplicitNode();
        node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.AreEqual(0, handler.ReceiveCalls);
    }

    [TestMethod]
    public void TreeHandler_SeesEveryMethodSurface()
    {
        var handler = new TreeSurfaceProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<ITreeScopeHandler>(handler));

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        handler.Calls.Clear();
        var helper = tree.GetHelper();
        var sender = new SlotDefaultViewModel();
        var receiver = new SlotDefaultViewModel();

        helper.CreateLink(sender, receiver);
        helper.CreateVirtualLink();
        helper.CreateNode(new NodeDefaultViewModel());
        helper.SetPointer(new Anchor(1, 2, 0));
        ((TreeHelper<ITreeComponent>)helper).SetPointerPosition(3, 4);
        helper.Virtualize(new Viewport(0, 0, 100, 100));
        helper.ValidateConnection(sender, receiver);
        helper.SendConnection(sender);
        helper.ReceiveConnection(receiver);
        helper.ResetVirtualLink();
        helper.Submit(new ProbeActionPair());
        helper.Redo();
        helper.Undo();
        helper.ClearHistory();
        helper.MarkDirty();

        CollectionAssert.AreEquivalent(
            new[]
            {
                nameof(ITreeScopeHandler.CreateLink),
                nameof(ITreeScopeHandler.CreateVirtualLink),
                nameof(ITreeScopeHandler.CreateNode),
                nameof(ITreeScopeHandler.SetPointer),
                nameof(ITreeScopeHandler.SetPointerPosition),
                nameof(ITreeScopeHandler.Virtualize),
                nameof(ITreeScopeHandler.ValidateConnection),
                nameof(ITreeScopeHandler.SendConnection),
                nameof(ITreeScopeHandler.ReceiveConnection),
                nameof(ITreeScopeHandler.ResetVirtualLink),
                nameof(ITreeScopeHandler.Submit),
                nameof(ITreeScopeHandler.Redo),
                nameof(ITreeScopeHandler.Undo),
                nameof(ITreeScopeHandler.ClearHistory),
                nameof(ITreeScopeHandler.MarkDirty),
            },
            handler.Calls);
    }

    [TestMethod]
    public void TreeHandler_SuppliesTheVirtualLink()
    {
        var created = new LinkDefaultViewModel();
        var handler = new VirtualLinkProbe(created);
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<ITreeScopeHandler>(handler));

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);

        Assert.AreSame(created, tree.VirtualLink);
        Assert.AreEqual(1, handler.Calls);
    }

    [TestMethod]
    public void GeneratedTree_ReceivesTheVirtualLinkFromItsContainerHandler()
    {
        var created = new LinkDefaultViewModel();
        var handler = new VirtualLinkProbe(created);
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<ITreeScopeHandler>(handler));

        var tree = new DiTree();
        tree.Services(provider);

        Assert.AreSame(created, tree.VirtualLink);
        Assert.AreEqual(1, handler.Calls);
        tree.GetHelper().CloseAsync().GetAwaiter().GetResult();
    }

    [TestMethod]
    public void SlotHandler_SeesEveryMethodSurface()
    {
        var handler = new SlotSurfaceProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<ISlotScopeHandler>(handler));

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        var slot = new SlotDefaultViewModel();
        node.GetHelper().CreateSlot(slot);

        var helper = slot.GetHelper();
        helper.SetChannel(SlotChannel.OneBoth);
        helper.UpdateState();
        helper.SendConnection();
        helper.ReceiveConnection();
        helper.Delete();

        CollectionAssert.AreEquivalent(
            new[]
            {
                nameof(ISlotScopeHandler.SetChannel),
                nameof(ISlotScopeHandler.UpdateState),
                nameof(ISlotScopeHandler.SendConnection),
                nameof(ISlotScopeHandler.ReceiveConnection),
                nameof(ISlotScopeHandler.Delete),
            },
            handler.Calls);
    }

    [TestMethod]
    public void LinkHandler_SeesEveryMethodSurface()
    {
        var handler = new LinkSurfaceProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<ILinkScopeHandler>(handler));

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        var sender = new SlotDefaultViewModel();
        var receiver = new SlotDefaultViewModel();
        node.GetHelper().CreateSlot(sender);
        node.GetHelper().CreateSlot(receiver);
        var link = tree.GetHelper().CreateLink(sender, receiver);

        var helper = (LinkHelper<ILinkComponent>)link.GetHelper();
        helper.SetCurve(LinkCurve.BuildCubic(0, 0, 10, 10, 5));
        helper.Contains(1, 1, 1);
        helper.Delete();

        CollectionAssert.AreEquivalent(
            new[]
            {
                nameof(ILinkScopeHandler.SetCurve),
                nameof(ILinkScopeHandler.Contains),
                nameof(ILinkScopeHandler.Delete),
            },
            handler.Calls);
    }

    [TestMethod]
    public void NodeHandler_SeesEveryMethodSurface()
    {
        var handler = new NodeSurfaceProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeHandler>(handler));

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        var helper = (NodeHelper<INodeComponent>)node.GetHelper();
        helper.CreateSlot(new SlotDefaultViewModel());
        helper.Move(new Offset(1, 2));
        helper.MoveBy(3, 4);
        helper.SetAnchor(new Anchor(5, 6, 0));
        helper.SetSize(new Size(7, 8));
        helper.BroadcastAsync(1, CancellationToken.None).GetAwaiter().GetResult();
        helper.ReverseBroadcastAsync(2, CancellationToken.None).GetAwaiter().GetResult();
        helper.Delete();

        CollectionAssert.AreEquivalent(
            new[]
            {
                nameof(INodeScopeHandler.BroadcastAsync),
                nameof(INodeScopeHandler.ReverseBroadcastAsync),
                nameof(INodeScopeHandler.CreateSlot),
                nameof(INodeScopeHandler.Move),
                nameof(INodeScopeHandler.MoveBy),
                nameof(INodeScopeHandler.SetAnchor),
                nameof(INodeScopeHandler.SetSize),
                nameof(INodeScopeHandler.Delete),
            },
            handler.Calls);
    }

    [TestMethod]
    public void TreeEvents_SeeEveryEventKind()
    {
        var handler = new TreeEventsProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<ITreeScopeEvents>(handler));

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        tree.Nodes.Remove(node);

        var sender = new SlotDefaultViewModel();
        var receiver = new SlotDefaultViewModel();
        var link = tree.GetHelper().CreateLink(sender, receiver);
        tree.Links.Add(link);
        tree.Links.Remove(link);

        tree.GetHelper().VisibleItems.Add(node);
        tree.GetHelper().VisibleItems.Remove(node);

        var events = (ITreeEvents)tree.GetHelper();
        var handle = events.RaiseConnecting(sender, receiver);
        events.RaiseConnected(sender, receiver, handle);

        CollectionAssert.AreEquivalent(
            new[]
            {
                nameof(ITreeScopeEvents.NodeAdded),
                nameof(ITreeScopeEvents.NodeRemoved),
                nameof(ITreeScopeEvents.LinkAdded),
                nameof(ITreeScopeEvents.LinkRemoved),
                nameof(ITreeScopeEvents.VisibleItemAdded),
                nameof(ITreeScopeEvents.VisibleItemRemoved),
                nameof(ITreeScopeEvents.Connecting),
                nameof(ITreeScopeEvents.Connected),
            },
            handler.Calls);
    }

    [TestMethod]
    public void NodeEvents_SeeEveryEventKind()
    {
        var handler = new NodeEventsProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<INodeScopeEvents>(handler));

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        node.GetHelper().CreateSlot(new SlotDefaultViewModel());
        var removed = new SlotDefaultViewModel();
        node.GetHelper().CreateSlot(removed);
        node.Slots.Remove(removed);

        var events = (INodeEvents)node.GetHelper();
        var from = new Anchor(0, 0, 0);
        var to = new Anchor(1, 1, 0);
        var move = events.RaiseMoving(from, to);
        events.RaiseMoved(from, to, move);
        var sizeFrom = new Size(1, 1);
        var sizeTo = new Size(2, 2);
        var resize = events.RaiseResizing(sizeFrom, sizeTo);
        events.RaiseResized(sizeFrom, sizeTo, resize);
        var delete = events.RaiseDeleting();
        events.RaiseDeleted(delete);

        CollectionAssert.AreEquivalent(
            new[]
            {
                nameof(INodeScopeEvents.SlotAdded),
                nameof(INodeScopeEvents.SlotRemoved),
                nameof(INodeScopeEvents.Moving),
                nameof(INodeScopeEvents.Moved),
                nameof(INodeScopeEvents.Resizing),
                nameof(INodeScopeEvents.Resized),
                nameof(INodeScopeEvents.Deleting),
                nameof(INodeScopeEvents.Deleted),
            },
            handler.Calls.Distinct().ToArray());
    }

    [TestMethod]
    public void SlotEvents_SeeEveryEventKind()
    {
        var handler = new SlotEventsProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<ISlotScopeEvents>(handler));

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        var slot = new SlotDefaultViewModel();
        node.GetHelper().CreateSlot(slot);

        slot.GetHelper().SetChannel(SlotChannel.OneBoth);
        var other = new SlotDefaultViewModel();
        slot.Targets.Add(other);
        slot.Targets.Remove(other);
        slot.Sources.Add(other);
        slot.Sources.Remove(other);

        CollectionAssert.AreEquivalent(
            new[]
            {
                nameof(ISlotScopeEvents.TargetAdded),
                nameof(ISlotScopeEvents.TargetRemoved),
                nameof(ISlotScopeEvents.SourceAdded),
                nameof(ISlotScopeEvents.SourceRemoved),
                nameof(ISlotScopeEvents.ChannelChanging),
                nameof(ISlotScopeEvents.ChannelChanged),
            },
            handler.Calls);
    }

    [TestMethod]
    public void LinkEvents_SeeCurveChanged()
    {
        var handler = new LinkEventsProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<ILinkScopeEvents>(handler));

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        var sender = new SlotDefaultViewModel();
        var receiver = new SlotDefaultViewModel();
        node.GetHelper().CreateSlot(sender);
        node.GetHelper().CreateSlot(receiver);
        var link = tree.GetHelper().CreateLink(sender, receiver);

        ((LinkHelper<ILinkComponent>)link.GetHelper()).SetCurve(LinkCurve.BuildCubic(0, 0, 10, 10, 5));

        Assert.AreEqual(1, handler.CurveChangedCalls);
    }

    [TestMethod]
    public void SettingViewport_EntersTheVirtualizeHandlerChain()
    {
        var handler = new TreeProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<ITreeScopeHandler>(handler));

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        tree.SetHelper(new ContainerTreeHelper(200));

        var viewport = new Viewport(0, 0, 320, 240);
        tree.GetHelper().Viewport = viewport;

        Assert.IsTrue(handler.VirtualizeCalls >= 1);
        Assert.AreEqual(viewport, handler.LastViewport);
    }

    [TestMethod]
    public void GraphScope_SuppliesTheLayoutSolver()
    {
        var solver = new DefaultWorkflowLayoutSolver();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IWorkflowLayoutSolver>(solver));

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);

        Assert.AreSame(solver, ((IWorkflowLayoutHost)tree.GetHelper()).LayoutSolver);
    }

    [TestMethod]
    public void LifecycleHandler_SeesUninstallingAndCloseAsync()
    {
        var handler = new LifecycleProbe();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IWorkflowScopeLifecycleHandler>(handler));

        var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());

        tree.SetHelper(new ContainerTreeHelper());
        Assert.IsTrue(handler.UninstallingCalls >= 1);

        tree.GetHelper().CloseAsync().GetAwaiter().GetResult();
        Assert.IsTrue(handler.CloseAsyncCalls >= 1);
        tree.Dispose();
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

    }

    private sealed class VirtualLinkProbe(ILinkComponent link) : TreeScopeHandlerBase
    {
        public int Calls { get; private set; }

        public override ILinkComponent CreateVirtualLink(ITreeComponent tree, TreeVirtualLinkNext next)
        {
            Calls++;
            return link;
        }
    }

    private sealed class TreeProbe : TreeScopeHandlerBase
    {
        public int ValidationCalls { get; private set; }
        public int VirtualizeCalls { get; private set; }
        public Viewport LastViewport { get; private set; }
        public bool ValidationResult { get; init; } = true;

        public override bool ValidateConnection(
            ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver, TreeValidateNext next)
        {
            ValidationCalls++;
            return ValidationResult;
        }

        public override void Virtualize(ITreeComponent tree, Viewport viewport, TreeViewportNext next)
        {
            VirtualizeCalls++;
            LastViewport = viewport;
            next(tree, viewport);
        }
    }

    private sealed class TreeSurfaceProbe : TreeScopeHandlerBase
    {
        public List<string> Calls { get; } = [];

        public override ILinkComponent CreateLink(
            ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver, TreeCreateLinkNext next)
        {
            Calls.Add(nameof(CreateLink));
            return next(tree, sender, receiver);
        }

        public override ILinkComponent CreateVirtualLink(ITreeComponent tree, TreeVirtualLinkNext next)
        {
            Calls.Add(nameof(CreateVirtualLink));
            return next(tree);
        }

        public override void CreateNode(ITreeComponent tree, INodeComponent node, TreeNodeNext next)
            => Calls.Add(nameof(CreateNode));

        public override void SetPointer(ITreeComponent tree, Anchor anchor, TreeAnchorNext next)
            => Calls.Add(nameof(SetPointer));

        public override void SetPointerPosition(
            ITreeComponent tree, double horizontal, double vertical, TreePointerPositionNext next)
            => Calls.Add(nameof(SetPointerPosition));

        public override void Virtualize(ITreeComponent tree, Viewport viewport, TreeViewportNext next)
            => Calls.Add(nameof(Virtualize));

        public override bool ValidateConnection(
            ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver, TreeValidateNext next)
        {
            Calls.Add(nameof(ValidateConnection));
            return next(tree, sender, receiver);
        }

        public override void SendConnection(ITreeComponent tree, ISlotComponent slot, TreeSlotNext next)
            => Calls.Add(nameof(SendConnection));

        public override void ReceiveConnection(ITreeComponent tree, ISlotComponent slot, TreeSlotNext next)
            => Calls.Add(nameof(ReceiveConnection));

        public override void ResetVirtualLink(ITreeComponent tree, TreeActionNext next)
            => Calls.Add(nameof(ResetVirtualLink));

        public override void Submit(ITreeComponent tree, IActionPair actionPair, TreeActionPairNext next)
            => Calls.Add(nameof(Submit));

        public override void Redo(ITreeComponent tree, TreeActionNext next) => Calls.Add(nameof(Redo));

        public override void Undo(ITreeComponent tree, TreeActionNext next) => Calls.Add(nameof(Undo));

        public override void ClearHistory(ITreeComponent tree, TreeActionNext next)
            => Calls.Add(nameof(ClearHistory));

        public override void MarkDirty(ITreeComponent tree, TreeActionNext next) => Calls.Add(nameof(MarkDirty));
    }

    private sealed class SlotSurfaceProbe : SlotScopeHandlerBase
    {
        public List<string> Calls { get; } = [];

        public override void SetChannel(ISlotComponent slot, SlotChannel channel, SlotChannelNext next)
            => Calls.Add(nameof(SetChannel));

        public override void UpdateState(ISlotComponent slot, SlotActionNext next)
            => Calls.Add(nameof(UpdateState));

        public override void SendConnection(ISlotComponent slot, SlotActionNext next)
            => Calls.Add(nameof(SendConnection));

        public override void ReceiveConnection(ISlotComponent slot, SlotActionNext next)
            => Calls.Add(nameof(ReceiveConnection));

        public override void Delete(ISlotComponent slot, SlotActionNext next) => Calls.Add(nameof(Delete));
    }

    private sealed class LinkSurfaceProbe : LinkScopeHandlerBase
    {
        public List<string> Calls { get; } = [];

        public override void SetCurve(
            ILinkComponent link, LinkCurve? curve, object? visual, LinkCurveNext next)
            => Calls.Add(nameof(SetCurve));

        public override bool Contains(
            ILinkComponent link, double x, double y, double radius, LinkHitNext next)
        {
            Calls.Add(nameof(Contains));
            return false;
        }

        public override void Delete(ILinkComponent link, LinkActionNext next) => Calls.Add(nameof(Delete));
    }

    private sealed class NodeSurfaceProbe : NodeScopeHandlerBase
    {
        public List<string> Calls { get; } = [];

        public override Task BroadcastAsync(
            INodeComponent node, object? parameter, NodeAsyncNext next, CancellationToken cancellationToken)
        {
            Calls.Add(nameof(BroadcastAsync));
            return Task.CompletedTask;
        }

        public override Task ReverseBroadcastAsync(
            INodeComponent node, object? parameter, NodeAsyncNext next, CancellationToken cancellationToken)
        {
            Calls.Add(nameof(ReverseBroadcastAsync));
            return Task.CompletedTask;
        }

        public override void CreateSlot(INodeComponent node, ISlotComponent slot, NodeSlotNext next)
            => Calls.Add(nameof(CreateSlot));

        public override void Move(INodeComponent node, Offset offset, NodeOffsetNext next)
            => Calls.Add(nameof(Move));

        public override void MoveBy(INodeComponent node, double horizontal, double vertical, NodeMoveByNext next)
            => Calls.Add(nameof(MoveBy));

        public override void SetAnchor(INodeComponent node, Anchor anchor, NodeAnchorNext next)
            => Calls.Add(nameof(SetAnchor));

        public override void SetSize(INodeComponent node, Size size, NodeSizeNext next)
            => Calls.Add(nameof(SetSize));

        public override void Delete(INodeComponent node, NodeActionNext next) => Calls.Add(nameof(Delete));
    }

    private sealed class SlotEventsProbe : SlotScopeEventsBase
    {
        public List<string> Calls { get; } = [];

        public override void TargetAdded(ISlotComponent slot, ISlotComponent target)
            => Calls.Add(nameof(TargetAdded));

        public override void TargetRemoved(ISlotComponent slot, ISlotComponent target)
            => Calls.Add(nameof(TargetRemoved));

        public override void SourceAdded(ISlotComponent slot, ISlotComponent source)
            => Calls.Add(nameof(SourceAdded));

        public override void SourceRemoved(ISlotComponent slot, ISlotComponent source)
            => Calls.Add(nameof(SourceRemoved));

        public override void ChannelChanging(ISlotComponent slot, SlotChannelEventArgs args)
            => Calls.Add(nameof(ChannelChanging));

        public override void ChannelChanged(ISlotComponent slot, SlotChannelEventArgs args)
            => Calls.Add(nameof(ChannelChanged));
    }

    private sealed class LinkEventsProbe : LinkScopeEventsBase
    {
        public int CurveChangedCalls { get; private set; }

        public override void CurveChanged(ILinkComponent link) => CurveChangedCalls++;
    }

    private sealed class ProbeActionPair : IActionPair
    {
        public Action Redo => static () => { };
        public Action Undo => static () => { };
    }

    private sealed class LifecycleProbe : WorkflowScopeLifecycleHandlerBase
    {
        public int InstalledCalls { get; private set; }
        public int UninstallingCalls { get; private set; }
        public int ClosingCalls { get; private set; }
        public int CloseAsyncCalls { get; private set; }
        public int ClosedCalls { get; private set; }

        public override void Installed(IWorkflowComponent component) => InstalledCalls++;

        public override void Uninstalling(IWorkflowComponent component) => UninstallingCalls++;

        public override void Closing(IWorkflowComponent component) => ClosingCalls++;

        public override Task CloseAsync(IWorkflowComponent component, Func<Task> next)
        {
            CloseAsyncCalls++;
            return next();
        }

        public override void Closed(IWorkflowComponent component) => ClosedCalls++;
    }

    private sealed class TreeEventsProbe : TreeScopeEventsBase
    {
        public int NodeAddedCalls { get; private set; }
        public List<string> Calls { get; } = [];

        public override void NodeAdded(ITreeComponent tree, INodeComponent node)
        {
            NodeAddedCalls++;
            Calls.Add(nameof(NodeAdded));
        }

        public override void NodeRemoved(ITreeComponent tree, INodeComponent node) => Calls.Add(nameof(NodeRemoved));

        public override void LinkAdded(ITreeComponent tree, ILinkComponent link) => Calls.Add(nameof(LinkAdded));

        public override void LinkRemoved(ITreeComponent tree, ILinkComponent link) => Calls.Add(nameof(LinkRemoved));

        public override void VisibleItemAdded(ITreeComponent tree, IWorkflowComponent item)
            => Calls.Add(nameof(VisibleItemAdded));

        public override void VisibleItemRemoved(ITreeComponent tree, IWorkflowComponent item)
            => Calls.Add(nameof(VisibleItemRemoved));

        public override void Connecting(ITreeComponent tree, ConnectionEventArgs args) => Calls.Add(nameof(Connecting));

        public override void Connected(ITreeComponent tree, ConnectionEventArgs args) => Calls.Add(nameof(Connected));
    }

    private sealed class NodeEventsProbe : NodeScopeEventsBase
    {
        public int SlotAddedCalls { get; private set; }
        public List<string> Calls { get; } = [];

        public override void SlotAdded(INodeComponent node, ISlotComponent slot)
        {
            SlotAddedCalls++;
            Calls.Add(nameof(SlotAdded));
        }

        public override void SlotRemoved(INodeComponent node, ISlotComponent slot)
            => Calls.Add(nameof(SlotRemoved));

        public override void Moving(INodeComponent node, NodeMoveEventArgs args) => Calls.Add(nameof(Moving));

        public override void Moved(INodeComponent node, NodeMoveEventArgs args) => Calls.Add(nameof(Moved));

        public override void Resizing(INodeComponent node, NodeResizeEventArgs args) => Calls.Add(nameof(Resizing));

        public override void Resized(INodeComponent node, NodeResizeEventArgs args) => Calls.Add(nameof(Resized));

        public override void Deleting(INodeComponent node, NodeEventArgs args) => Calls.Add(nameof(Deleting));

        public override void Deleted(INodeComponent node, NodeEventArgs args) => Calls.Add(nameof(Deleted));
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
        public object? Value => null;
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
