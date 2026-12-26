using System.Diagnostics;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;
using VeloxDev.WorkflowSystem.StandardEx;

namespace Demo.ViewModels;

/// <summary>
/// Host-side view of the tree's single node-selection channel: Alt-drag marquee selection and dragging the group
/// frame to move every selected node together.
/// </summary>
/// <remarks>
/// Membership lives in <see cref="WorkflowSelection"/> (shared with the Agent working set), not here. The frame
/// renders only from two selected nodes onward; a single selected node is still an active group selection. Every
/// gesture comes from the tree's <see cref="IInputEvents"/> relay: pointer positions arrive in collapsed
/// canvas-local coordinates and are expanded to the world frame for hit testing. Pressing a selected node keeps
/// normal single-node drag; pressing the frame body (empty canvas inside the frame) moves the whole group and asks
/// the surface overflow pipeline to keep the selection frame completely visible.
/// </remarks>
public sealed partial class NodeSelectionViewModel : IDisposable
{
    private const double MarqueeThreshold = 3d;
    private const double FramePadding = 12d;
    private const double ForkOffset = 80d;
    private const double DragApplyIntervalMs = 1000d / 60d;
    // 合并后的指针包按帧到达，帧间隔会在 16.7ms 附近波动；严格 60Hz 阈值会漏掉隔帧包，让拖动掉到 30Hz。
    private const double DragApplyThresholdMs = DragApplyIntervalMs * 0.75d;

    private readonly ITreeComponent _tree;
    private readonly WorkflowSelection _selection;
    private readonly IInputEvents? _input;
    private readonly WorkflowInput _route;
    private readonly Stopwatch _marqueeClock = new();
    private readonly Stopwatch _groupClock = new();
    private IDisposable? _gestureScope;
    private bool _hasPendingMarquee;
    private double _pendingMarqueeX;
    private double _pendingMarqueeY;
    private double _pendingGroupDx;
    private double _pendingGroupDy;
    private bool _marqueeActive;
    private bool _marqueeDragging;
    private double _marqueeStartLocalX;
    private double _marqueeStartLocalY;
    private double _marqueeStartWorldX;
    private double _marqueeStartWorldY;
    private double _marqueeCurrentWorldX;
    private double _marqueeCurrentWorldY;
    private bool _groupDragActive;
    private NodeGroup? _dragGroup;
    private NodeMoveGesture? _groupMoveGesture;
    private double _lastDragX;
    private double _lastDragY;
    private double _dragViewportX;
    private double _dragViewportY;
    private double _lastScreenX;
    private double _lastScreenY;
    private bool _suppressFrameRefresh;
    private bool _pointerGestureActive;

    /// <summary>Creates the selection view for <paramref name="tree"/> and subscribes to its input relay.</summary>
    public NodeSelectionViewModel(ITreeComponent tree)
    {
        _tree = tree ?? throw new ArgumentNullException(nameof(tree));
        _selection = WorkflowSelection.For(_tree);
        _selection.Changed += OnSelectionChannelChanged;
        _selection.BoundsChanged += OnSelectionBoundsChanged;
        _route = WorkflowInput.For(_tree);
        _route.CapturePointer(this, CapturesPointer);
        _route.OverflowStepped += OnOverflowStepped;

        if (tree.GetHelper() is IInputEvents input)
        {
            _input = input;
            input.Input.PointerPressed += OnPointerPressed;
            input.Input.PointerMoved += OnPointerMoved;
            input.Input.PointerReleased += OnPointerReleased;
            input.Input.PointerExited += OnPointerExited;
        }
    }

    /// <summary>Raised when the selected node set changes.</summary>
    public event Action? SelectionChanged;

    /// <summary>The nodes currently selected on the canvas.</summary>
    public IReadOnlyList<INodeComponent> SelectedNodes => _selection.Nodes;

    /// <summary>Whether an Alt-drag marquee gesture is active and capturing pointer input.</summary>
    [VeloxProperty] public partial bool IsMarqueeActive { get; private set; }

    /// <summary>Whether the Alt-drag marquee rectangle is visible.</summary>
    [VeloxProperty] public partial bool IsMarqueeVisible { get; private set; }

    /// <summary>Marquee left edge in canvas-local (collapsed) coordinates.</summary>
    [VeloxProperty] public partial double MarqueeLeft { get; private set; }

    /// <summary>Marquee top edge in canvas-local (collapsed) coordinates.</summary>
    [VeloxProperty] public partial double MarqueeTop { get; private set; }

    /// <summary>Marquee width in canvas-local (collapsed) coordinates.</summary>
    [VeloxProperty] public partial double MarqueeWidth { get; private set; }

    /// <summary>Marquee height in canvas-local (collapsed) coordinates.</summary>
    [VeloxProperty] public partial double MarqueeHeight { get; private set; }

    /// <summary>Whether the persistent group frame is visible (requires at least two selected nodes).</summary>
    [VeloxProperty] public partial bool IsFrameVisible { get; private set; }

    /// <summary>Group frame left edge in canvas-local (collapsed) coordinates.</summary>
    [VeloxProperty] public partial double FrameLeft { get; private set; }

    /// <summary>Group frame top edge in canvas-local (collapsed) coordinates.</summary>
    [VeloxProperty] public partial double FrameTop { get; private set; }

    /// <summary>Group frame width in canvas-local (collapsed) coordinates.</summary>
    [VeloxProperty] public partial double FrameWidth { get; private set; }

    /// <summary>Group frame height in canvas-local (collapsed) coordinates.</summary>
    [VeloxProperty] public partial double FrameHeight { get; private set; }

    /// <summary>Whether <paramref name="node"/> is in the current selection.</summary>
    public bool IsSelected(INodeComponent? node) => _selection.IsSelected(node);

    /// <summary>Whether the canvas-local point lies inside the persistent group frame.</summary>
    public bool ContainsFramePoint(double x, double y)
        => IsFrameVisible
           && x >= FrameLeft && x <= FrameLeft + FrameWidth
           && y >= FrameTop && y <= FrameTop + FrameHeight;

    /// <summary>Clears the current selection.</summary>
    public void ClearSelection() => _selection.Clear();

    /// <summary>Deletes every selected node as one undoable group step.</summary>
    /// <returns>The number of nodes deleted.</returns>
    public int DeleteSelected()
    {
        var nodes = _selection.Nodes;
        if (nodes.Count == 0) return 0;

        var group = _tree.SelectGroup(nodes, FramePadding);
        _selection.Clear();
        return group.Delete();
    }

    /// <summary>
    /// Copies the selected nodes with their configuration and the links between them, offset in canvas space, and
    /// selects the copies.
    /// </summary>
    /// <returns>The number of nodes copied and the number of links copied.</returns>
    public (int Nodes, int Links) ForkSelected()
    {
        var nodes = _selection.Nodes;
        if (nodes.Count == 0) return (0, 0);

        var group = _tree.SelectGroup(nodes, FramePadding);
        var result = group.Fork(new Offset(ForkOffset, ForkOffset));
        _selection.Set(result.Nodes);
        return (result.Nodes.Count, result.Links.Count);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _gestureScope?.Dispose();
        _gestureScope = null;
        if (_pointerGestureActive)
        {
            _route.EndPointerGesture();
            _pointerGestureActive = false;
        }
        _route.OverflowStepped -= OnOverflowStepped;
        _route.ReleasePointerCapture(this);
        IsMarqueeActive = false;
        var pendingGesture = _groupMoveGesture;
        _groupMoveGesture = null;
        pendingGesture?.Commit();
        _dragGroup = null;
        _selection.Changed -= OnSelectionChannelChanged;
        _selection.BoundsChanged -= OnSelectionBoundsChanged;
        if (_input is null) return;

        _input.Input.PointerPressed -= OnPointerPressed;
        _input.Input.PointerMoved -= OnPointerMoved;
        _input.Input.PointerReleased -= OnPointerReleased;
        _input.Input.PointerExited -= OnPointerExited;
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var overCanvas = IsPointOverCanvas(e.Position.Horizontal, e.Position.Vertical);

        // 空白区域双击：不区分左右键，退出组选态。
        if (e.Target is null && e.ClickCount >= 2 && overCanvas)
        {
            e.Handle.PreventDefault = true;
            CancelActiveGesture();
            _selection.Clear();
            return;
        }

        if (e.Button != MouseButton.Left) return;
        if (!overCanvas) return;

        if (e.Modifiers.HasFlag(InputModifiers.Alt))
        {
            e.Handle.PreventDefault = true;
            _groupDragActive = false;
            _dragGroup = null;
            _selection.Clear();

            var world = new Anchor(e.Position.Horizontal, e.Position.Vertical, 0).Expand(_tree.Layout.Scale);
            _marqueeActive = true;
            IsMarqueeActive = true;
            _marqueeDragging = false;
            _marqueeStartLocalX = e.Position.Horizontal;
            _marqueeStartLocalY = e.Position.Vertical;
            _marqueeStartWorldX = world.Horizontal;
            _marqueeStartWorldY = world.Vertical;
            _marqueeCurrentWorldX = world.Horizontal;
            _marqueeCurrentWorldY = world.Vertical;
            _hasPendingMarquee = false;
            _marqueeClock.Reset();
            IsMarqueeVisible = false;
            BeginGestureScope();
            return;
        }

        if (_marqueeActive) CancelMarquee();

        var selected = _selection.Nodes;
        if (e.Target is null
            && selected.Count > 0
            && ContainsFramePoint(e.Position.Horizontal, e.Position.Vertical))
        {
            e.Handle.PreventDefault = true;
            _groupDragActive = true;
            _dragGroup = _tree.SelectGroup(selected, FramePadding);
            _groupMoveGesture = NodeMoveGesture.Begin(_tree, selected);
            _lastDragX = e.Position.Horizontal;
            _lastDragY = e.Position.Vertical;
            if (TryGetViewportOrigin(out var viewportX, out var viewportY))
            {
                _dragViewportX = viewportX;
                _dragViewportY = viewportY;
            }
            else
            {
                _dragViewportX = 0d;
                _dragViewportY = 0d;
            }
            _lastScreenX = e.Position.Horizontal - _dragViewportX;
            _lastScreenY = e.Position.Vertical - _dragViewportY;
            _pendingGroupDx = 0d;
            _pendingGroupDy = 0d;
            _groupClock.Restart();
            BeginGestureScope();
            return;
        }

        // 未选中的节点/连线、以及画布空白单击：不进入组选链路，交给节点/连线自身行为。
    }

    private void OnPointerMoved(object? sender, PointerMovedEventArgs e)
    {
        if (_marqueeActive)
        {
            UpdateMarquee(e.Position.Horizontal, e.Position.Vertical);
            return;
        }

        if (_groupDragActive) AccumulateGroupMove(e.Position.Horizontal, e.Position.Vertical);
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Button != MouseButton.Left) return;

        if (_marqueeActive)
        {
            bool select = _marqueeDragging;
            EndMarquee();
            if (select)
            {
                var world = new Anchor(e.Position.Horizontal, e.Position.Vertical, 0).Expand(_tree.Layout.Scale);
                _marqueeCurrentWorldX = world.Horizontal;
                _marqueeCurrentWorldY = world.Vertical;
                _selection.Set(CollectMarqueeSelection());
            }
            return;
        }

        if (_groupDragActive)
        {
            AccumulateGroupMove(e.Position.Horizontal, e.Position.Vertical);
            FinishGroupDrag();
        }
    }

    private void OnPointerExited(object? sender, PointerExitedEventArgs e)
    {
        if (e.Target is not null) return;

        if (_marqueeActive) CancelMarquee();
        if (_groupDragActive) FinishGroupDrag();
    }

    private void UpdateMarquee(double localX, double localY)
    {
        if (!_marqueeDragging)
        {
            if (Math.Abs(localX - _marqueeStartLocalX) < MarqueeThreshold
                && Math.Abs(localY - _marqueeStartLocalY) < MarqueeThreshold)
            {
                return;
            }

            _marqueeDragging = true;
            IsMarqueeVisible = true;
            _pendingMarqueeX = localX;
            _pendingMarqueeY = localY;
            _hasPendingMarquee = true;
            _marqueeClock.Restart();
            FlushMarquee();
            return;
        }

        _pendingMarqueeX = localX;
        _pendingMarqueeY = localY;
        _hasPendingMarquee = true;
        if (_marqueeClock.Elapsed.TotalMilliseconds >= DragApplyThresholdMs) FlushMarquee();
    }

    private void FlushMarquee()
    {
        if (!_hasPendingMarquee) return;
        _hasPendingMarquee = false;
        _marqueeClock.Restart();

        var world = new Anchor(_pendingMarqueeX, _pendingMarqueeY, 0).Expand(_tree.Layout.Scale);
        _marqueeCurrentWorldX = world.Horizontal;
        _marqueeCurrentWorldY = world.Vertical;
        RefreshMarqueeBounds();
    }

    private void RefreshMarqueeBounds()
    {
        double left = Math.Min(_marqueeStartWorldX, _marqueeCurrentWorldX);
        double top = Math.Min(_marqueeStartWorldY, _marqueeCurrentWorldY);
        double width = Math.Abs(_marqueeCurrentWorldX - _marqueeStartWorldX);
        double height = Math.Abs(_marqueeCurrentWorldY - _marqueeStartWorldY);

        var scale = _tree.Layout.Scale;
        var anchor = new Anchor(left, top, 0).Collapse(scale);
        var size = new Size(width, height).Collapse(scale);
        MarqueeLeft = anchor.Horizontal;
        MarqueeTop = anchor.Vertical;
        MarqueeWidth = size.Width;
        MarqueeHeight = size.Height;
    }

    private List<INodeComponent> CollectMarqueeSelection()
    {
        double left = Math.Min(_marqueeStartWorldX, _marqueeCurrentWorldX);
        double top = Math.Min(_marqueeStartWorldY, _marqueeCurrentWorldY);
        double right = Math.Max(_marqueeStartWorldX, _marqueeCurrentWorldX);
        double bottom = Math.Max(_marqueeStartWorldY, _marqueeCurrentWorldY);

        var selected = new List<INodeComponent>();
        foreach (var node in _tree.Nodes)
        {
            var anchor = node.GetWorldAnchor();
            var size = node.GetWorldSize();
            bool intersects = anchor.Horizontal <= right
                              && anchor.Horizontal + size.Width >= left
                              && anchor.Vertical <= bottom
                              && anchor.Vertical + size.Height >= top;
            if (intersects) selected.Add(node);
        }

        return selected;
    }

    private void AccumulateGroupMove(double localX, double localY)
    {
        double dx;
        double dy;
        if (TryGetViewportOrigin(out var viewportX, out var viewportY))
        {
            var screenX = localX - viewportX;
            var screenY = localY - viewportY;
            dx = screenX - _lastScreenX;
            dy = screenY - _lastScreenY;
            _lastScreenX = screenX;
            _lastScreenY = screenY;
            _dragViewportX = viewportX;
            _dragViewportY = viewportY;
        }
        else
        {
            dx = localX - _lastDragX;
            dy = localY - _lastDragY;
        }

        _lastDragX = localX;
        _lastDragY = localY;
        if (dx == 0d && dy == 0d) return;

        WritePendingGroupDelta(dx, dy);
        if (_groupClock.Elapsed.TotalMilliseconds >= DragApplyThresholdMs) FlushGroupMove();
    }

    private void WritePendingGroupDelta(double dx, double dy)
    {
        if (dx != 0d) _pendingGroupDx += dx;
        if (dy != 0d) _pendingGroupDy += dy;
    }

    private void FlushGroupMove()
    {
        double dx = _pendingGroupDx;
        double dy = _pendingGroupDy;
        _pendingGroupDx = 0d;
        _pendingGroupDy = 0d;
        if (dx == 0d && dy == 0d) return;

        _groupClock.Restart();
        _suppressFrameRefresh = true;
        NodeGroup group;
        try
        {
            group = _dragGroup ??= _tree.SelectGroup(_selection.Nodes, FramePadding);
            group.Move(new Offset(dx, dy));
        }
        finally
        {
            _suppressFrameRefresh = false;
        }

        RefreshFrame(group);
        RequestGroupOverflow();
    }

    private bool TryGetViewportOrigin(out double horizontal, out double vertical)
    {
        if (_route.ScrollHost is { } host && _tree.Layout is { } layout)
        {
            horizontal = host.HorizontalOffset - layout.ActualOffset.Horizontal;
            vertical = host.VerticalOffset - layout.ActualOffset.Vertical;
            return host.ViewportWidth > 0d && host.ViewportHeight > 0d;
        }

        var viewport = _tree.GetHelper().Viewport;
        if (viewport.Width > 0d && viewport.Height > 0d)
        {
            horizontal = viewport.Horizontal;
            vertical = viewport.Vertical;
            return true;
        }

        horizontal = vertical = 0d;
        return false;
    }

    // 溢出滚动把视口推走时，组跟着同样的画布局部位移留在指针下（即被持续往外带），检测器下一帧仍看到它。
    private void OnOverflowStepped(object? sender, SurfaceOverflowSteppedEventArgs e)
    {
        if (!_groupDragActive || _dragGroup is null) return;
        var viewport = e.Result.Viewport;
        if (viewport.Width <= 0d || viewport.Height <= 0d) return;

        var dx = viewport.Horizontal - _dragViewportX;
        var dy = viewport.Vertical - _dragViewportY;
        if (Math.Abs(dx) <= 1e-9d && Math.Abs(dy) <= 1e-9d) return;

        _dragViewportX = viewport.Horizontal;
        _dragViewportY = viewport.Vertical;
        _suppressFrameRefresh = true;
        try
        {
            _dragGroup.Move(new Offset(dx, dy));
        }
        finally
        {
            _suppressFrameRefresh = false;
        }

        RefreshFrame(_dragGroup);
        _route.UpdateOverflowExpectedViewport(new Viewport(FrameLeft, FrameTop, FrameWidth, FrameHeight));
    }

    private void RequestGroupOverflow()
    {
        var host = _route.ScrollHost;
        if (host is null || !IsFrameVisible) return;
        if (host.ViewportWidth <= 0d || host.ViewportHeight <= 0d) return;

        var layout = _tree.Layout;
        var current = new Viewport(
            host.HorizontalOffset - layout.ActualOffset.Horizontal,
            host.VerticalOffset - layout.ActualOffset.Vertical,
            host.ViewportWidth,
            host.ViewportHeight);
        var expected = new Viewport(FrameLeft, FrameTop, FrameWidth, FrameHeight);
        _route.RequestOverflow(new SurfaceOverflowContext
        {
            Context = _dragGroup ?? (object)_selection,
            CurrentViewport = current,
            ExpectedViewport = expected,
            Actions = SurfaceOverflowActions.ExpandCanvas | SurfaceOverflowActions.Scroll,
        });
    }

    private void FinishGroupDrag()
    {
        if (!_groupDragActive) return;
        FlushGroupMove();
        _route.ClearOverflowRequest();
        _groupDragActive = false;
        _dragGroup = null;
        _pendingGroupDx = 0d;
        _pendingGroupDy = 0d;
        EndGestureScope();
        var gesture = _groupMoveGesture;
        _groupMoveGesture = null;
        gesture?.Commit();
    }

    private bool CancelActiveGesture()
    {
        if (_marqueeActive)
        {
            CancelMarquee();
            return true;
        }

        if (_groupDragActive)
        {
            // 被取消≠回滚：已产生的位移保留，并在底层作为一步原子入撤销栈。
            FinishGroupDrag();
            return true;
        }

        return false;
    }

    private void BeginGestureScope()
    {
        _gestureScope?.Dispose();
        _gestureScope = _route.PushCancelScope(CancelActiveGesture);
        if (!_pointerGestureActive)
        {
            _route.BeginPointerGesture();
            _pointerGestureActive = true;
        }
    }

    private void EndGestureScope()
    {
        _gestureScope?.Dispose();
        _gestureScope = null;
        if (_pointerGestureActive)
        {
            _route.EndPointerGesture();
            _pointerGestureActive = false;
        }
    }

    private void OnSelectionChannelChanged(object? sender, EventArgs e)
    {
        _dragGroup = null;
        RefreshFrame();
        SelectionChanged?.Invoke();
    }

    private void OnSelectionBoundsChanged(object? sender, EventArgs e)
    {
        if (_marqueeActive && _marqueeDragging) RefreshMarqueeBounds();
        RefreshFrame();
    }

    private void RefreshFrame()
    {
        if (_suppressFrameRefresh) return;

        var nodes = _selection.Nodes;
        if (nodes.Count < 2)
        {
            IsFrameVisible = false;
            return;
        }

        var bounds = _selection.GetBounds(FramePadding);
        if (bounds.IsEmpty)
        {
            IsFrameVisible = false;
            return;
        }

        FrameLeft = bounds.Horizontal;
        FrameTop = bounds.Vertical;
        FrameWidth = bounds.Width;
        FrameHeight = bounds.Height;
        IsFrameVisible = true;
    }

    private void RefreshFrame(NodeGroup group)
    {
        if (_suppressFrameRefresh) return;

        var bounds = group.Bounds;
        if (bounds.IsEmpty || group.Nodes.Count < 2)
        {
            IsFrameVisible = false;
            return;
        }

        FrameLeft = bounds.Horizontal;
        FrameTop = bounds.Vertical;
        FrameWidth = bounds.Width;
        FrameHeight = bounds.Height;
        IsFrameVisible = true;
    }

    private bool CapturesPointer(PointerEventArgs e)
    {
        if (_marqueeActive || _groupDragActive) return true;

        if (e is PointerPressedEventArgs pressed
            && pressed.Button == MouseButton.Left
            && pressed.Modifiers.HasFlag(InputModifiers.Alt)
            && IsPointOverCanvas(pressed.Position.Horizontal, pressed.Position.Vertical))
        {
            return true;
        }

        return IsFrameVisible
               && ContainsFramePoint(e.Position.Horizontal, e.Position.Vertical)
               && !IsSelectedTarget(e.Target);
    }

    private bool IsSelectedTarget(IWorkflowComponent? target)
        => target is INodeComponent node
            ? IsSelected(node)
            : target is ISlotComponent slot
              && slot.Parent is INodeComponent owner
              && IsSelected(owner);

    private bool IsPointOverCanvas(double x, double y)
    {
        var viewport = _tree.GetHelper().Viewport;
        return viewport.Width > 0d
               && viewport.Height > 0d
               && x >= viewport.Horizontal
               && x <= viewport.Horizontal + viewport.Width
               && y >= viewport.Vertical
               && y <= viewport.Vertical + viewport.Height;
    }

    private void EndMarquee()
    {
        _marqueeActive = false;
        IsMarqueeActive = false;
        _marqueeDragging = false;
        _hasPendingMarquee = false;
        _marqueeClock.Reset();
        IsMarqueeVisible = false;
        EndGestureScope();
    }

    private void CancelMarquee() => EndMarquee();
}
