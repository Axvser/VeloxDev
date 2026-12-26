using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using VeloxDev.TimeLine;

using VeloxDev.WorkflowSystem.Input;
namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Routes a GUI's pointer and keyboard input to the workflow components under it. Adapters translate their
/// platform's input into the standard arguments and hand it here; hosts and component views subscribe on the
/// components instead of re-deriving anything per platform.
///
/// The route owns exactly one piece of state — which component the pointer is on — so a host can read it without
/// keeping its own bookkeeping. It performs <b>no</b> action of its own: deleting a link, highlighting it, opening a
/// menu are all the host's, written where they can be seen and changed (see <c>IInputEvents</c>).
/// </summary>
/// <remarks>
/// <para>
/// The adapter decides <b>what</b> was hit (its own gesture logic already knows) and passes it as
/// <see cref="PointerEventArgs.Target"/>; this class decides <b>who hears about it</b> — the target first,
/// then its ancestors, each of them seeing the same argument instance and the same
/// <see cref="WorkflowEventHandle"/>. A handler therefore runs <b>before</b> the framework's own reaction, and can
/// suppress it (<see cref="WorkflowEventHandle.PreventDefault"/>) or keep the event from going further up
/// (<see cref="WorkflowEventHandle.StopPropagation"/>).
/// </para>
/// <para>
/// There is one instance per tree, created on first use and kept as long as the tree lives — the same shape the
/// per-component hubs used to have, so an adapter and a host still meet at one call.
/// </para>
/// </remarks>
/// <seealso cref="IInputEvents"/>
public sealed class WorkflowInput
{
    // 一棵树一个：与树同寿，适配器与宿主都用这个调用取它。
    private static readonly ConditionalWeakTable<ITreeComponent, WorkflowInput> Instances = new();

    private readonly ITreeComponent tree;
    private IWorkflowComponent? pointerTarget;
    private object? pointerCaptureOwner;
    private Func<PointerEventArgs, bool>? pointerCaptureScope;
    private ISlotComponent? connectionSender;
    private ISlotComponent? previewReceiver;
    private ConnectionPreviewState previewState;
    private ConnectionCheck? previewCheck;
    private IDisposable? connectionCancelScope;
    private const string OverflowTickChannel = "SurfaceOverflow";
    private const int OverflowTickIntervalMs = 16;

    private double overflowDriveX;
    private double overflowDriveY;
    private long overflowLastStepTimestamp;
    private SurfaceOverflowContext? activeOverflowContext;
    private ISurfaceOverflowHandler? activeOverflowHandler;
    private ISurfaceOverflowRegionDetector? explicitOverflowDetector;
    private ISurfaceOverflowHandler? explicitOverflowHandler;
    private IWorkflowServiceProvider? overflowScopedFrom;
    private ISurfaceOverflowRegionDetector? scopedOverflowDetector;
    private ISurfaceOverflowHandler? scopedOverflowHandler;
    private SurfaceOverflowTicker? overflowTicker;
    private bool overflowTickerActive;
    private int overflowTickQueued;
    private int pointerGestureDepth;
    private readonly List<CancelScope> cancelScopes = new();

    /// <summary>Creates the input route for one tree.</summary>
    /// <param name="tree">The tree whose components receive input.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    public WorkflowInput(ITreeComponent tree)
    {
        this.tree = tree ?? throw new ArgumentNullException(nameof(tree));
        if (tree.GetHelper() is ITreeHelper helper)
        {
            helper.LinkRemoved += OnLinkRemoved;
            helper.NodeRemoved += OnNodeRemoved;
        }
    }

    /// <summary>
    /// The one input route for this tree, created on first use and kept as long as the tree lives.
    /// </summary>
    /// <param name="tree">The tree to route input for.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    public static WorkflowInput For(ITreeComponent tree)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        return Instances.GetValue(tree, static t => new WorkflowInput(t));
    }

    /// <summary>The tree this route belongs to — the one an adapter passes to <see cref="For"/>.</summary>
    public ITreeComponent Tree => tree;

    /// <summary>
    /// The component the pointer is currently on, or <see langword="null"/> when it is over empty canvas. Maintained
    /// by <see cref="Route(PointerEventArgs)"/> unless <see cref="IsSuspended"/> is set.
    /// </summary>
    public IWorkflowComponent? PointerTarget => pointerTarget;

    /// <summary>
    /// The detector that decides whether a dragged element has entered an overflow trigger region.
    /// An explicit assignment wins; otherwise the tree's graph scope is queried for
    /// <see cref="ISurfaceOverflowRegionDetector"/>, falling back to
    /// <see cref="DefaultSurfaceOverflowRegionDetector.Instance"/>.
    /// </summary>
    public ISurfaceOverflowRegionDetector OverflowRegionDetector
    {
        get => explicitOverflowDetector ?? ResolveScopedOverflowDetector() ?? DefaultSurfaceOverflowRegionDetector.Instance;
        set => explicitOverflowDetector = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// The handler that drives each overflow step. An explicit assignment wins; otherwise the tree's graph scope
    /// is queried for <see cref="ISurfaceOverflowHandler"/>, falling back to
    /// <see cref="DefaultSurfaceOverflowHandler.Instance"/>.
    /// </summary>
    public ISurfaceOverflowHandler OverflowHandler
    {
        get => explicitOverflowHandler ?? ResolveScopedOverflowHandler() ?? DefaultSurfaceOverflowHandler.Instance;
        set => explicitOverflowHandler = value ?? throw new ArgumentNullException(nameof(value));
    }

    private ISurfaceOverflowRegionDetector? ResolveScopedOverflowDetector()
    {
        RefreshOverflowScopeServices();
        return scopedOverflowDetector;
    }

    private ISurfaceOverflowHandler? ResolveScopedOverflowHandler()
    {
        RefreshOverflowScopeServices();
        return scopedOverflowHandler;
    }

    // 图作用域服务按 provider 身份缓存；树重绑到新 root 后 provider 引用变化会重新解析。
    private void RefreshOverflowScopeServices()
    {
        var host = tree as IGraphServiceHost ?? tree.GetHelper() as IGraphServiceHost;
        var provider = host?.Services;
        if (ReferenceEquals(provider, overflowScopedFrom)) return;

        overflowScopedFrom = provider;
        scopedOverflowDetector = null;
        scopedOverflowHandler = null;
        if (provider is null) return;

        if (WorkflowBindingLookup.TryGet<ISurfaceOverflowRegionDetector>(provider, out var detector))
            scopedOverflowDetector = detector;
        if (WorkflowBindingLookup.TryGet<ISurfaceOverflowHandler>(provider, out var handler))
            scopedOverflowHandler = handler;
    }

    /// <summary>Raised after an overflow step (immediate or FixedUpdate-driven) changes the layout or scroll viewport.</summary>
    public event EventHandler<SurfaceOverflowSteppedEventArgs>? OverflowStepped;

    internal void RemoveCancelScope(CancelScope scope) => cancelScopes.Remove(scope);

    /// <summary>Clears the smoothed auto-scroll drive accumulated by the overflow pipeline.</summary>
    public void ResetOverflowDrive()
    {
        overflowDriveX = 0d;
        overflowDriveY = 0d;
    }

    /// <summary>Stops continuous overflow driving and clears the active request and smoothed drive.</summary>
    public void ClearOverflowRequest()
    {
        activeOverflowContext = null;
        activeOverflowHandler = null;
        ResetOverflowDrive();
        StopOverflowTicker();
    }

    /// <summary>
    /// Replaces the active overflow context's expected viewport without stepping it, so a caller that follows
    /// the scroll delta (for example a dragged group pinned to its screen position) keeps the detector seeing
    /// the element inside the region on the next FixedUpdate.
    /// </summary>
    /// <param name="expectedViewport">The new expected viewport in collapsed canvas-local coordinates.</param>
    public void UpdateOverflowExpectedViewport(Viewport expectedViewport)
    {
        if (activeOverflowContext is not null)
        {
            activeOverflowContext.ExpectedViewport = expectedViewport;
        }
    }

    /// <summary>Runs one overflow detection/scroll step for the active request, if any.</summary>
    /// <returns>The step result, or <see cref="SurfaceOverflowResult.None"/> when no request is active.</returns>
    public SurfaceOverflowResult AdvanceOverflow()
    {
        if (activeOverflowContext is not { } context) return SurfaceOverflowResult.None;
        RefreshOverflowViewport(context);
        var target = new SurfaceOverflowTarget(tree, tree.Layout, Scroller, Surface, ScrollHost, this);
        var result = (activeOverflowHandler ?? OverflowHandler).Handle(context, target);
        overflowLastStepTimestamp = Stopwatch.GetTimestamp();
        if (result.Changed)
        {
            OverflowStepped?.Invoke(this, new SurfaceOverflowSteppedEventArgs(result));
        }
        return result;
    }

    // 固定帧驱动：元素仍在检测区域内时持续检测并滚动，直到离开区域或被清除。
    internal void TickOverflowFromFixedUpdate()
    {
        if (activeOverflowContext is null || !IsOverflowTickDue()) return;

        var hostContext = (tree.GetHelper() as IWorkflowHostContext)?.HostContext;
        if (hostContext is not null && !ReferenceEquals(SynchronizationContext.Current, hostContext))
        {
            if (Interlocked.Exchange(ref overflowTickQueued, 1) != 0) return;
            try
            {
                hostContext.Post(_ =>
                {
                    Interlocked.Exchange(ref overflowTickQueued, 0);
                    if (activeOverflowContext is not null && IsOverflowTickDue()) _ = AdvanceOverflow();
                }, null);
            }
            catch
            {
                Interlocked.Exchange(ref overflowTickQueued, 0);
            }
            return;
        }

        _ = AdvanceOverflow();
    }

    private bool IsOverflowTickDue()
    {
        var now = Stopwatch.GetTimestamp();
        var interval = Stopwatch.Frequency * OverflowTickIntervalMs / 1000L;
        return now - overflowLastStepTimestamp >= interval;
    }

    private void RefreshOverflowViewport(SurfaceOverflowContext context)
    {
        if (ScrollHost is not { } host || tree.Layout is not { } layout) return;
        context.CurrentViewport = new Viewport(
            host.HorizontalOffset - layout.ActualOffset.Horizontal,
            host.VerticalOffset - layout.ActualOffset.Vertical,
            host.ViewportWidth,
            host.ViewportHeight);
    }

    private void EnsureOverflowTicker()
    {
        if (overflowTickerActive) return;
        overflowTicker ??= new SurfaceOverflowTicker(this);
        if (!TickManager.IsRunning(OverflowTickChannel))
        {
            TickManager.SetFixedUpdateInterval(OverflowTickIntervalMs, OverflowTickChannel);
            TickManager.Start(OverflowTickChannel);
        }
        TickManager.RegisterBehaviourWeak(overflowTicker, OverflowTickChannel);
        overflowTickerActive = true;
    }

    private void StopOverflowTicker()
    {
        if (!overflowTickerActive || overflowTicker is null) return;
        overflowTickerActive = false;
        TickManager.UnregisterBehaviour(overflowTicker, OverflowTickChannel);
    }

    private static SurfaceOverflowContext CloneOverflowContext(SurfaceOverflowContext source) => new()
    {
        Context = source.Context,
        CurrentViewport = source.CurrentViewport,
        ExpectedViewport = source.ExpectedViewport,
        Actions = source.Actions,
    };

    // 按当前检出驱动力做指数平滑，提供加速/减速的顺滑滚动。
    internal void StepOverflowDrive(double targetX, double targetY, double smoothing)
    {
        var factor = Math.Max(0d, Math.Min(1d, smoothing));
        overflowDriveX = targetX == 0d ? 0d : overflowDriveX + (targetX - overflowDriveX) * factor;
        overflowDriveY = targetY == 0d ? 0d : overflowDriveY + (targetY - overflowDriveY) * factor;
        if (Math.Abs(overflowDriveX) < 1e-6d) overflowDriveX = 0d;
        if (Math.Abs(overflowDriveY) < 1e-6d) overflowDriveY = 0d;
    }

    internal double OverflowDriveX => overflowDriveX;

    internal double OverflowDriveY => overflowDriveY;

    /// <summary>The link the pointer is currently on, or <see langword="null"/> — <see cref="PointerTarget"/> as a link.</summary>
    public ILinkComponent? HoveredLink => pointerTarget as ILinkComponent;

    /// <summary>The port a connection drag started from, or <see langword="null"/> when no drag is in progress.</summary>
    public ISlotComponent? ConnectionSender => connectionSender;

    /// <summary>The candidate port under the pointer during a connection drag, or <see langword="null"/>.</summary>
    public ISlotComponent? PreviewReceiver => previewReceiver;

    /// <summary>The current stage of the connection drag.</summary>
    public ConnectionPreviewState PreviewState => previewState;

    /// <summary>
    /// The check for the candidate under the pointer, or <see langword="null"/> when the pointer is not over a
    /// candidate. Invalid candidates still carry a check, so a view can explain why they are red.
    /// </summary>
    public ConnectionCheck? PreviewCheck => previewCheck;

    /// <summary>
    /// Raised whenever <see cref="ConnectionSender"/>, <see cref="PreviewReceiver"/> or <see cref="PreviewState"/>
    /// changes. A link view subscribes here to paint the rubber band per stage; it does not decide the connection.
    /// </summary>
    public event EventHandler<ConnectionPreviewEventArgs>? PreviewChanged;

    /// <summary>
    /// Raised once for a new candidate the framework would accept, before it is marked as a valid target. A
    /// subscriber can refuse it for this preview only; it can never turn a framework refusal into a pass.
    /// </summary>
    /// <remarks>
    /// Not raised on every pointer move: the same candidate is reported once, and again only when
    /// <see cref="StandardEx.WorkflowTreeEx.StandardRefreshConnectionPreview"/> is called explicitly. Use that
    /// method after an asynchronous check completes. The release-time
    /// <see cref="ITreeEvents.Connecting"/> veto remains the final decision.
    /// </remarks>
    public event EventHandler<ConnectionPreviewValidatingEventArgs>? PreviewValidating;

    /// <summary>Starts (or replaces) the connection drag's sender and resets the candidate.</summary>
    internal void SetConnectionSender(ISlotComponent? sender)
    {
        if (sender is null)
        {
            ClearConnectionPreview();
            return;
        }

        if (ReferenceEquals(connectionSender, sender)) return;

        ClearConnectionSender();
        connectionSender = sender;
        ClearPreviewReceiver();
        previewCheck = null;
        SetPreviewState(ConnectionPreviewState.Started);
        connectionCancelScope?.Dispose();
        connectionCancelScope = PushCancelScope(CancelConnectionDrag);
        RaisePreviewChanged();
    }

    private bool CancelConnectionDrag()
    {
        if (connectionSender is null) return false;
        ClearConnectionPreview();
        return true;
    }

    /// <summary>Records the candidate port under the pointer and the check computed for it.</summary>
    internal void SetConnectionPreview(ISlotComponent? receiver, ConnectionCheck check)
    {
        if (connectionSender is null)
        {
            ClearConnectionPreview();
            return;
        }

        var nextCheck = receiver is null ? (ConnectionCheck?)null : check;
        var next = receiver is null
            ? ConnectionPreviewState.Started
            : check.IsValid ? ConnectionPreviewState.ValidTarget : ConnectionPreviewState.InvalidTarget;

        if (ReferenceEquals(previewReceiver, receiver)
            && previewState == next
            && Nullable.Equals(previewCheck, nextCheck))
        {
            return;
        }

        ClearPreviewReceiver();
        previewReceiver = receiver;
        previewCheck = nextCheck;

        if (receiver is not null)
        {
            receiver.State |= SlotState.PreviewReceiver;
            receiver.GetHelper().UpdateState();
        }

        SetPreviewState(next);
        RaisePreviewChanged();
    }

    /// <summary>Ends the drag preview and clears both ports' preview state.</summary>
    internal void ClearConnectionPreview()
    {
        if (connectionSender is null && previewReceiver is null && previewState == ConnectionPreviewState.None)
            return;

        connectionCancelScope?.Dispose();
        connectionCancelScope = null;
        ClearConnectionSender();
        ClearPreviewReceiver();
        previewCheck = null;
        SetPreviewState(ConnectionPreviewState.None);
        RaisePreviewChanged();
    }

    private void ClearConnectionSender()
    {
        if (connectionSender is { } sender)
        {
            sender.State &= ~SlotState.PreviewSender;
            sender.GetHelper().UpdateState();
        }

        connectionSender = null;
    }

    private void ClearPreviewReceiver()
    {
        if (previewReceiver is not null)
        {
            previewReceiver.State &= ~SlotState.PreviewReceiver;
            previewReceiver.GetHelper().UpdateState();
        }

        previewReceiver = null;
    }

    private void SetPreviewState(ConnectionPreviewState state)
    {
        previewState = state;
        if (tree.VirtualLink is IConnectionPreviewLink link) link.SetPreview(state);
    }

    /// <summary>Lets subscribers refuse a framework-valid candidate for this preview.</summary>
    internal ConnectionCheck RaisePreviewValidating(
        ISlotComponent sender, ISlotComponent receiver, ConnectionCheck check)
    {
        var handler = PreviewValidating;
        if (handler is null) return check;

        var args = new ConnectionPreviewValidatingEventArgs(sender, receiver, check);
        handler.Invoke(this, args);
        return args.Check;
    }

    private void RaisePreviewChanged()
        => PreviewChanged?.Invoke(
            this, new ConnectionPreviewEventArgs(connectionSender, previewReceiver, previewState, previewCheck));

    /// <summary>
    /// Reach either side of a drawn line, in the same units the curves were published in. An adapter passes this
    /// into <see cref="LinkHitTestEx.HitTestVisibleLinks"/> when it resolves a link target on a shared surface.
    /// </summary>
    public double HitRadius { get; set; } = LinkHitTestEx.DefaultHitRadius;

    /// <summary>
    /// When set, pointer movement no longer updates <see cref="PointerTarget"/>. A host that has opened its own
    /// popup raises this while it is open, so the move that got the pointer there — and the exit that follows when
    /// the pointer travels onto the popup — do not clear the very selection the popup is about to act on.
    /// </summary>
    public bool IsSuspended { get; set; }

    /// <summary>
    /// Whether a host currently holds the pointer capture on this route.
    /// </summary>
    public bool IsPointerCaptured => pointerCaptureOwner is not null;

    /// <summary>
    /// Whether a host-owned pointer gesture is currently active.
    /// </summary>
    public bool IsPointerGestureActive => pointerGestureDepth > 0;

    /// <summary>
    /// Marks the start of a host-owned pointer gesture that must keep receiving moves and releases over overlays.
    /// </summary>
    public void BeginPointerGesture() => pointerGestureDepth++;

    /// <summary>
    /// Marks the end of a gesture previously opened by <see cref="BeginPointerGesture"/>.
    /// </summary>
    public void EndPointerGesture()
    {
        if (pointerGestureDepth > 0) pointerGestureDepth--;
    }

    /// <summary>
    /// Claims pointer events for a host-owned gesture. While the capture is held and
    /// <paramref name="scope"/> accepts the event, the event reaches only the tree: the component under the
    /// pointer and its ancestors do not receive it, no component enter/leave is synthesized, and
    /// <see cref="PointerTarget"/> clears.
    /// </summary>
    /// <param name="owner">The capture owner; pass the same object to <see cref="ReleasePointerCapture"/>.</param>
    /// <param name="scope">Which pointer events belong to the capture, or <see langword="null"/> to capture all of them.</param>
    /// <exception cref="ArgumentNullException"><paramref name="owner"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Another owner already holds the capture.</exception>
    public void CapturePointer(object owner, Func<PointerEventArgs, bool>? scope = null)
    {
        if (owner is null) throw new ArgumentNullException(nameof(owner));
        if (pointerCaptureOwner is not null && !ReferenceEquals(pointerCaptureOwner, owner))
            throw new InvalidOperationException("Another host already holds the pointer capture.");

        pointerCaptureOwner = owner;
        pointerCaptureScope = scope;
    }

    /// <summary>
    /// Releases the pointer capture when <paramref name="owner"/> is the current owner.
    /// </summary>
    /// <param name="owner">The capture owner.</param>
    /// <returns><see langword="true"/> when this owner held the capture.</returns>
    public bool ReleasePointerCapture(object owner)
    {
        if (owner is null) return false;
        if (!ReferenceEquals(pointerCaptureOwner, owner)) return false;

        pointerCaptureOwner = null;
        pointerCaptureScope = null;
        return true;
    }

    /// <summary>
    /// How a subscriber scrolls this surface after taking a wheel over, or <see langword="null"/> until an adapter
    /// registers one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The wheel belongs to the adapter: it keeps the platform's scroll container from scrolling the workflow
    /// surface and applies the scroll itself, so <see cref="WorkflowEventHandle.PreventDefault"/> on a
    /// <see cref="PointerWheelEventArgs"/> means the surface does not scroll this time. A subscriber that sets it
    /// has taken that wheel over, and scrolls through here — the alternative is one platform branch per host.
    /// </para>
    /// <para>
    /// Unlike the rest of this type it is not the route's own state: an adapter writes it while it is attached, and
    /// clears it when it detaches, so a host reads it as a capability that may not be there.
    /// </para>
    /// </remarks>
    public IWorkflowSurfaceScroller? Scroller { get; set; }

    /// <summary>The surface aggregate when the registered scroller is a <see cref="IWorkflowSurface"/>.</summary>
    public IWorkflowSurface? Surface => Scroller as IWorkflowSurface;

    /// <summary>The platform scroll host an adapter registers while attached, or <see langword="null"/>.</summary>
    public ISurfaceScrollHost? ScrollHost { get; set; }

    /// <summary>Whether the Escape default preset is installed on this route.</summary>
    public bool IsEscapePresetEnabled { get; private set; }

    /// <summary>Installs the default Escape preset on this route.</summary>
    public void EnableEscapePreset() => IsEscapePresetEnabled = true;

    /// <summary>
    /// How a host centers this surface on a canvas-local point, or <see langword="null"/> until an adapter registers one.
    /// </summary>
    /// <remarks>
    /// The absolute companion of <see cref="Scroller"/>: that one turns a wheel delta into a scroll, this one
    /// places a target point at the viewport center. Like the scroller it is written by an adapter while attached
    /// and cleared when it detaches, so a host reads it as an optional capability.
    /// <see cref="StandardEx.WorkflowNavigationEx"/> uses it to locate nodes, slots and links.
    /// </remarks>
    public IWorkflowSurfaceNavigator? Navigator { get; set; }

    /// <summary>Routes a pointer event to the target and its ancestors, then applies the framework's own reaction.</summary>
    /// <param name="e">The event to route.</param>
    /// <exception cref="ArgumentNullException"><paramref name="e"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// When the pointer moves onto a different component, both ends of that change are told first: the one it left
    /// through a <see cref="PointerExitedEventArgs"/> of its own, the one it arrived at through a
    /// <see cref="PointerEnteredEventArgs"/> of its own, each carrying this event's position. A component
    /// can therefore subscribe to its own helper alone and hear its whole hover — it does not have to watch every
    /// other component's events and compare targets.
    /// </remarks>
    public void Route(PointerEventArgs e)
    {
        if (e is null) throw new ArgumentNullException(nameof(e));
        if (e is PointerPressedEventArgs or PointerReleasedEventArgs) ClearOverflowRequest();

        try
        {
            if (TryRouteCaptured(e)) return;

            EnterAndLeaveTargets(e);

            if (Bubble(e)) return;

            ApplyDefault(e);
        }
        finally
        {
            // 池化事件在同步路由结束时归还；适配器仍可在返回后立刻读它的句柄（见 PointerEventPool 的约定）。
            if (e is IPooledPointerEventArgs)
            {
                PointerEventPool.Return(e);
            }
        }
    }

    /// <summary>Registers a handler for the current transient step (a gesture, menu or popup) that Escape can cancel first.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="cancel"/> is <see langword="null"/>.</exception>
    /// <param name="cancel">Returns <see langword="true"/> when the step was active and cancelled; <see langword="false"/> when already finished.</param>
    /// <returns>A scope that removes the handler when disposed.</returns>
    public IDisposable PushCancelScope(Func<bool> cancel)
    {
        if (cancel is null) throw new ArgumentNullException(nameof(cancel));
        var scope = new CancelScope(this, cancel);
        cancelScopes.Add(scope);
        return scope;
    }

    /// <summary>Applies the Escape default preset: cancel the current transient step first; clear the selection only when no step is active.</summary>
    /// <returns>What the preset did.</returns>
    public EscapePresetAction ApplyEscapePreset()
    {
        for (var i = cancelScopes.Count - 1; i >= 0; i--)
        {
            var scope = cancelScopes[i];
            if (scope.IsDisposed) { cancelScopes.RemoveAt(i); continue; }
            if (scope.Invoke())
            {
                scope.Dispose();
                return EscapePresetAction.CancelledStep;
            }
            // 底层自检说当前步骤已结束：摘掉，继续找更早的步骤。
            scope.Dispose();
        }

        return WorkflowSelection.For(tree).Clear() > 0
            ? EscapePresetAction.ClearedSelection
            : EscapePresetAction.None;
    }

    /// <summary>
    /// Registers the active overflow context, performs one immediate step and keeps the FixedUpdate ticker
    /// driving it while the element remains in the detector's overflow region.
    /// </summary>
    /// <param name="context">The overflow context.</param>
    /// <returns>The result of the immediate step.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    public SurfaceOverflowResult RequestOverflow(SurfaceOverflowContext context)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        return StartContinuousOverflow(context, OverflowHandler);
    }

    private SurfaceOverflowResult StartContinuousOverflow(SurfaceOverflowContext context, ISurfaceOverflowHandler handler)
    {
        activeOverflowContext = CloneOverflowContext(context);
        activeOverflowHandler = handler;
        EnsureOverflowTicker();
        return AdvanceOverflow();
    }

    /// <summary>Handles one surface overflow signal with <paramref name="handler"/>.</summary>
    /// <param name="context">The overflow context.</param>
    /// <param name="handler">The handler; receives the context and the core objects.</param>
    /// <returns>The handler result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="handler"/> is <see langword="null"/>.</exception>
    public SurfaceOverflowResult RequestOverflow(SurfaceOverflowContext context, ISurfaceOverflowHandler handler)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        if (ReferenceEquals(handler, DefaultSurfaceOverflowHandler.Instance))
        {
            return StartContinuousOverflow(context, DefaultSurfaceOverflowHandler.Instance);
        }

        var target = new SurfaceOverflowTarget(tree, tree.Layout, Scroller, Surface, ScrollHost, this);
        return handler.Handle(context, target);
    }

    /// <summary>Routes a key event to the target and its ancestors, then applies the framework's own reaction.</summary>
    /// <param name="e">The event to route.</param>
    /// <exception cref="ArgumentNullException"><paramref name="e"/> is <see langword="null"/>.</exception>
    public void Route(KeyEventArgs e)
    {
        if (e is null) throw new ArgumentNullException(nameof(e));

        // 按键除已安装的 Escape 预设外没有默认动作，其余交给宿主。
        try
        {
            var prevented = Bubble(e);
            if (!prevented && IsEscapePresetEnabled && e is KeyDownEventArgs { Key: InputKey.Escape, IsRepeat: false })
            {
                ApplyEscapePreset();
            }
        }
        finally
        {
            // 池化键事件在同步路由结束时归还；适配器仍可在返回后立刻读它的句柄（见 KeyEventPool 的约定）。
            if (e is IPooledKeyEventArgs)
            {
                KeyEventPool.Return(e);
            }
        }
    }

    // 宿主捕获期间：事件以「空白画布」身份落到树上，目标组件收不到，也不合成换目标的 Enter/Exit；
    // 原来悬停着的目标只补一次退出，避免高亮留在别人身上。
    private bool TryRouteCaptured(PointerEventArgs e)
    {
        if (pointerCaptureOwner is null) return false;
        if (pointerCaptureScope is not null && !pointerCaptureScope(e)) return false;

        if (pointerTarget is not null)
        {
            var previous = pointerTarget;
            pointerTarget = null;
            Bubble(new PointerExitedEventArgs(
                e is IPooledPointerEventArgs ? (Anchor)e.Position.Clone() : e.Position,
                e.Modifiers, e.Source, previous, new WorkflowEventHandle()));
        }

        var target = e.Target;
        e.Target = null;
        try
        {
            Bubble(e);
        }
        finally
        {
            e.Target = target;
        }

        return true;
    }

    // 指针换了目标：先给留下那个发一次 Exited，再给新那个发一次 Entered，然后才是这一条本身。
    // 逐组件订阅因此只需要 enter/leave 两件事，不必盯着每一条别人的事件比 target。
    // Exited 与 Entered 本身不合成 —— 那两条就是这件事本身，适配器已经按平台的意思报过了。
    //
    // ⚠ 这两条**各自是一个独立的动作**（「离开了 A」「进入了 B」），所以各自领一个新句柄。这与
    // 「一个动作一个句柄」不冲突：那里的「动作」指它们本身，不指触发它们的这次移动。
    // ⚠ 返回值**故意丢掉**：框架对「指针进来了」没有自己的手可执行，`PreventDefault` 在这两条上
    // 没有消费者；而 `StopPropagation` 照样有用 —— 它截断的是这一条自己的冒泡，在 `Bubble` 里就生效了。
    private void EnterAndLeaveTargets(PointerEventArgs e)
    {
        if (e is PointerExitedEventArgs or PointerEnteredEventArgs) return;

        var previous = pointerTarget;
        if (ReferenceEquals(previous, e.Target)) return;

        // 池化来源的 Position 会被下一次租借改写，而这里合成的两条是全新的、可被订阅者留存的实例 ——
        // 位置必须跟它们一起脱离池；只在换目标时付这一份，不在每次移动。
        var position = e is IPooledPointerEventArgs ? (Anchor)e.Position.Clone() : e.Position;

        if (previous is not null)
        {
            Bubble(new PointerExitedEventArgs(
                position, e.Modifiers, e.Source, previous, new WorkflowEventHandle()));
        }

        if (e.Target is not null)
        {
            Bubble(new PointerEnteredEventArgs(
                position, e.Modifiers, e.Source, e.Target, new WorkflowEventHandle()));
        }
    }

    // 冒泡：目标先看到，再逐级上溯。返 true 表示这次被否决 —— 框架默认动作整体不执行。
    //
    // 不写成共享的迭代器：Chain 的 yield 每趟都分配一具状态机，而这是每次指针移动都要走的路。
    private bool Bubble(PointerEventArgs e)
    {
        var prevented = false;

        switch (e.Target)
        {
            case ISlotComponent slot:
                if (RaiseInput(slot.GetHelper(), e, ref prevented)) return true;
                if (slot.Parent is { } owner && RaiseInput(owner.GetHelper(), e, ref prevented)) return true;
                break;

            case INodeComponent node:
                if (RaiseInput(node.GetHelper(), e, ref prevented)) return true;
                break;

            case ILinkComponent link:
                if (RaiseInput(link.GetHelper(), e, ref prevented)) return true;
                break;
        }

        RaiseInput(tree.GetHelper(), e, ref prevented);
        return prevented;
    }

    private bool Bubble(KeyEventArgs e)
    {
        var prevented = false;

        switch (e.Target)
        {
            case ISlotComponent slot:
                if (RaiseInput(slot.GetHelper(), e, ref prevented)) return true;
                if (slot.Parent is { } owner && RaiseInput(owner.GetHelper(), e, ref prevented)) return true;
                break;

            case INodeComponent node:
                if (RaiseInput(node.GetHelper(), e, ref prevented)) return true;
                break;

            case ILinkComponent link:
                if (RaiseInput(link.GetHelper(), e, ref prevented)) return true;
                break;
        }

        RaiseInput(tree.GetHelper(), e, ref prevented);
        return prevented;
    }

    // 目标 -> 祖先，**树永远是最后一级**。
    // 树的取法一律用适配器传进来的那棵（`tree`），**不从模型的 Parent 推**：拖拽预览的插槽、还没挂到树上的
    // 节点、以及占位用的旧 Sender，它们的 Parent 链随时可能是 null 或指向别处，而适配器手里那棵永远是对的。
    // 中间那几级才走模型关系（只有 slot → 它所属的 node 这一跳）。空白画布（target 为 null）与树本身
    // 也落到最后那一行：链上只剩树一级。
    private static bool RaiseInput(IWorkflowHelper helper, PointerEventArgs e, ref bool prevented)
    {
        if (helper is IInputEvents events) events.Input.Raise(e);
        if (e.Handle.PreventDefault) prevented = true;
        return e.Handle.StopPropagation;
    }

    private static bool RaiseInput(IWorkflowHelper helper, KeyEventArgs e, ref bool prevented)
    {
        if (helper is IInputEvents events) events.Input.Raise(e);
        if (e.Handle.PreventDefault) prevented = true;
        return e.Handle.StopPropagation;
    }

    // 框架自己的反应只有一件：记住指针停在哪。宿主与 Delete 读它，**七家的键盘也一律拿它当 target**
    // （键没有自己的命中）。所以**任何带 Target 的指针事件都要更新它**，不能只认 Entered/Moved ——
    // 否则「滚过一格但指针没移动过」之后按键盘，target 还是上一次移动时的那一个。
    private void ApplyDefault(PointerEventArgs e)
    {
        if (IsSuspended) return;

        pointerTarget = e is PointerExitedEventArgs ? null : e.Target;
    }

    private void OnLinkRemoved(object? sender, ILinkComponent link) => ReleaseRemovedTarget(link);

    private void OnNodeRemoved(object? sender, INodeComponent node) => ReleaseRemovedTarget(node);

    // 被删对象离场时指针还停在原地，收不到平台 Exited；先清掉指针目标并补发一次 Exited，
    // 让已经订阅该组件的视图/高亮立即熄灭。Undo/Redo 恢复同一实例时输入路由不再把它当悬停目标。
    private void ReleaseRemovedTarget(IWorkflowComponent removed)
    {
        var target = pointerTarget;
        if (target is null) return;
        var matches = ReferenceEquals(target, removed)
            || (removed is INodeComponent node
                && target is ISlotComponent slot
                && ReferenceEquals(slot.Parent, node));
        if (!matches) return;

        pointerTarget = null;
        Bubble(new PointerExitedEventArgs(
            new Anchor(0d, 0d, 0), InputModifiers.None, null, target, new WorkflowEventHandle()));
    }
}
