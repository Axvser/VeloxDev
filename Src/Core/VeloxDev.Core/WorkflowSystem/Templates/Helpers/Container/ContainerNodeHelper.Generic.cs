using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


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
