using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;
using VeloxDev.WorkflowSystem.StandardEx;

namespace Demo.ViewModels;

/// <summary>
/// Host-side node multi-selection: Alt-drag marquee selection and dragging the group frame to move every
/// selected node together.
/// </summary>
/// <remarks>
/// A selection independent from the Agent working set. Every gesture comes from the tree's
/// <see cref="IInputEvents"/> relay: pointer positions arrive in collapsed canvas-local coordinates and are
/// expanded to the world frame for hit testing; the frame is rendered back in collapsed coordinates so it
/// tracks zoom. Pressing a selected node keeps normal single-node drag; pressing the frame body (empty canvas
/// inside the frame) moves the whole group through each node's delta-move path.
/// </remarks>
public sealed partial class NodeSelectionViewModel : IDisposable
{
    private const double MarqueeThreshold = 3d;
    private const double FramePadding = 12d;
    private const double ForkOffset = 80d;
    private const double DragApplyIntervalMs = 1000d / 60d;

    private readonly ITreeComponent _tree;
    private readonly IInputEvents? _input;
    private readonly WorkflowInput _route;
    private readonly List<INodeComponent> _selected = [];
    private readonly Stopwatch _marqueeClock = new();
    private readonly Stopwatch _groupClock = new();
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
    private double _lastDragX;
    private double _lastDragY;
    private bool _suppressFrameRefresh;

    private bool _isMarqueeVisible;
    private double _marqueeLeft;
    private double _marqueeTop;
    private double _marqueeWidth;
    private double _marqueeHeight;
    private bool _isFrameVisible;
    private double _frameLeft;
    private double _frameTop;
    private double _frameWidth;
    private double _frameHeight;

    /// <summary>Creates the selection for <paramref name="tree"/> and subscribes to its input relay.</summary>
    public NodeSelectionViewModel(ITreeComponent tree)
    {
        _tree = tree ?? throw new ArgumentNullException(nameof(tree));
        _route = WorkflowInput.For(_tree);
        _route.CapturePointer(this, CapturesPointer);
        _tree.Nodes.CollectionChanged += OnNodesChanged;
        if (_tree.Layout is INotifyPropertyChanged layout) layout.PropertyChanged += OnLayoutPropertyChanged;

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
    public IReadOnlyList<INodeComponent> SelectedNodes => _selected;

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

    /// <summary>Whether the persistent group frame is visible.</summary>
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
    public bool IsSelected(INodeComponent? node) => node is not null && ContainsReference(_selected, node);

    /// <summary>Whether the canvas-local point lies inside the persistent group frame.</summary>
    public bool ContainsFramePoint(double x, double y)
        => IsFrameVisible
           && x >= FrameLeft && x <= FrameLeft + FrameWidth
           && y >= FrameTop && y <= FrameTop + FrameHeight;

    /// <summary>Clears the current selection.</summary>
    public void ClearSelection()
    {
        if (_selected.Count == 0) return;
        SetSelection([]);
    }

    /// <summary>Deletes every selected node through the standard node delete path.</summary>
    /// <returns>The number of nodes deleted.</returns>
    public int DeleteSelected()
    {
        if (_selected.Count == 0) return 0;

        var nodes = _selected.ToArray();
        ClearSelection();

        int deleted = 0;
        foreach (var node in nodes)
        {
            if (node.Parent is null) continue;
            node.GetHelper().Delete();
            deleted++;
        }

        return deleted;
    }

    /// <summary>
    /// Copies the selected nodes with their configuration and the links between them, offset in canvas space, and
    /// selects the copies.
    /// </summary>
    /// <returns>The number of nodes copied and the number of links copied.</returns>
    public (int Nodes, int Links) ForkSelected()
    {
        if (_selected.Count == 0) return (0, 0);

        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        foreach (var node in _selected)
        {
            var anchor = node.Anchor;
            var size = node.Size;
            if (anchor.Horizontal < minX) minX = anchor.Horizontal;
            if (anchor.Vertical < minY) minY = anchor.Vertical;
            if (anchor.Horizontal + size.Width > maxX) maxX = anchor.Horizontal + size.Width;
            if (anchor.Vertical + size.Height > maxY) maxY = anchor.Vertical + size.Height;
        }

        var source = new Viewport(minX, minY, maxX - minX, maxY - minY);
        var destination = new Viewport(
            source.Horizontal + ForkOffset,
            source.Vertical + ForkOffset,
            source.Width,
            source.Height);
        var result = _tree.Fork(source, destination);
        SetSelection(result.Nodes);
        return (result.Nodes.Count, result.Links.Count);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _route.ReleasePointerCapture(this);
        IsMarqueeActive = false;
        _tree.Nodes.CollectionChanged -= OnNodesChanged;
        if (_tree.Layout is INotifyPropertyChanged layout) layout.PropertyChanged -= OnLayoutPropertyChanged;
        foreach (var node in _selected) node.PropertyChanged -= OnSelectedNodePropertyChanged;
        _selected.Clear();

        if (_input is null) return;

        _input.Input.PointerPressed -= OnPointerPressed;
        _input.Input.PointerMoved -= OnPointerMoved;
        _input.Input.PointerReleased -= OnPointerReleased;
        _input.Input.PointerExited -= OnPointerExited;
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Button != MouseButton.Left) return;
        if (!IsPointOverCanvas(e.Position.Horizontal, e.Position.Vertical)) return;

        if (e.Modifiers.HasFlag(InputModifiers.Alt))
        {
            e.Handle.PreventDefault = true;
            _groupDragActive = false;
            ClearSelection();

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
            return;
        }

        if (_marqueeActive) CancelMarquee();

        if (e.Target is null
            && _selected.Count > 0
            && ContainsFramePoint(e.Position.Horizontal, e.Position.Vertical))
        {
            e.Handle.PreventDefault = true;
            _groupDragActive = true;
            _lastDragX = e.Position.Horizontal;
            _lastDragY = e.Position.Vertical;
            _pendingGroupDx = 0d;
            _pendingGroupDy = 0d;
            _groupClock.Restart();
            return;
        }

        if (e.Target is INodeComponent node && IsSelected(node)) return;
        if (e.Target is ISlotComponent slot
            && slot.Parent is INodeComponent owner
            && IsSelected(owner))
        {
            return;
        }

        ClearSelection();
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
            _marqueeActive = false;
            IsMarqueeActive = false;
            _marqueeDragging = false;
            _hasPendingMarquee = false;
            _marqueeClock.Reset();
            IsMarqueeVisible = false;

            if (select)
            {
                var world = new Anchor(e.Position.Horizontal, e.Position.Vertical, 0).Expand(_tree.Layout.Scale);
                _marqueeCurrentWorldX = world.Horizontal;
                _marqueeCurrentWorldY = world.Vertical;
                SetSelection(CollectMarqueeSelection());
            }

            return;
        }

        if (_groupDragActive)
        {
            WritePendingGroupDelta(e.Position.Horizontal - _lastDragX, e.Position.Vertical - _lastDragY);
            _lastDragX = e.Position.Horizontal;
            _lastDragY = e.Position.Vertical;
            FlushGroupMove();
            _groupDragActive = false;
        }
    }

    private void OnPointerExited(object? sender, PointerExitedEventArgs e)
    {
        if (e.Target is not null) return;

        if (_marqueeActive) CancelMarquee();
        _groupDragActive = false;
        _pendingGroupDx = 0d;
        _pendingGroupDy = 0d;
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
        if (_marqueeClock.Elapsed.TotalMilliseconds >= DragApplyIntervalMs) FlushMarquee();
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
        var dx = localX - _lastDragX;
        var dy = localY - _lastDragY;
        _lastDragX = localX;
        _lastDragY = localY;
        if (dx == 0d && dy == 0d) return;

        WritePendingGroupDelta(dx, dy);
        if (_groupClock.Elapsed.TotalMilliseconds >= DragApplyIntervalMs) FlushGroupMove();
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
        try
        {
            foreach (var node in _selected)
            {
                if (node.GetHelper() is INodeDeltaMove delta) delta.MoveBy(dx, dy);
                else node.MoveCommand.Execute(new Offset(dx, dy));
            }
        }
        finally
        {
            _suppressFrameRefresh = false;
        }

        RefreshFrame();
    }

    private void SetSelection(IEnumerable<INodeComponent> nodes)
    {
        var next = new List<INodeComponent>();
        foreach (var node in nodes)
        {
            if (!ContainsReference(next, node)) next.Add(node);
        }

        foreach (var node in _selected) node.PropertyChanged -= OnSelectedNodePropertyChanged;
        _selected.Clear();
        foreach (var node in next)
        {
            _selected.Add(node);
            node.PropertyChanged += OnSelectedNodePropertyChanged;
        }

        // 先落框体再通知：SelectionChanged 的订阅者（如 Blazor 页面）会在回调里直接渲染 Frame 属性。
        RefreshFrame();
        SelectionChanged?.Invoke();
    }

    private void RefreshFrame()
    {
        if (_suppressFrameRefresh) return;

        if (_selected.Count == 0)
        {
            IsFrameVisible = false;
            return;
        }

        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        foreach (var node in _selected)
        {
            var anchor = node.GetWorldAnchor();
            var size = node.GetWorldSize();
            double right = anchor.Horizontal + size.Width;
            double bottom = anchor.Vertical + size.Height;
            if (anchor.Horizontal < minX) minX = anchor.Horizontal;
            if (anchor.Vertical < minY) minY = anchor.Vertical;
            if (right > maxX) maxX = right;
            if (bottom > maxY) maxY = bottom;
        }

        if (double.IsNaN(minX) || double.IsInfinity(minX)
            || double.IsNaN(minY) || double.IsInfinity(minY)
            || double.IsNaN(maxX) || double.IsInfinity(maxX)
            || double.IsNaN(maxY) || double.IsInfinity(maxY))
        {
            IsFrameVisible = false;
            return;
        }

        var scale = _tree.Layout.Scale;
        var collapsed = new Anchor(minX, minY, 0).Collapse(scale);
        var collapsedSize = new Size(maxX - minX, maxY - minY).Collapse(scale);
        FrameLeft = collapsed.Horizontal - FramePadding;
        FrameTop = collapsed.Vertical - FramePadding;
        FrameWidth = collapsedSize.Width + FramePadding * 2d;
        FrameHeight = collapsedSize.Height + FramePadding * 2d;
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

    private void CancelMarquee()
    {
        _marqueeActive = false;
        IsMarqueeActive = false;
        _marqueeDragging = false;
        _hasPendingMarquee = false;
        _marqueeClock.Reset();
        IsMarqueeVisible = false;
    }

    private void OnSelectedNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(INodeComponent.Anchor) or nameof(INodeComponent.Size))
        {
            RefreshFrame();
        }
    }

    private void OnNodesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_selected.Count == 0) return;

        var removed = new HashSet<INodeComponent>();
        if (e.OldItems is not null)
        {
            foreach (var item in e.OldItems)
            {
                if (item is INodeComponent node) removed.Add(node);
            }
        }

        if (removed.Count == 0) return;

        var remaining = new List<INodeComponent>();
        bool changed = false;
        foreach (var node in _selected)
        {
            if (removed.Contains(node)) changed = true;
            else remaining.Add(node);
        }

        if (changed) SetSelection(remaining);
    }

    private void OnLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CanvasLayout.Scale)) return;

        if (_marqueeActive && _marqueeDragging) RefreshMarqueeBounds();
        RefreshFrame();
    }

    private static bool ContainsReference(List<INodeComponent> nodes, INodeComponent node)
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            if (ReferenceEquals(nodes[i], node)) return true;
        }

        return false;
    }
}
