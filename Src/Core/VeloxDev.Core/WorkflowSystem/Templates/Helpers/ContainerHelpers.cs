using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The default tree helper when no explicit <c>[WorkflowBuilder.Tree&lt;THelper&gt;]</c> is supplied. It owns the
/// tree's graph scope and forwards the workflow's customization surfaces to the handlers registered there.
/// </summary>
public class ContainerTreeHelper : ContainerTreeHelper<ITreeComponent>
{
    /// <summary>Creates a helper with virtualization off.</summary>
    public ContainerTreeHelper() : base()
    {
    }

    /// <summary>Creates a helper with virtualization on.</summary>
    /// <param name="cellSize">The cell size of the spatial grid.</param>
    public ContainerTreeHelper(double cellSize) : base(cellSize)
    {
    }
}

/// <summary>Generic form of <see cref="ContainerTreeHelper"/>.</summary>
public class ContainerTreeHelper<T> : TreeHelper<T>, IWorkflowContainerHelper, IWorkflowScopeHost,
    IContainerScopeParticipant, IContainerTreeScopeHost
    where T : class, ITreeComponent
{
    private IWorkflowBindingHost? bindingHost;
    private ITreeComponent? installedTree;
    private ITreeBehavior? behavior;
    private int appliedGeneration = int.MinValue;
    private bool installed;
    private IDisposable? rootSubscription;
    private IGraphBinding? observedBinding;

    private IWorkflowServiceScope? graphScope;
    private readonly object graphScopeGate = new();
    private int graphScopeClosed;
    private WorkflowScopeHandlers? handlers;
    private readonly ConditionalWeakTable<IWorkflowServiceProvider, WorkflowScopeHandlers> resolvedHandlers = new();
    private IWorkflowScopeHost? scopeHost;
    private bool lifecycleInstalled;
    private bool treeEventsSubscribed;
    private bool inputSubscribed;
    private IWorkflowLayoutSolver? explicitLayoutSolver;
    private IWorkflowLayoutSolver? scopedLayoutSolver;

    private TreeCreateLinkNext? createLinkChain;
    private TreeNodeNext? createNodeChain;
    private TreeAnchorNext? setPointerChain;
    private TreePointerPositionNext? setPointerPositionChain;
    private TreeViewportNext? virtualizeChain;
    private TreeValidateNext? validateConnectionChain;
    private TreeSlotNext? sendConnectionChain;
    private TreeSlotNext? receiveConnectionChain;
    private TreeActionNext? resetVirtualLinkChain;
    private TreeActionPairNext? submitChain;
    private TreeActionNext? redoChain;
    private TreeActionNext? undoChain;
    private TreeActionNext? clearHistoryChain;
    private TreeActionNext? markDirtyChain;

    /// <summary>Creates a helper with virtualization off.</summary>
    public ContainerTreeHelper() : base()
    {
    }

    /// <summary>Creates a helper with virtualization on.</summary>
    /// <param name="cellSize">The cell size of the spatial grid.</param>
    public ContainerTreeHelper(double cellSize) : base(cellSize)
    {
    }

    /// <summary>Raised after the effective graph scope changed.</summary>
    public event EventHandler? Changed;

    bool IContainerTreeScopeHost.IsAttached => installed;

    void IContainerScopeParticipant.RebindScope() => ResetForwarding();

    IWorkflowServiceProvider? IGraphServiceHost.Services
    {
        get
        {
            if (installedTree is IGraphServiceHost host) return host.Services;
            if (Volatile.Read(ref graphScopeClosed) != 0) return null;

            if (graphScope is null && WorkflowServices.Root is not null)
            {
                lock (graphScopeGate)
                {
                    if (graphScope is null && WorkflowServices.Root is not null)
                        graphScope = WorkflowServices.CreateScope(WorkflowScopeKind.Graph);
                }
            }

            return (IWorkflowServiceProvider?)graphScope ?? WorkflowServices.Root;
        }
    }

    /// <inheritdoc />
    public WorkflowScopeHandlers Handlers
    {
        get
        {
            var current = handlers;
            if (current is not null) return current;

            var resolved = WorkflowScopeHandlers.Resolve(((IGraphServiceHost)this).Services);
            current = Interlocked.CompareExchange(ref handlers, resolved, null);
            return current ?? resolved;
        }
    }

    /// <inheritdoc />
    public WorkflowScopeHandlers Resolve(IWorkflowServiceProvider provider)
    {
        if (resolvedHandlers.TryGetValue(provider, out var cached)) return cached;

        var resolved = WorkflowScopeHandlers.Resolve(provider);
        return resolvedHandlers.GetValue(provider, _ => resolved);
    }

    /// <summary>
    /// The layout solver registered in the graph scope. An explicitly assigned solver still wins.
    /// </summary>
    public override IWorkflowLayoutSolver LayoutSolver
    {
        get
        {
            if (explicitLayoutSolver is not null) return explicitLayoutSolver;
            if (scopedLayoutSolver is not null) return scopedLayoutSolver;

            if (((IGraphServiceHost)this).Services is { } services &&
                WorkflowBindingLookup.TryGet(services, out IWorkflowLayoutSolver solver))
            {
                return scopedLayoutSolver = solver;
            }

            return base.LayoutSolver;
        }
        set
        {
            explicitLayoutSolver = value ?? throw new ArgumentNullException(nameof(value));
            base.LayoutSolver = value;
        }
    }

    /// <inheritdoc />
    public override void Install(ITreeComponent tree)
    {
        base.Install(tree);
        installedTree = tree;
        installed = true;
        Interlocked.Exchange(ref graphScopeClosed, 0);
        handlers = null;
        lifecycleInstalled = false;

        rootSubscription = WorkflowServices.SubscribeRootChanged(OnRootChanged);
        bindingHost = tree as IWorkflowBindingHost;
        if (bindingHost is not null)
        {
            appliedGeneration = int.MinValue;
            bindingHost.BindingResolved += OnBindingResolved;
            ApplyBinding(bindingHost.Binding);
        }
        else
        {
            ApplyBinding(null);
        }

        ResetForwarding();
        RebindChildren(tree);
    }

    /// <inheritdoc />
    public override void Uninstall(ITreeComponent tree)
    {
        NotifyLifecycleUninstalling();
        UnsubscribeForwarding();
        if (bindingHost is not null) bindingHost.BindingResolved -= OnBindingResolved;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = null;
        rootSubscription?.Dispose();
        rootSubscription = null;
        bindingHost = null;
        appliedGeneration = int.MinValue;
        installed = false;
        DetachBehavior(tree);
        DisposeGraphScope();
        installedTree = null;
        base.Uninstall(tree);
    }

    /// <inheritdoc />
    public override void Closing()
    {
        NotifyLifecycleClosing();
        UnsubscribeEventSubscriptions();
        base.Closing();
    }

    /// <inheritdoc />
    public override async Task CloseAsync()
    {
        try
        {
            var lifecycle = LifecycleHandlers;
            if (lifecycle.Count == 0)
            {
                await base.CloseAsync().ConfigureAwait(false);
                return;
            }

            Func<Task> next = InvokeBaseCloseAsync;
            for (var i = lifecycle.Count - 1; i >= 0; i--)
            {
                var handler = lifecycle[i];
                var inner = next;
                next = () => handler.CloseAsync(installedTree!, inner);
            }

            await next().ConfigureAwait(false);
        }
        finally
        {
            DisposeGraphScope();
        }
    }

    /// <inheritdoc />
    public override void Closed()
    {
        base.Closed();
        NotifyLifecycleClosed();
    }

    /// <inheritdoc />
    public override ILinkComponent CreateLink(ISlotComponent sender, ISlotComponent receiver)
    {
        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0) return base.CreateLink(sender, receiver);

        var chain = createLinkChain ??= WorkflowScopeChains.Compose(treeHandlers, CreateLinkCore);
        return chain(installedTree!, sender, receiver);
    }

    /// <inheritdoc />
    public override void CreateNode(INodeComponent node)
    {
        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0)
        {
            base.CreateNode(node);
            return;
        }

        var chain = createNodeChain ??= WorkflowScopeChains.Compose(treeHandlers, CreateNodeCore);
        chain(installedTree!, node);
    }

    /// <inheritdoc />
    public override void SetPointer(Anchor anchor)
    {
        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0)
        {
            base.SetPointer(anchor);
            return;
        }

        var chain = setPointerChain ??= WorkflowScopeChains.Compose(treeHandlers, SetPointerCore);
        chain(installedTree!, anchor);
    }

    /// <inheritdoc />
    public override void SetPointerPosition(double horizontal, double vertical)
    {
        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0)
        {
            base.SetPointerPosition(horizontal, vertical);
            return;
        }

        var chain = setPointerPositionChain ??= WorkflowScopeChains.Compose(treeHandlers, SetPointerPositionCore);
        chain(installedTree!, horizontal, vertical);
    }

    /// <inheritdoc />
    public override void Virtualize(Viewport viewport)
    {
        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0)
        {
            base.Virtualize(viewport);
            return;
        }

        var chain = virtualizeChain ??= WorkflowScopeChains.Compose(treeHandlers, VirtualizeCore);
        chain(installedTree!, viewport);
    }

    /// <inheritdoc />
    public override bool ValidateConnection(ISlotComponent sender, ISlotComponent receiver)
    {
        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0) return base.ValidateConnection(sender, receiver);

        var chain = validateConnectionChain ??=
            WorkflowScopeChains.Compose(treeHandlers, ValidateConnectionCore);
        return chain(installedTree!, sender, receiver);
    }

    /// <inheritdoc />
    public override void SendConnection(ISlotComponent slot)
    {
        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0)
        {
            base.SendConnection(slot);
            return;
        }

        var chain = sendConnectionChain ??= WorkflowScopeChains.Compose(treeHandlers, SendConnectionCore);
        chain(installedTree!, slot);
    }

    /// <inheritdoc />
    public override void ReceiveConnection(ISlotComponent slot)
    {
        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0)
        {
            base.ReceiveConnection(slot);
            return;
        }

        var chain = receiveConnectionChain ??= WorkflowScopeChains.ComposeReceiveConnection(
            treeHandlers, ReceiveConnectionCore);
        chain(installedTree!, slot);
    }

    /// <inheritdoc />
    public override void ResetVirtualLink()
    {
        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0)
        {
            base.ResetVirtualLink();
            return;
        }

        var chain = resetVirtualLinkChain ??= WorkflowScopeChains.Compose(treeHandlers, ResetVirtualLinkCore);
        chain(installedTree!);
    }

    /// <inheritdoc />
    public override void Submit(IActionPair actionPair)
    {
        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0)
        {
            base.Submit(actionPair);
            return;
        }

        var chain = submitChain ??= WorkflowScopeChains.Compose(treeHandlers, SubmitCore);
        chain(installedTree!, actionPair);
    }

    /// <inheritdoc />
    public override void Redo()
    {
        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0)
        {
            base.Redo();
            return;
        }

        var chain = redoChain ??= WorkflowScopeChains.ComposeRedo(treeHandlers, RedoCore);
        chain(installedTree!);
    }

    /// <inheritdoc />
    public override void Undo()
    {
        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0)
        {
            base.Undo();
            return;
        }

        var chain = undoChain ??= WorkflowScopeChains.ComposeUndo(treeHandlers, UndoCore);
        chain(installedTree!);
    }

    /// <inheritdoc />
    public override void ClearHistory()
    {
        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0)
        {
            base.ClearHistory();
            return;
        }

        var chain = clearHistoryChain ??= WorkflowScopeChains.ComposeClearHistory(treeHandlers, ClearHistoryCore);
        chain(installedTree!);
    }

    /// <inheritdoc />
    public override void MarkDirty()
    {
        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0)
        {
            base.MarkDirty();
            return;
        }

        var chain = markDirtyChain ??= WorkflowScopeChains.ComposeMarkDirty(treeHandlers, MarkDirtyCore);
        chain(installedTree!);
    }

    private ILinkComponent CreateLinkCore(
        ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver)
        => base.CreateLink(sender, receiver);

    private void CreateNodeCore(ITreeComponent tree, INodeComponent node) => base.CreateNode(node);

    private void SetPointerCore(ITreeComponent tree, Anchor anchor) => base.SetPointer(anchor);

    private void SetPointerPositionCore(ITreeComponent tree, double horizontal, double vertical)
        => base.SetPointerPosition(horizontal, vertical);

    private void VirtualizeCore(ITreeComponent tree, Viewport viewport) => base.Virtualize(viewport);

    private bool ValidateConnectionCore(
        ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver)
        => base.ValidateConnection(sender, receiver);

    private void SendConnectionCore(ITreeComponent tree, ISlotComponent slot) => base.SendConnection(slot);

    private void ReceiveConnectionCore(ITreeComponent tree, ISlotComponent slot)
        => base.ReceiveConnection(slot);

    private void ResetVirtualLinkCore(ITreeComponent tree) => base.ResetVirtualLink();

    private void SubmitCore(ITreeComponent tree, IActionPair actionPair) => base.Submit(actionPair);

    private void RedoCore(ITreeComponent tree) => base.Redo();

    private void UndoCore(ITreeComponent tree) => base.Undo();

    private void ClearHistoryCore(ITreeComponent tree) => base.ClearHistory();

    private void MarkDirtyCore(ITreeComponent tree) => base.MarkDirty();

    private Task InvokeBaseCloseAsync() => base.CloseAsync();

    private static void RebindChildren(ITreeComponent tree)
    {
        foreach (var node in tree.Nodes)
        {
            if (node.GetHelper() is IContainerScopeParticipant nodeParticipant)
                nodeParticipant.RebindScope();

            foreach (var slot in node.Slots)
            {
                if (slot.GetHelper() is IContainerScopeParticipant slotParticipant)
                    slotParticipant.RebindScope();
            }
        }

        foreach (var link in tree.Links)
        {
            if (link.GetHelper() is IContainerScopeParticipant linkParticipant)
                linkParticipant.RebindScope();
        }
    }

    private IReadOnlyList<IWorkflowScopeLifecycleHandler> LifecycleHandlers
        => handlers?.Lifecycle ?? WorkflowScopeHandlers.Empty.Lifecycle;

    private void ResetForwarding()
    {
        if (!installed || installedTree is null) return;

        var previousHost = scopeHost;
        var previousHandlers = handlers;
        var host = ContainerScopeSupport.Find(installedTree);
        var nextHandlers = host?.Handlers ?? WorkflowScopeHandlers.Empty;
        var changed = !ReferenceEquals(previousHost, host) || !ReferenceEquals(previousHandlers, nextHandlers);

        if (changed && lifecycleInstalled) NotifyLifecycleUninstalling();

        scopeHost = host;
        handlers = nextHandlers;
        if (changed) lifecycleInstalled = false;
        scopedLayoutSolver = null;
        ClearChains();
        EnsureTreeEventSubscriptions();
        EnsureInputSubscriptions();
        NotifyLifecycleInstalled();
    }

    private void ClearChains()
    {
        createLinkChain = null;
        createNodeChain = null;
        setPointerChain = null;
        setPointerPositionChain = null;
        virtualizeChain = null;
        validateConnectionChain = null;
        sendConnectionChain = null;
        receiveConnectionChain = null;
        resetVirtualLinkChain = null;
        submitChain = null;
        redoChain = null;
        undoChain = null;
        clearHistoryChain = null;
        markDirtyChain = null;
    }

    private void EnsureTreeEventSubscriptions()
    {
        var shouldSubscribe = Handlers.TreeEvents.Count > 0;
        if (shouldSubscribe == treeEventsSubscribed) return;

        treeEventsSubscribed = shouldSubscribe;
        if (shouldSubscribe)
        {
            NodeAdded += OnNodeAdded;
            NodeRemoved += OnNodeRemoved;
            LinkAdded += OnLinkAdded;
            LinkRemoved += OnLinkRemoved;
            VisibleItemAdded += OnVisibleItemAdded;
            VisibleItemRemoved += OnVisibleItemRemoved;
            Connecting += OnConnecting;
            Connected += OnConnected;
        }
        else
        {
            NodeAdded -= OnNodeAdded;
            NodeRemoved -= OnNodeRemoved;
            LinkAdded -= OnLinkAdded;
            LinkRemoved -= OnLinkRemoved;
            VisibleItemAdded -= OnVisibleItemAdded;
            VisibleItemRemoved -= OnVisibleItemRemoved;
            Connecting -= OnConnecting;
            Connected -= OnConnected;
        }
    }

    private void EnsureInputSubscriptions()
    {
        var shouldSubscribe = Handlers.Input.Count > 0;
        if (shouldSubscribe == inputSubscribed) return;

        inputSubscribed = shouldSubscribe;
        if (shouldSubscribe)
        {
            Input.PointerEntered += OnPointerEntered;
            Input.PointerExited += OnPointerExited;
            Input.PointerMoved += OnPointerMoved;
            Input.PointerPressed += OnPointerPressed;
            Input.PointerReleased += OnPointerReleased;
            Input.PointerWheelChanged += OnPointerWheelChanged;
            Input.KeyDown += OnKeyDown;
            Input.KeyUp += OnKeyUp;
        }
        else
        {
            Input.PointerEntered -= OnPointerEntered;
            Input.PointerExited -= OnPointerExited;
            Input.PointerMoved -= OnPointerMoved;
            Input.PointerPressed -= OnPointerPressed;
            Input.PointerReleased -= OnPointerReleased;
            Input.PointerWheelChanged -= OnPointerWheelChanged;
            Input.KeyDown -= OnKeyDown;
            Input.KeyUp -= OnKeyUp;
        }
    }

    private void UnsubscribeForwarding()
    {
        UnsubscribeEventSubscriptions();
    }

    private void UnsubscribeEventSubscriptions()
    {
        if (treeEventsSubscribed)
        {
            treeEventsSubscribed = false;
            NodeAdded -= OnNodeAdded;
            NodeRemoved -= OnNodeRemoved;
            LinkAdded -= OnLinkAdded;
            LinkRemoved -= OnLinkRemoved;
            VisibleItemAdded -= OnVisibleItemAdded;
            VisibleItemRemoved -= OnVisibleItemRemoved;
            Connecting -= OnConnecting;
            Connected -= OnConnected;
        }

        if (inputSubscribed)
        {
            inputSubscribed = false;
            Input.PointerEntered -= OnPointerEntered;
            Input.PointerExited -= OnPointerExited;
            Input.PointerMoved -= OnPointerMoved;
            Input.PointerPressed -= OnPointerPressed;
            Input.PointerReleased -= OnPointerReleased;
            Input.PointerWheelChanged -= OnPointerWheelChanged;
            Input.KeyDown -= OnKeyDown;
            Input.KeyUp -= OnKeyUp;
        }
    }

    private void OnNodeAdded(object? sender, INodeComponent node)
    {
        var listeners = Handlers.TreeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].NodeAdded(installedTree!, node);
    }

    private void OnNodeRemoved(object? sender, INodeComponent node)
    {
        var listeners = Handlers.TreeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].NodeRemoved(installedTree!, node);
    }

    private void OnLinkAdded(object? sender, ILinkComponent link)
    {
        var listeners = Handlers.TreeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].LinkAdded(installedTree!, link);
    }

    private void OnLinkRemoved(object? sender, ILinkComponent link)
    {
        var listeners = Handlers.TreeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].LinkRemoved(installedTree!, link);
    }

    private void OnVisibleItemAdded(object? sender, IWorkflowComponent item)
    {
        var listeners = Handlers.TreeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].VisibleItemAdded(installedTree!, item);
    }

    private void OnVisibleItemRemoved(object? sender, IWorkflowComponent item)
    {
        var listeners = Handlers.TreeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].VisibleItemRemoved(installedTree!, item);
    }

    private void OnConnecting(object? sender, ConnectionEventArgs args)
    {
        var listeners = Handlers.TreeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].Connecting(installedTree!, args);
    }

    private void OnConnected(object? sender, ConnectionEventArgs args)
    {
        var listeners = Handlers.TreeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].Connected(installedTree!, args);
    }

    private void OnPointerEntered(object? sender, PointerEnteredEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerEntered(component, a), args);

    private void OnPointerExited(object? sender, PointerExitedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerExited(component, a), args);

    private void OnPointerMoved(object? sender, PointerMovedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerMoved(component, a), args);

    private void OnPointerPressed(object? sender, PointerPressedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerPressed(component, a), args);

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerReleased(component, a), args);

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerWheelChanged(component, a), args);

    private void OnKeyDown(object? sender, KeyDownEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.KeyDown(component, a), args);

    private void OnKeyUp(object? sender, KeyUpEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.KeyUp(component, a), args);

    private void DispatchInput<TArgs>(
        InputDispatch<TArgs> dispatch, TArgs args) where TArgs : EventArgs
    {
        var listeners = Handlers.Input;
        var component = installedTree;
        if (component is null) return;
        for (var i = 0; i < listeners.Count; i++) dispatch(listeners[i], component, args);
    }

    private delegate void InputDispatch<TArgs>(
        IInputScopeHandler handler, IWorkflowComponent component, TArgs args) where TArgs : EventArgs;

    private void NotifyLifecycleInstalled()
    {
        if (lifecycleInstalled || !installed || installedTree is null) return;
        var lifecycle = LifecycleHandlers;
        if (lifecycle.Count == 0) return;

        lifecycleInstalled = true;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Installed(installedTree);
    }

    private void NotifyLifecycleUninstalling()
    {
        if (!lifecycleInstalled || installedTree is null) return;
        lifecycleInstalled = false;
        var lifecycle = LifecycleHandlers;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Uninstalling(installedTree);
    }

    private void NotifyLifecycleClosing()
    {
        if (installedTree is null) return;
        var lifecycle = LifecycleHandlers;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Closing(installedTree);
    }

    private void NotifyLifecycleClosed()
    {
        if (installedTree is null) return;
        var lifecycle = LifecycleHandlers;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Closed(installedTree);
    }

    private void OnRootChanged()
    {
        appliedGeneration = int.MinValue;
        if (graphScope is null) handlers = null;
        ResetForwarding();
        RaiseChanged();
        ApplyBinding(bindingHost?.Binding);
    }

    private void OnScopeHostChanged(object? sender, EventArgs args) => ResetForwarding();

    private void RaiseChanged()
    {
        var listeners = Changed;
        if (listeners is null) return;

        foreach (EventHandler listener in listeners.GetInvocationList())
        {
            try
            {
                listener(this, EventArgs.Empty);
            }
            catch
            {
                // 一个订阅者失败不能中断 scope 变更的其余通知。
            }
        }
    }

    private void DisposeGraphScope()
    {
        if (Interlocked.Exchange(ref graphScopeClosed, 1) != 0) return;

        handlers = null;
        scopedLayoutSolver = null;
        graphScope?.Dispose();
        graphScope = null;
        RaiseChanged();
    }

    private void OnBindingChanged(object? sender, GraphBindingChangedEventArgs e)
    {
        if (bindingHost is not null) ApplyBinding(observedBinding);
    }

    private void OnBindingResolved(object? sender, GraphBindingResolvedEventArgs e)
    {
        if (bindingHost is null) return;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = e.Binding;
        observedBinding.Changed += OnBindingChanged;
        ApplyBinding(observedBinding);
    }

    private void ApplyBinding(IGraphBinding? state)
    {
        if (!installed || installedTree is null) return;
        if (state is not null && !state.IsCurrent(state.Generation)) return;

        var generation = state?.Generation ?? int.MinValue;
        if (generation == appliedGeneration) return;
        appliedGeneration = generation;

        var host = state?.Host;
        if (TryLocate(host)) return;

        DetachBehavior(installedTree);
        behavior = Resolve<ITreeBehavior>(host);
        if (behavior is not null)
        {
            try
            {
                behavior.Attach(this, installedTree);
            }
            catch
            {
                behavior = null;
            }
        }

        ResetForwarding();
    }

    private void DetachBehavior(ITreeComponent tree)
    {
        if (behavior is null) return;
        try
        {
            behavior.Detach(this, tree);
        }
        catch
        {
            // A behavior failure must not strand the binding transition.
        }
        behavior = null;
    }

    private bool TryLocate(IGraphServiceHost? host)
    {
        var services = (host ?? this as IGraphServiceHost)?.Services;
        return TryLocateFrom(services, installedTree) ||
               TryLocateFrom(WorkflowServices.Root, installedTree);
    }

    private bool TryLocateFrom(IWorkflowServiceProvider? provider, ITreeComponent? tree)
    {
        if (provider is null || tree is null || !WorkflowBindingLookup.TryGet(provider, out IHelperLocator locator)) return false;
        var located = locator!.LocateTree(tree);
        if (located is null || ReferenceEquals(located, this) || located is IWorkflowContainerHelper) return false;
        tree.SetHelper(located);
        return true;
    }

    private TService? Resolve<TService>(IGraphServiceHost? host) where TService : class
        => WorkflowBindingLookup.Resolve<TService>(host ?? this);
}

/// <summary>
/// The default node helper when no explicit <c>[WorkflowBuilder.Node&lt;THelper&gt;]</c> is supplied. It forwards
/// execution and layout signals to the handlers registered in the tree's graph scope.
/// </summary>
public class ContainerNodeHelper : ContainerNodeHelper<INodeComponent>
{
}

/// <summary>Generic form of <see cref="ContainerNodeHelper"/>.</summary>
public class ContainerNodeHelper<T> : NodeHelper<T>, IWorkflowContainerHelper, IContainerScopeParticipant
    where T : class, INodeComponent
{
    void IContainerScopeParticipant.RebindScope() => ResetForwarding();

    private IWorkflowBindingHost? bindingHost;
    private INodeComponent? installedNode;
    private INodeReceiveBehavior? behavior;
    private int appliedGeneration = int.MinValue;
    private bool installed;
    private IDisposable? rootSubscription;
    private IGraphBinding? observedBinding;

    private IWorkflowScopeHost? scopeHost;
    private WorkflowScopeHandlers handlers = WorkflowScopeHandlers.Empty;
    private bool lifecycleInstalled;
    private bool nodeEventsSubscribed;
    private bool inputSubscribed;
    private WorkflowScopeHandlers chainHandlers = WorkflowScopeHandlers.Empty;
    private NodeReceiveNext? receiveChain;
    private NodeAccessNext? accessChain;
    private NodeAsyncNext? broadcastChain;
    private NodeAsyncNext? reverseBroadcastChain;
    private NodeSlotNext? createSlotChain;
    private NodeOffsetNext? moveChain;
    private NodeMoveByNext? moveByChain;
    private NodeAnchorNext? setAnchorChain;
    private NodeSizeNext? setSizeChain;
    private NodeActionNext? deleteChain;

    /// <inheritdoc />
    public override void Install(INodeComponent node)
    {
        base.Install(node);
        installedNode = node;
        installed = true;
        rootSubscription = WorkflowServices.SubscribeRootChanged(OnRootChanged);
        bindingHost = node as IWorkflowBindingHost;
        if (bindingHost is not null)
        {
            appliedGeneration = int.MinValue;
            bindingHost.BindingResolved += OnBindingResolved;
            ApplyBinding(bindingHost.Binding);
        }
        else
        {
            ApplyBinding(null);
        }

        ResetForwarding();
    }

    /// <inheritdoc />
    public override void Uninstall(INodeComponent node)
    {
        NotifyLifecycleUninstalling();
        UnsubscribeForwarding();
        if (bindingHost is not null) bindingHost.BindingResolved -= OnBindingResolved;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = null;
        rootSubscription?.Dispose();
        rootSubscription = null;
        bindingHost = null;
        installedNode = null;
        behavior = null;
        appliedGeneration = int.MinValue;
        installed = false;
        scopeHost = null;
        handlers = WorkflowScopeHandlers.Empty;
        ClearChains();
        base.Uninstall(node);
    }

    /// <inheritdoc />
    public override void Closing()
    {
        NotifyLifecycleClosing();
        UnsubscribeEventSubscriptions();
        base.Closing();
    }

    /// <inheritdoc />
    public override async Task CloseAsync()
    {
        var lifecycle = handlers.Lifecycle;
        if (lifecycle.Count == 0)
        {
            await base.CloseAsync().ConfigureAwait(false);
            return;
        }

        Func<Task> next = InvokeBaseCloseAsync;
        for (var i = lifecycle.Count - 1; i >= 0; i--)
        {
            var handler = lifecycle[i];
            var inner = next;
            next = () => handler.CloseAsync(installedNode!, inner);
        }

        await next().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override void Closed()
    {
        base.Closed();
        NotifyLifecycleClosed();
    }

    /// <inheritdoc />
    public override Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct)
    {
        var current = EnsureExecutionHandlers(context, null);
        if (current.Node.Count == 0)
            return behavior is null ? base.ReceiveAsync(context, ct) : behavior.ReceiveAsync(this, context, ct);

        var chain = receiveChain ??= WorkflowScopeChains.Compose(current.Node, ReceiveCore);
        return chain(installedNode!, context, ct);
    }

    /// <inheritdoc />
    public override Task<bool> AccessAsync(IAccessContext context, CancellationToken ct)
    {
        var current = EnsureExecutionHandlers(null, context);
        if (current.Node.Count == 0) return base.AccessAsync(context, ct);

        var chain = accessChain ??= WorkflowScopeChains.Compose(current.Node, AccessCore);
        return chain(installedNode!, context, ct);
    }

    /// <inheritdoc />
    public override Task BroadcastAsync(object? parameter, CancellationToken ct)
        => ForwardBroadcast(handlers, parameter, ct, reverse: false);

    /// <inheritdoc />
    public override Task ReverseBroadcastAsync(object? parameter, CancellationToken ct)
        => ForwardBroadcast(handlers, parameter, ct, reverse: true);

    /// <inheritdoc />
    public override void CreateSlot(ISlotComponent slot)
    {
        var nodeHandlers = handlers.Node;
        if (nodeHandlers.Count == 0)
        {
            base.CreateSlot(slot);
            return;
        }

        var chain = createSlotChain ??= WorkflowScopeChains.Compose(nodeHandlers, CreateSlotCore);
        chain(installedNode!, slot);
    }

    /// <inheritdoc />
    public override void Move(Offset offset)
    {
        var nodeHandlers = handlers.Node;
        if (nodeHandlers.Count == 0)
        {
            base.Move(offset);
            return;
        }

        var chain = moveChain ??= WorkflowScopeChains.Compose(nodeHandlers, MoveCore);
        chain(installedNode!, offset);
    }

    /// <inheritdoc />
    public override void MoveBy(double horizontal, double vertical)
    {
        var nodeHandlers = handlers.Node;
        if (nodeHandlers.Count == 0)
        {
            base.MoveBy(horizontal, vertical);
            return;
        }

        var chain = moveByChain ??= WorkflowScopeChains.Compose(nodeHandlers, MoveByCore);
        chain(installedNode!, horizontal, vertical);
    }

    /// <inheritdoc />
    public override void SetAnchor(Anchor anchor)
    {
        var nodeHandlers = handlers.Node;
        if (nodeHandlers.Count == 0)
        {
            base.SetAnchor(anchor);
            return;
        }

        var chain = setAnchorChain ??= WorkflowScopeChains.Compose(nodeHandlers, SetAnchorCore);
        chain(installedNode!, anchor);
    }

    /// <inheritdoc />
    public override void SetSize(Size size)
    {
        var nodeHandlers = handlers.Node;
        if (nodeHandlers.Count == 0)
        {
            base.SetSize(size);
            return;
        }

        var chain = setSizeChain ??= WorkflowScopeChains.Compose(nodeHandlers, SetSizeCore);
        chain(installedNode!, size);
    }

    /// <inheritdoc />
    public override void Delete()
    {
        var nodeHandlers = handlers.Node;
        if (nodeHandlers.Count == 0)
        {
            base.Delete();
            return;
        }

        var chain = deleteChain ??= WorkflowScopeChains.Compose(nodeHandlers, DeleteCore);
        chain(installedNode!);
    }

    private Task<object?> ReceiveCore(
        INodeComponent node, ITaskContext context, CancellationToken ct)
        => base.ReceiveAsync(context, ct);

    private Task<bool> AccessCore(
        INodeComponent node, IAccessContext context, CancellationToken ct)
        => base.AccessAsync(context, ct);

    private Task ForwardBroadcast(
        WorkflowScopeHandlers current, object? parameter, CancellationToken ct, bool reverse)
    {
        var nodeHandlers = current.Node;
        if (nodeHandlers.Count == 0)
            return reverse ? base.ReverseBroadcastAsync(parameter, ct) : base.BroadcastAsync(parameter, ct);

        if (reverse)
        {
            var chain = reverseBroadcastChain ??= WorkflowScopeChains.ComposeReverseBroadcast(
                nodeHandlers, ReverseBroadcastCore);
            return chain(installedNode!, parameter, ct);
        }

        var forward = broadcastChain ??= WorkflowScopeChains.ComposeBroadcast(
            nodeHandlers, BroadcastCore);
        return forward(installedNode!, parameter, ct);
    }

    private Task BroadcastCore(INodeComponent node, object? parameter, CancellationToken ct)
        => base.BroadcastAsync(parameter, ct);

    private Task ReverseBroadcastCore(INodeComponent node, object? parameter, CancellationToken ct)
        => base.ReverseBroadcastAsync(parameter, ct);

    private void CreateSlotCore(INodeComponent node, ISlotComponent slot) => base.CreateSlot(slot);

    private void MoveCore(INodeComponent node, Offset offset) => base.Move(offset);

    private void MoveByCore(INodeComponent node, double horizontal, double vertical)
        => base.MoveBy(horizontal, vertical);

    private void SetAnchorCore(INodeComponent node, Anchor anchor) => base.SetAnchor(anchor);

    private void SetSizeCore(INodeComponent node, Size size) => base.SetSize(size);

    private void DeleteCore(INodeComponent node) => base.Delete();

    private Task InvokeBaseCloseAsync() => base.CloseAsync();

    private WorkflowScopeHandlers EnsureExecutionHandlers(
        ITaskContext? taskContext, IAccessContext? accessContext)
    {
        var provider = (taskContext as IRunServiceHost)?.Services
            ?? (accessContext as ICompileServiceHost)?.Services;

        var current = provider is not null && scopeHost is not null
            ? scopeHost.Resolve(provider)
            : handlers;

        if (!ReferenceEquals(current, chainHandlers))
        {
            chainHandlers = current;
            ClearExecutionChains();
        }

        return current;
    }

    private void ClearExecutionChains()
    {
        receiveChain = null;
        accessChain = null;
        broadcastChain = null;
        reverseBroadcastChain = null;
        createSlotChain = null;
        moveChain = null;
        moveByChain = null;
        setAnchorChain = null;
        setSizeChain = null;
        deleteChain = null;
    }

    private void ClearChains() => ClearExecutionChains();

    private void ResetForwarding()
    {
        if (!installed || installedNode is null) return;

        UnsubscribeScopeHostChanged();
        var previousHandlers = handlers;
        var host = ContainerScopeSupport.Find(installedNode.Parent);
        var nextHandlers = host?.Handlers ?? WorkflowScopeHandlers.Empty;
        var changed = !ReferenceEquals(scopeHost, host) || !ReferenceEquals(previousHandlers, nextHandlers);

        if (changed && lifecycleInstalled) NotifyLifecycleUninstalling();

        scopeHost = host;
        SubscribeScopeHostChanged();
        handlers = nextHandlers;
        chainHandlers = nextHandlers;
        if (changed) lifecycleInstalled = false;
        ClearChains();
        EnsureNodeEventSubscriptions();
        EnsureInputSubscriptions();
        NotifyLifecycleInstalled();
    }

    private void SubscribeScopeHostChanged()
    {
        if (scopeHost is not null && !ReferenceEquals(scopeHost, this))
            scopeHost.Changed += OnScopeHostChanged;
    }

    private void UnsubscribeScopeHostChanged()
    {
        if (scopeHost is not null && !ReferenceEquals(scopeHost, this))
            scopeHost.Changed -= OnScopeHostChanged;
    }

    private void OnScopeHostChanged(object? sender, EventArgs args) => ResetForwarding();

    private void EnsureNodeEventSubscriptions()
    {
        var shouldSubscribe = handlers.NodeEvents.Count > 0;
        if (shouldSubscribe == nodeEventsSubscribed) return;

        nodeEventsSubscribed = shouldSubscribe;
        if (shouldSubscribe)
        {
            SlotAdded += OnSlotAdded;
            SlotRemoved += OnSlotRemoved;
            Moving += OnMoving;
            Moved += OnMoved;
            Resizing += OnResizing;
            Resized += OnResized;
            Deleting += OnDeleting;
            Deleted += OnDeleted;
        }
        else
        {
            SlotAdded -= OnSlotAdded;
            SlotRemoved -= OnSlotRemoved;
            Moving -= OnMoving;
            Moved -= OnMoved;
            Resizing -= OnResizing;
            Resized -= OnResized;
            Deleting -= OnDeleting;
            Deleted -= OnDeleted;
        }
    }

    private void EnsureInputSubscriptions()
    {
        var shouldSubscribe = handlers.Input.Count > 0;
        if (shouldSubscribe == inputSubscribed) return;

        inputSubscribed = shouldSubscribe;
        if (shouldSubscribe)
        {
            Input.PointerEntered += OnPointerEntered;
            Input.PointerExited += OnPointerExited;
            Input.PointerMoved += OnPointerMoved;
            Input.PointerPressed += OnPointerPressed;
            Input.PointerReleased += OnPointerReleased;
            Input.PointerWheelChanged += OnPointerWheelChanged;
            Input.KeyDown += OnKeyDown;
            Input.KeyUp += OnKeyUp;
        }
        else
        {
            Input.PointerEntered -= OnPointerEntered;
            Input.PointerExited -= OnPointerExited;
            Input.PointerMoved -= OnPointerMoved;
            Input.PointerPressed -= OnPointerPressed;
            Input.PointerReleased -= OnPointerReleased;
            Input.PointerWheelChanged -= OnPointerWheelChanged;
            Input.KeyDown -= OnKeyDown;
            Input.KeyUp -= OnKeyUp;
        }
    }

    private void UnsubscribeForwarding()
    {
        UnsubscribeScopeHostChanged();
        UnsubscribeEventSubscriptions();
    }

    private void UnsubscribeEventSubscriptions()
    {
        if (nodeEventsSubscribed)
        {
            nodeEventsSubscribed = false;
            SlotAdded -= OnSlotAdded;
            SlotRemoved -= OnSlotRemoved;
            Moving -= OnMoving;
            Moved -= OnMoved;
            Resizing -= OnResizing;
            Resized -= OnResized;
            Deleting -= OnDeleting;
            Deleted -= OnDeleted;
        }

        if (inputSubscribed)
        {
            inputSubscribed = false;
            Input.PointerEntered -= OnPointerEntered;
            Input.PointerExited -= OnPointerExited;
            Input.PointerMoved -= OnPointerMoved;
            Input.PointerPressed -= OnPointerPressed;
            Input.PointerReleased -= OnPointerReleased;
            Input.PointerWheelChanged -= OnPointerWheelChanged;
            Input.KeyDown -= OnKeyDown;
            Input.KeyUp -= OnKeyUp;
        }
    }

    private void OnSlotAdded(object? sender, ISlotComponent slot)
    {
        var listeners = handlers.NodeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].SlotAdded(installedNode!, slot);
    }

    private void OnSlotRemoved(object? sender, ISlotComponent slot)
    {
        var listeners = handlers.NodeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].SlotRemoved(installedNode!, slot);
    }

    private void OnMoving(object? sender, NodeMoveEventArgs args)
    {
        var listeners = handlers.NodeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].Moving(installedNode!, args);
    }

    private void OnMoved(object? sender, NodeMoveEventArgs args)
    {
        var listeners = handlers.NodeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].Moved(installedNode!, args);
    }

    private void OnResizing(object? sender, NodeResizeEventArgs args)
    {
        var listeners = handlers.NodeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].Resizing(installedNode!, args);
    }

    private void OnResized(object? sender, NodeResizeEventArgs args)
    {
        var listeners = handlers.NodeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].Resized(installedNode!, args);
    }

    private void OnDeleting(object? sender, NodeEventArgs args)
    {
        var listeners = handlers.NodeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].Deleting(installedNode!, args);
    }

    private void OnDeleted(object? sender, NodeEventArgs args)
    {
        var listeners = handlers.NodeEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].Deleted(installedNode!, args);
    }

    private void OnPointerEntered(object? sender, PointerEnteredEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerEntered(component, a), args);

    private void OnPointerExited(object? sender, PointerExitedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerExited(component, a), args);

    private void OnPointerMoved(object? sender, PointerMovedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerMoved(component, a), args);

    private void OnPointerPressed(object? sender, PointerPressedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerPressed(component, a), args);

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerReleased(component, a), args);

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerWheelChanged(component, a), args);

    private void OnKeyDown(object? sender, KeyDownEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.KeyDown(component, a), args);

    private void OnKeyUp(object? sender, KeyUpEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.KeyUp(component, a), args);

    private void DispatchInput<TArgs>(
        InputDispatch<TArgs> dispatch, TArgs args) where TArgs : EventArgs
    {
        var listeners = handlers.Input;
        var component = installedNode;
        if (component is null) return;
        for (var i = 0; i < listeners.Count; i++) dispatch(listeners[i], component, args);
    }

    private delegate void InputDispatch<TArgs>(
        IInputScopeHandler handler, IWorkflowComponent component, TArgs args) where TArgs : EventArgs;

    private void NotifyLifecycleInstalled()
    {
        if (lifecycleInstalled || !installed || installedNode is null) return;
        var lifecycle = handlers.Lifecycle;
        if (lifecycle.Count == 0) return;

        lifecycleInstalled = true;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Installed(installedNode);
    }

    private void NotifyLifecycleUninstalling()
    {
        if (!lifecycleInstalled || installedNode is null) return;
        lifecycleInstalled = false;
        var lifecycle = handlers.Lifecycle;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Uninstalling(installedNode);
    }

    private void NotifyLifecycleClosing()
    {
        if (installedNode is null) return;
        var lifecycle = handlers.Lifecycle;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Closing(installedNode);
    }

    private void NotifyLifecycleClosed()
    {
        if (installedNode is null) return;
        var lifecycle = handlers.Lifecycle;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Closed(installedNode);
    }

    private void OnRootChanged()
    {
        appliedGeneration = int.MinValue;
        ResetForwarding();
        ApplyBinding(bindingHost?.Binding);
    }

    private void OnBindingChanged(object? sender, GraphBindingChangedEventArgs e)
    {
        if (bindingHost is not null) ApplyBinding(observedBinding);
    }

    private void OnBindingResolved(object? sender, GraphBindingResolvedEventArgs e)
    {
        if (bindingHost is null) return;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = e.Binding;
        observedBinding.Changed += OnBindingChanged;
        ApplyBinding(observedBinding);
    }

    private void ApplyBinding(IGraphBinding? state)
    {
        if (!installed || installedNode is null) return;
        if (state is not null && !state.IsCurrent(state.Generation)) return;

        var generation = state?.Generation ?? int.MinValue;
        if (generation == appliedGeneration) return;
        appliedGeneration = generation;

        var host = state?.Host;
        if (TryLocate(host)) return;

        behavior = Resolve<INodeReceiveBehavior>(host);
        ResetForwarding();
    }

    private bool TryLocate(IGraphServiceHost? host)
    {
        var services = (host ?? scopeHost as IGraphServiceHost)?.Services;
        return TryLocateFrom(services, installedNode) ||
               TryLocateFrom(WorkflowServices.Root, installedNode);
    }

    private bool TryLocateFrom(IWorkflowServiceProvider? provider, INodeComponent? node)
    {
        if (provider is null || node is null || !WorkflowBindingLookup.TryGet(provider, out IHelperLocator locator)) return false;
        var located = locator!.LocateNode(node);
        if (located is null || ReferenceEquals(located, this) || located is IWorkflowContainerHelper) return false;
        node.SetHelper(located);
        return true;
    }

    private TService? Resolve<TService>(IGraphServiceHost? host) where TService : class
        => WorkflowBindingLookup.Resolve<TService>(host ?? scopeHost);
}

/// <summary>
/// The default slot helper when no explicit <c>[WorkflowBuilder.Slot&lt;THelper&gt;]</c> is supplied.
/// </summary>
public class ContainerSlotHelper : ContainerSlotHelper<ISlotComponent>
{
}

/// <summary>Generic form of <see cref="ContainerSlotHelper"/>.</summary>
public class ContainerSlotHelper<T> : SlotHelper<T>, IWorkflowContainerHelper, IContainerScopeParticipant
    where T : class, ISlotComponent
{
    void IContainerScopeParticipant.RebindScope() => ResetForwarding();

    private IWorkflowBindingHost? bindingHost;
    private ISlotComponent? installedSlot;
    private ISlotBehavior? behavior;
    private int appliedGeneration = int.MinValue;
    private bool installed;
    private IDisposable? rootSubscription;
    private IGraphBinding? observedBinding;

    private IWorkflowScopeHost? scopeHost;
    private WorkflowScopeHandlers handlers = WorkflowScopeHandlers.Empty;
    private bool lifecycleInstalled;
    private bool slotEventsSubscribed;
    private bool inputSubscribed;
    private SlotChannelNext? setChannelChain;
    private SlotActionNext? updateStateChain;
    private SlotActionNext? sendConnectionChain;
    private SlotActionNext? receiveConnectionChain;
    private SlotActionNext? deleteChain;

    /// <inheritdoc />
    public override void Install(ISlotComponent slot)
    {
        base.Install(slot);
        installedSlot = slot;
        installed = true;
        rootSubscription = WorkflowServices.SubscribeRootChanged(OnRootChanged);
        bindingHost = slot as IWorkflowBindingHost;
        if (bindingHost is not null)
        {
            appliedGeneration = int.MinValue;
            bindingHost.BindingResolved += OnBindingResolved;
            ApplyBinding(bindingHost.Binding);
        }
        else
        {
            ApplyBinding(null);
        }

        ResetForwarding();
    }

    /// <inheritdoc />
    public override void Uninstall(ISlotComponent slot)
    {
        NotifyLifecycleUninstalling();
        UnsubscribeForwarding();
        if (bindingHost is not null) bindingHost.BindingResolved -= OnBindingResolved;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = null;
        rootSubscription?.Dispose();
        rootSubscription = null;
        bindingHost = null;
        installedSlot = null;
        appliedGeneration = int.MinValue;
        installed = false;
        scopeHost = null;
        handlers = WorkflowScopeHandlers.Empty;
        ClearChains();
        DetachBehavior(slot);
        base.Uninstall(slot);
    }

    /// <inheritdoc />
    public override void Closing()
    {
        NotifyLifecycleClosing();
        UnsubscribeEventSubscriptions();
        base.Closing();
    }

    /// <inheritdoc />
    public override async Task CloseAsync()
    {
        var lifecycle = handlers.Lifecycle;
        if (lifecycle.Count == 0)
        {
            await base.CloseAsync().ConfigureAwait(false);
            return;
        }

        Func<Task> next = InvokeBaseCloseAsync;
        for (var i = lifecycle.Count - 1; i >= 0; i--)
        {
            var handler = lifecycle[i];
            var inner = next;
            next = () => handler.CloseAsync(installedSlot!, inner);
        }

        await next().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override void Closed()
    {
        base.Closed();
        NotifyLifecycleClosed();
    }

    /// <inheritdoc />
    public override void SetChannel(SlotChannel channel)
    {
        var slotHandlers = handlers.Slot;
        if (slotHandlers.Count == 0)
        {
            base.SetChannel(channel);
            return;
        }

        var chain = setChannelChain ??= WorkflowScopeChains.Compose(slotHandlers, SetChannelCore);
        chain(installedSlot!, channel);
    }

    /// <inheritdoc />
    public override void UpdateState()
    {
        var slotHandlers = handlers.Slot;
        if (slotHandlers.Count == 0)
        {
            base.UpdateState();
            return;
        }

        var chain = updateStateChain ??= WorkflowScopeChains.ComposeUpdateState(slotHandlers, UpdateStateCore);
        chain(installedSlot!);
    }

    /// <inheritdoc />
    public override void SendConnection()
    {
        var slotHandlers = handlers.Slot;
        if (slotHandlers.Count == 0)
        {
            base.SendConnection();
            return;
        }

        var chain = sendConnectionChain ??= WorkflowScopeChains.ComposeSendConnection(
            slotHandlers, SendConnectionCore);
        chain(installedSlot!);
    }

    /// <inheritdoc />
    public override void ReceiveConnection()
    {
        var slotHandlers = handlers.Slot;
        if (slotHandlers.Count == 0)
        {
            base.ReceiveConnection();
            return;
        }

        var chain = receiveConnectionChain ??= WorkflowScopeChains.ComposeReceiveConnection(
            slotHandlers, ReceiveConnectionCore);
        chain(installedSlot!);
    }

    /// <inheritdoc />
    public override void Delete()
    {
        var slotHandlers = handlers.Slot;
        if (slotHandlers.Count == 0)
        {
            base.Delete();
            return;
        }

        var chain = deleteChain ??= WorkflowScopeChains.ComposeDelete(slotHandlers, DeleteCore);
        chain(installedSlot!);
    }

    private void SetChannelCore(ISlotComponent slot, SlotChannel channel) => base.SetChannel(channel);

    private void UpdateStateCore(ISlotComponent slot) => base.UpdateState();

    private void SendConnectionCore(ISlotComponent slot) => base.SendConnection();

    private void ReceiveConnectionCore(ISlotComponent slot) => base.ReceiveConnection();

    private void DeleteCore(ISlotComponent slot) => base.Delete();

    private Task InvokeBaseCloseAsync() => base.CloseAsync();

    private void ClearChains()
    {
        setChannelChain = null;
        updateStateChain = null;
        sendConnectionChain = null;
        receiveConnectionChain = null;
        deleteChain = null;
    }

    private void ResetForwarding()
    {
        if (!installed || installedSlot is null) return;

        UnsubscribeScopeHostChanged();
        var previousHandlers = handlers;
        var host = ContainerScopeSupport.Find(installedSlot.Parent?.Parent);
        var nextHandlers = host?.Handlers ?? WorkflowScopeHandlers.Empty;
        var changed = !ReferenceEquals(scopeHost, host) || !ReferenceEquals(previousHandlers, nextHandlers);

        if (changed && lifecycleInstalled) NotifyLifecycleUninstalling();

        scopeHost = host;
        SubscribeScopeHostChanged();
        handlers = nextHandlers;
        if (changed) lifecycleInstalled = false;
        ClearChains();
        EnsureSlotEventSubscriptions();
        EnsureInputSubscriptions();
        NotifyLifecycleInstalled();
    }

    private void SubscribeScopeHostChanged()
    {
        if (scopeHost is not null) scopeHost.Changed += OnScopeHostChanged;
    }

    private void UnsubscribeScopeHostChanged()
    {
        if (scopeHost is not null) scopeHost.Changed -= OnScopeHostChanged;
    }

    private void OnScopeHostChanged(object? sender, EventArgs args) => ResetForwarding();

    private void EnsureSlotEventSubscriptions()
    {
        var shouldSubscribe = handlers.SlotEvents.Count > 0;
        if (shouldSubscribe == slotEventsSubscribed) return;

        slotEventsSubscribed = shouldSubscribe;
        if (shouldSubscribe)
        {
            TargetAdded += OnTargetAdded;
            TargetRemoved += OnTargetRemoved;
            SourceAdded += OnSourceAdded;
            SourceRemoved += OnSourceRemoved;
            ChannelChanging += OnChannelChanging;
            ChannelChanged += OnChannelChanged;
        }
        else
        {
            TargetAdded -= OnTargetAdded;
            TargetRemoved -= OnTargetRemoved;
            SourceAdded -= OnSourceAdded;
            SourceRemoved -= OnSourceRemoved;
            ChannelChanging -= OnChannelChanging;
            ChannelChanged -= OnChannelChanged;
        }
    }

    private void EnsureInputSubscriptions()
    {
        var shouldSubscribe = handlers.Input.Count > 0;
        if (shouldSubscribe == inputSubscribed) return;

        inputSubscribed = shouldSubscribe;
        if (shouldSubscribe)
        {
            Input.PointerEntered += OnPointerEntered;
            Input.PointerExited += OnPointerExited;
            Input.PointerMoved += OnPointerMoved;
            Input.PointerPressed += OnPointerPressed;
            Input.PointerReleased += OnPointerReleased;
            Input.PointerWheelChanged += OnPointerWheelChanged;
            Input.KeyDown += OnKeyDown;
            Input.KeyUp += OnKeyUp;
        }
        else
        {
            Input.PointerEntered -= OnPointerEntered;
            Input.PointerExited -= OnPointerExited;
            Input.PointerMoved -= OnPointerMoved;
            Input.PointerPressed -= OnPointerPressed;
            Input.PointerReleased -= OnPointerReleased;
            Input.PointerWheelChanged -= OnPointerWheelChanged;
            Input.KeyDown -= OnKeyDown;
            Input.KeyUp -= OnKeyUp;
        }
    }

    private void UnsubscribeForwarding()
    {
        UnsubscribeScopeHostChanged();
        UnsubscribeEventSubscriptions();
    }

    private void UnsubscribeEventSubscriptions()
    {
        if (slotEventsSubscribed)
        {
            slotEventsSubscribed = false;
            TargetAdded -= OnTargetAdded;
            TargetRemoved -= OnTargetRemoved;
            SourceAdded -= OnSourceAdded;
            SourceRemoved -= OnSourceRemoved;
            ChannelChanging -= OnChannelChanging;
            ChannelChanged -= OnChannelChanged;
        }

        if (inputSubscribed)
        {
            inputSubscribed = false;
            Input.PointerEntered -= OnPointerEntered;
            Input.PointerExited -= OnPointerExited;
            Input.PointerMoved -= OnPointerMoved;
            Input.PointerPressed -= OnPointerPressed;
            Input.PointerReleased -= OnPointerReleased;
            Input.PointerWheelChanged -= OnPointerWheelChanged;
            Input.KeyDown -= OnKeyDown;
            Input.KeyUp -= OnKeyUp;
        }
    }

    private void OnTargetAdded(object? sender, ISlotComponent target)
    {
        var listeners = handlers.SlotEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].TargetAdded(installedSlot!, target);
    }

    private void OnTargetRemoved(object? sender, ISlotComponent target)
    {
        var listeners = handlers.SlotEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].TargetRemoved(installedSlot!, target);
    }

    private void OnSourceAdded(object? sender, ISlotComponent source)
    {
        var listeners = handlers.SlotEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].SourceAdded(installedSlot!, source);
    }

    private void OnSourceRemoved(object? sender, ISlotComponent source)
    {
        var listeners = handlers.SlotEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].SourceRemoved(installedSlot!, source);
    }

    private void OnChannelChanging(object? sender, SlotChannelEventArgs args)
    {
        var listeners = handlers.SlotEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].ChannelChanging(installedSlot!, args);
    }

    private void OnChannelChanged(object? sender, SlotChannelEventArgs args)
    {
        var listeners = handlers.SlotEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].ChannelChanged(installedSlot!, args);
    }

    private void OnPointerEntered(object? sender, PointerEnteredEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerEntered(component, a), args);

    private void OnPointerExited(object? sender, PointerExitedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerExited(component, a), args);

    private void OnPointerMoved(object? sender, PointerMovedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerMoved(component, a), args);

    private void OnPointerPressed(object? sender, PointerPressedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerPressed(component, a), args);

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerReleased(component, a), args);

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerWheelChanged(component, a), args);

    private void OnKeyDown(object? sender, KeyDownEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.KeyDown(component, a), args);

    private void OnKeyUp(object? sender, KeyUpEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.KeyUp(component, a), args);

    private void DispatchInput<TArgs>(
        InputDispatch<TArgs> dispatch, TArgs args) where TArgs : EventArgs
    {
        var listeners = handlers.Input;
        var component = installedSlot;
        if (component is null) return;
        for (var i = 0; i < listeners.Count; i++) dispatch(listeners[i], component, args);
    }

    private delegate void InputDispatch<TArgs>(
        IInputScopeHandler handler, IWorkflowComponent component, TArgs args) where TArgs : EventArgs;

    private void NotifyLifecycleInstalled()
    {
        if (lifecycleInstalled || !installed || installedSlot is null) return;
        var lifecycle = handlers.Lifecycle;
        if (lifecycle.Count == 0) return;

        lifecycleInstalled = true;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Installed(installedSlot);
    }

    private void NotifyLifecycleUninstalling()
    {
        if (!lifecycleInstalled || installedSlot is null) return;
        lifecycleInstalled = false;
        var lifecycle = handlers.Lifecycle;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Uninstalling(installedSlot);
    }

    private void NotifyLifecycleClosing()
    {
        if (installedSlot is null) return;
        var lifecycle = handlers.Lifecycle;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Closing(installedSlot);
    }

    private void NotifyLifecycleClosed()
    {
        if (installedSlot is null) return;
        var lifecycle = handlers.Lifecycle;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Closed(installedSlot);
    }

    private void OnRootChanged()
    {
        appliedGeneration = int.MinValue;
        ResetForwarding();
        ApplyBinding(bindingHost?.Binding);
    }

    private void OnBindingChanged(object? sender, GraphBindingChangedEventArgs e)
    {
        if (bindingHost is not null) ApplyBinding(observedBinding);
    }

    private void OnBindingResolved(object? sender, GraphBindingResolvedEventArgs e)
    {
        if (bindingHost is null) return;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = e.Binding;
        observedBinding.Changed += OnBindingChanged;
        ApplyBinding(observedBinding);
    }

    private void ApplyBinding(IGraphBinding? state)
    {
        if (!installed || installedSlot is null) return;
        if (state is not null && !state.IsCurrent(state.Generation)) return;

        var generation = state?.Generation ?? int.MinValue;
        if (generation == appliedGeneration) return;
        appliedGeneration = generation;

        var host = state?.Host;
        if (TryLocate(host)) return;

        DetachBehavior(installedSlot);
        behavior = Resolve<ISlotBehavior>(host);
        if (behavior is not null)
        {
            try
            {
                behavior.Attach(this, installedSlot);
            }
            catch
            {
                behavior = null;
            }
        }

        ResetForwarding();
    }

    private void DetachBehavior(ISlotComponent slot)
    {
        if (behavior is null) return;
        try
        {
            behavior.Detach(this, slot);
        }
        catch
        {
        }
        behavior = null;
    }

    private bool TryLocate(IGraphServiceHost? host)
    {
        var services = (host ?? scopeHost as IGraphServiceHost)?.Services;
        return TryLocateFrom(services, installedSlot) ||
               TryLocateFrom(WorkflowServices.Root, installedSlot);
    }

    private bool TryLocateFrom(IWorkflowServiceProvider? provider, ISlotComponent? slot)
    {
        if (provider is null || slot is null || !WorkflowBindingLookup.TryGet(provider, out IHelperLocator locator)) return false;
        var located = locator!.LocateSlot(slot);
        if (located is null || ReferenceEquals(located, this) || located is IWorkflowContainerHelper) return false;
        slot.SetHelper(located);
        return true;
    }

    private TService? Resolve<TService>(IGraphServiceHost? host) where TService : class
        => WorkflowBindingLookup.Resolve<TService>(host ?? scopeHost);
}

/// <summary>
/// The default link helper when no explicit <c>[WorkflowBuilder.Link&lt;THelper&gt;]</c> is supplied.
/// </summary>
public class ContainerLinkHelper : ContainerLinkHelper<ILinkComponent>
{
}

/// <summary>Generic form of <see cref="ContainerLinkHelper"/>.</summary>
public class ContainerLinkHelper<T> : LinkHelper<T>, IWorkflowContainerHelper, IContainerScopeParticipant
    where T : class, ILinkComponent
{
    void IContainerScopeParticipant.RebindScope() => ResetForwarding();

    private IWorkflowBindingHost? bindingHost;
    private ILinkComponent? installedLink;
    private ILinkBehavior? behavior;
    private int appliedGeneration = int.MinValue;
    private bool installed;
    private IDisposable? rootSubscription;
    private IGraphBinding? observedBinding;

    private IWorkflowScopeHost? scopeHost;
    private WorkflowScopeHandlers handlers = WorkflowScopeHandlers.Empty;
    private bool lifecycleInstalled;
    private bool linkEventsSubscribed;
    private bool inputSubscribed;
    private LinkCurveNext? setCurveChain;
    private LinkHitNext? containsChain;
    private LinkActionNext? deleteChain;

    /// <inheritdoc />
    public override void Install(ILinkComponent link)
    {
        base.Install(link);
        installedLink = link;
        installed = true;
        rootSubscription = WorkflowServices.SubscribeRootChanged(OnRootChanged);
        bindingHost = link as IWorkflowBindingHost;
        if (bindingHost is not null)
        {
            appliedGeneration = int.MinValue;
            bindingHost.BindingResolved += OnBindingResolved;
            ApplyBinding(bindingHost.Binding);
        }
        else
        {
            ApplyBinding(null);
        }

        ResetForwarding();
    }

    /// <inheritdoc />
    public override void Uninstall(ILinkComponent link)
    {
        NotifyLifecycleUninstalling();
        UnsubscribeForwarding();
        if (bindingHost is not null) bindingHost.BindingResolved -= OnBindingResolved;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = null;
        rootSubscription?.Dispose();
        rootSubscription = null;
        bindingHost = null;
        installedLink = null;
        appliedGeneration = int.MinValue;
        installed = false;
        scopeHost = null;
        handlers = WorkflowScopeHandlers.Empty;
        ClearChains();
        DetachBehavior(link);
        base.Uninstall(link);
    }

    /// <inheritdoc />
    public override void Closing()
    {
        NotifyLifecycleClosing();
        UnsubscribeEventSubscriptions();
        base.Closing();
    }

    /// <inheritdoc />
    public override async Task CloseAsync()
    {
        var lifecycle = handlers.Lifecycle;
        if (lifecycle.Count == 0)
        {
            await base.CloseAsync().ConfigureAwait(false);
            return;
        }

        Func<Task> next = InvokeBaseCloseAsync;
        for (var i = lifecycle.Count - 1; i >= 0; i--)
        {
            var handler = lifecycle[i];
            var inner = next;
            next = () => handler.CloseAsync(installedLink!, inner);
        }

        await next().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override void Closed()
    {
        base.Closed();
        NotifyLifecycleClosed();
    }

    /// <inheritdoc />
    public override void SetCurve(LinkCurve? curve, object? visual = null)
    {
        var linkHandlers = handlers.Link;
        if (linkHandlers.Count == 0)
        {
            base.SetCurve(curve, visual);
            return;
        }

        var chain = setCurveChain ??= WorkflowScopeChains.Compose(linkHandlers, SetCurveCore);
        chain(installedLink!, curve, visual);
    }

    /// <inheritdoc />
    public override bool Contains(double x, double y, double radius)
    {
        var linkHandlers = handlers.Link;
        if (linkHandlers.Count == 0) return base.Contains(x, y, radius);

        var chain = containsChain ??= WorkflowScopeChains.Compose(linkHandlers, ContainsCore);
        return chain(installedLink!, x, y, radius);
    }

    /// <inheritdoc />
    public override void Delete()
    {
        var linkHandlers = handlers.Link;
        if (linkHandlers.Count == 0)
        {
            base.Delete();
            return;
        }

        var chain = deleteChain ??= WorkflowScopeChains.ComposeDelete(linkHandlers, DeleteCore);
        chain(installedLink!);
    }

    private void SetCurveCore(ILinkComponent link, LinkCurve? curve, object? visual)
        => base.SetCurve(curve, visual);

    private bool ContainsCore(ILinkComponent link, double x, double y, double radius)
        => base.Contains(x, y, radius);

    private void DeleteCore(ILinkComponent link) => base.Delete();

    private Task InvokeBaseCloseAsync() => base.CloseAsync();

    private void ClearChains()
    {
        setCurveChain = null;
        containsChain = null;
        deleteChain = null;
    }

    private void ResetForwarding()
    {
        if (!installed || installedLink is null) return;

        UnsubscribeScopeHostChanged();
        var previousHandlers = handlers;
        var host = ContainerScopeSupport.Find(
            installedLink.Sender?.Parent?.Parent ?? installedLink.Receiver?.Parent?.Parent);
        var nextHandlers = host?.Handlers ?? WorkflowScopeHandlers.Empty;
        var changed = !ReferenceEquals(scopeHost, host) || !ReferenceEquals(previousHandlers, nextHandlers);

        if (changed && lifecycleInstalled) NotifyLifecycleUninstalling();

        scopeHost = host;
        SubscribeScopeHostChanged();
        handlers = nextHandlers;
        if (changed) lifecycleInstalled = false;
        ClearChains();
        EnsureLinkEventSubscriptions();
        EnsureInputSubscriptions();
        NotifyLifecycleInstalled();
    }

    private void SubscribeScopeHostChanged()
    {
        if (scopeHost is not null) scopeHost.Changed += OnScopeHostChanged;
    }

    private void UnsubscribeScopeHostChanged()
    {
        if (scopeHost is not null) scopeHost.Changed -= OnScopeHostChanged;
    }

    private void OnScopeHostChanged(object? sender, EventArgs args) => ResetForwarding();

    private void EnsureLinkEventSubscriptions()
    {
        var shouldSubscribe = handlers.LinkEvents.Count > 0;
        if (shouldSubscribe == linkEventsSubscribed) return;

        linkEventsSubscribed = shouldSubscribe;
        if (shouldSubscribe) CurveChanged += OnCurveChanged;
        else CurveChanged -= OnCurveChanged;
    }

    private void EnsureInputSubscriptions()
    {
        var shouldSubscribe = handlers.Input.Count > 0;
        if (shouldSubscribe == inputSubscribed) return;

        inputSubscribed = shouldSubscribe;
        if (shouldSubscribe)
        {
            Input.PointerEntered += OnPointerEntered;
            Input.PointerExited += OnPointerExited;
            Input.PointerMoved += OnPointerMoved;
            Input.PointerPressed += OnPointerPressed;
            Input.PointerReleased += OnPointerReleased;
            Input.PointerWheelChanged += OnPointerWheelChanged;
            Input.KeyDown += OnKeyDown;
            Input.KeyUp += OnKeyUp;
        }
        else
        {
            Input.PointerEntered -= OnPointerEntered;
            Input.PointerExited -= OnPointerExited;
            Input.PointerMoved -= OnPointerMoved;
            Input.PointerPressed -= OnPointerPressed;
            Input.PointerReleased -= OnPointerReleased;
            Input.PointerWheelChanged -= OnPointerWheelChanged;
            Input.KeyDown -= OnKeyDown;
            Input.KeyUp -= OnKeyUp;
        }
    }

    private void UnsubscribeForwarding()
    {
        UnsubscribeScopeHostChanged();
        UnsubscribeEventSubscriptions();
    }

    private void UnsubscribeEventSubscriptions()
    {
        if (linkEventsSubscribed)
        {
            linkEventsSubscribed = false;
            CurveChanged -= OnCurveChanged;
        }

        if (inputSubscribed)
        {
            inputSubscribed = false;
            Input.PointerEntered -= OnPointerEntered;
            Input.PointerExited -= OnPointerExited;
            Input.PointerMoved -= OnPointerMoved;
            Input.PointerPressed -= OnPointerPressed;
            Input.PointerReleased -= OnPointerReleased;
            Input.PointerWheelChanged -= OnPointerWheelChanged;
            Input.KeyDown -= OnKeyDown;
            Input.KeyUp -= OnKeyUp;
        }
    }

    private void OnCurveChanged(object? sender, EventArgs args)
    {
        var listeners = handlers.LinkEvents;
        for (var i = 0; i < listeners.Count; i++) listeners[i].CurveChanged(installedLink!);
    }

    private void OnPointerEntered(object? sender, PointerEnteredEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerEntered(component, a), args);

    private void OnPointerExited(object? sender, PointerExitedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerExited(component, a), args);

    private void OnPointerMoved(object? sender, PointerMovedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerMoved(component, a), args);

    private void OnPointerPressed(object? sender, PointerPressedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerPressed(component, a), args);

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerReleased(component, a), args);

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.PointerWheelChanged(component, a), args);

    private void OnKeyDown(object? sender, KeyDownEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.KeyDown(component, a), args);

    private void OnKeyUp(object? sender, KeyUpEventArgs args) => DispatchInput(
        static (handler, component, a) => handler.KeyUp(component, a), args);

    private void DispatchInput<TArgs>(
        InputDispatch<TArgs> dispatch, TArgs args) where TArgs : EventArgs
    {
        var listeners = handlers.Input;
        var component = installedLink;
        if (component is null) return;
        for (var i = 0; i < listeners.Count; i++) dispatch(listeners[i], component, args);
    }

    private delegate void InputDispatch<TArgs>(
        IInputScopeHandler handler, IWorkflowComponent component, TArgs args) where TArgs : EventArgs;

    private void NotifyLifecycleInstalled()
    {
        if (lifecycleInstalled || !installed || installedLink is null) return;
        var lifecycle = handlers.Lifecycle;
        if (lifecycle.Count == 0) return;

        lifecycleInstalled = true;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Installed(installedLink);
    }

    private void NotifyLifecycleUninstalling()
    {
        if (!lifecycleInstalled || installedLink is null) return;
        lifecycleInstalled = false;
        var lifecycle = handlers.Lifecycle;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Uninstalling(installedLink);
    }

    private void NotifyLifecycleClosing()
    {
        if (installedLink is null) return;
        var lifecycle = handlers.Lifecycle;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Closing(installedLink);
    }

    private void NotifyLifecycleClosed()
    {
        if (installedLink is null) return;
        var lifecycle = handlers.Lifecycle;
        for (var i = 0; i < lifecycle.Count; i++) lifecycle[i].Closed(installedLink);
    }

    private void OnRootChanged()
    {
        appliedGeneration = int.MinValue;
        ResetForwarding();
        ApplyBinding(bindingHost?.Binding);
    }

    private void OnBindingChanged(object? sender, GraphBindingChangedEventArgs e)
    {
        if (bindingHost is not null) ApplyBinding(observedBinding);
    }

    private void OnBindingResolved(object? sender, GraphBindingResolvedEventArgs e)
    {
        if (bindingHost is null) return;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = e.Binding;
        observedBinding.Changed += OnBindingChanged;
        ApplyBinding(observedBinding);
    }

    private void ApplyBinding(IGraphBinding? state)
    {
        if (!installed || installedLink is null) return;
        if (state is not null && !state.IsCurrent(state.Generation)) return;

        var generation = state?.Generation ?? int.MinValue;
        if (generation == appliedGeneration) return;
        appliedGeneration = generation;

        var host = state?.Host;
        if (TryLocate(host)) return;

        DetachBehavior(installedLink);
        behavior = Resolve<ILinkBehavior>(host);
        if (behavior is not null)
        {
            try
            {
                behavior.Attach(this, installedLink);
            }
            catch
            {
                behavior = null;
            }
        }

        ResetForwarding();
    }

    private void DetachBehavior(ILinkComponent link)
    {
        if (behavior is null) return;
        try
        {
            behavior.Detach(this, link);
        }
        catch
        {
        }
        behavior = null;
    }

    private bool TryLocate(IGraphServiceHost? host)
    {
        var services = (host ?? scopeHost as IGraphServiceHost)?.Services;
        return TryLocateFrom(services, installedLink) ||
               TryLocateFrom(WorkflowServices.Root, installedLink);
    }

    private bool TryLocateFrom(IWorkflowServiceProvider? provider, ILinkComponent? link)
    {
        if (provider is null || link is null || !WorkflowBindingLookup.TryGet(provider, out IHelperLocator locator)) return false;
        var located = locator!.LocateLink(link);
        if (located is null || ReferenceEquals(located, this) || located is IWorkflowContainerHelper) return false;
        link.SetHelper(located);
        return true;
    }

    private TService? Resolve<TService>(IGraphServiceHost? host) where TService : class
        => WorkflowBindingLookup.Resolve<TService>(host ?? scopeHost);
}

internal interface IContainerScopeParticipant
{
    void RebindScope();
}

internal interface IContainerTreeScopeHost
{
    bool IsAttached { get; }
}

internal static class ContainerScopeSupport
{
    internal static IWorkflowScopeHost? Find(ITreeComponent? tree)
    {
        if (tree is IWorkflowScopeHost direct) return direct;

        var helper = tree?.GetHelper() as IWorkflowScopeHost;
        if (helper is IContainerTreeScopeHost host && !host.IsAttached) return null;
        return helper;
    }
}

internal static class WorkflowBindingLookup
{
    public static bool TryGet<TService>(IWorkflowServiceProvider provider, out TService value) where TService : class
    {
        try
        {
            return provider.TryGet(out value);
        }
        catch (InvalidOperationException)
        {
            value = null!;
            return false;
        }
    }

    public static TService? Resolve<TService>(IGraphServiceHost? host) where TService : class
    {
        if (host?.Services is { } services && TryGet(services, out TService found)) return found;
        return WorkflowServices.Root is { } root && TryGet(root, out TService fallback) ? fallback : null;
    }
}
