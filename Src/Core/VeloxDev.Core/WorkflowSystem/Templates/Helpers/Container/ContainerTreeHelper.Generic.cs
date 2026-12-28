using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

using VeloxDev.WorkflowSystem.Input;
namespace VeloxDev.WorkflowSystem;


/// <summary>Generic form of <see cref="ContainerTreeHelper"/>.</summary>
public class ContainerTreeHelper<T> : TreeHelper<T>, IWorkflowContainerHelper, IWorkflowScopeHost,
    IContainerScopeParticipant, IContainerTreeScopeHost, IWorkflowServiceBinder, IWorkflowServiceRootSink
    where T : class, ITreeComponent
{
    private IWorkflowBindingHost? bindingHost;
    private ITreeComponent? installedTree;
    private ITreeBehavior? behavior;
    private int appliedGeneration = int.MinValue;
    private bool installed;
    private IWorkflowServiceRoot? root;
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
    private TreeVirtualLinkNext? createVirtualLinkChain;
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

    /// <summary>Creates a helper with virtualization on and an explicit prefetch range.</summary>
    /// <param name="cellSize">The cell size of the spatial grid.</param>
    /// <param name="prefetchRange">The static prefetch range, in canvas units, added around each virtualization query region; zero disables it.</param>
    public ContainerTreeHelper(double cellSize, double prefetchRange) : base(cellSize, prefetchRange)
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

            var currentRoot = Volatile.Read(ref root);
            if (graphScope is null && currentRoot is not null)
            {
                lock (graphScopeGate)
                {
                    if (graphScope is null && currentRoot is not null)
                        graphScope = WorkflowScopeFactory.Create(WorkflowScopeKind.Graph, currentRoot);
                }
            }

            return (IWorkflowServiceProvider?)graphScope ?? currentRoot;
        }
    }

    void IWorkflowServiceBinder.BindServices(IWorkflowServiceRoot services)
    {
        if (services is null) throw new ArgumentNullException(nameof(services));
        if (Volatile.Read(ref graphScopeClosed) != 0)
            throw new ObjectDisposedException(GetType().FullName);

        // 树自己实现 graph host 时，Helper 的 Services 会转发给树，绑定必须落在树身上。
        if (installedTree is IWorkflowServiceBinder treeBinder && !ReferenceEquals(treeBinder, this))
        {
            treeBinder.BindServices(services);
            return;
        }

        if (ReferenceEquals(Volatile.Read(ref root), services)) return;

        ReplaceGraphScope();
        Volatile.Write(ref root, services);
        OnRootChanged();
    }

    void IWorkflowServiceRootSink.NotifyServicesChanged() => OnRootChanged();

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
        if (Handlers.Tree.Count > 0) RefreshVirtualLink();
    }

    /// <inheritdoc />
    public override void Uninstall(ITreeComponent tree)
    {
        NotifyLifecycleUninstalling();
        UnsubscribeForwarding();
        if (bindingHost is not null) bindingHost.BindingResolved -= OnBindingResolved;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = null;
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
    public override ILinkComponent CreateVirtualLink()
    {
        if (installedTree is null) return base.CreateVirtualLink();

        var treeHandlers = Handlers.Tree;
        if (treeHandlers.Count == 0) return base.CreateVirtualLink();

        var chain = createVirtualLinkChain ??=
            WorkflowScopeChains.Compose(treeHandlers, CreateVirtualLinkCore);
        return chain(installedTree);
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

    private ILinkComponent CreateVirtualLinkCore(ITreeComponent tree) => base.CreateVirtualLink();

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
        createVirtualLinkChain = null;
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
        RefreshVirtualLink();
    }

    // 根 scope 换掉后按新 scope 的处理器重建虚拟链接；新链接的 Binding 挂到本 helper 这个 graph host。
    private void RefreshVirtualLink()
    {
        if (installedTree is not { } tree) return;

        var link = CreateVirtualLink();
        tree.VirtualLink = link;
        if (link is IWorkflowBindingHost host && host.Binding is IGraphBindingControl control)
            control.SetGraphHost(this);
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

        IWorkflowServiceScope? scope;
        lock (graphScopeGate)
        {
            handlers = null;
            scopedLayoutSolver = null;
            scope = graphScope;
            graphScope = null;
            Volatile.Write(ref root, null);
        }

        scope?.Dispose();
        RaiseChanged();
    }

    // 换 root：旧 graph scope 连同按它解析的缓存一起丢弃，但不把 graphScopeClosed 置位，随后按新 root 重建。
    private void ReplaceGraphScope()
    {
        IWorkflowServiceScope? scope;
        lock (graphScopeGate)
        {
            handlers = null;
            scopedLayoutSolver = null;
            scope = graphScope;
            graphScope = null;
            Interlocked.Exchange(ref graphScopeClosed, 0);
        }

        scope?.Dispose();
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
        return TryLocateFrom(services, installedTree);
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
