using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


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
