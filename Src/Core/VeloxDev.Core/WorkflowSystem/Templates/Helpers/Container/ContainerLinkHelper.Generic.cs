using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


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
