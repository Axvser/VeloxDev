// VeloxDev customization: host-side multi-selection overlay. Draws the persistent group frame, the Alt
// marquee and the blue outline of each selected node inside the workflow canvas.
// Frames can extend outside this element's own bounds (negative canvas-local coords when zoomed out), so
// invalidation tracks the drawn rects explicitly; otherwise old marquee pixels survive as stray strokes.
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using Demo.ViewModels;
using Easel;
using Easel.Visuals;
using VeloxDev.WorkflowSystem;
using DrawingPen = System.Drawing.Pen;

namespace Demo.Views.Workflow;

/// <summary>Paints the tree's host-side node selection above the cards.</summary>
public sealed class NodeSelectionOverlay : VisualElement
{
    private static readonly Color Selected = Color.FromArgb(0xFF, 0x4F, 0xC1, 0xFF);
    private static readonly Color FrameFill = Color.FromArgb(0x14, 0x4F, 0xC1, 0xFF);
    private static readonly Color FrameStroke = Color.FromArgb(0xCC, 0x4F, 0xC1, 0xFF);
    private static readonly Color MarqueeFill = Color.FromArgb(0x26, 0x4F, 0xC1, 0xFF);

    [ThreadStatic] private static GraphicsPath? s_drawPath;
    private static GraphicsPath DrawPath => s_drawPath ??= new GraphicsPath();

    private readonly DrawingPen _selectedPen = new(Selected, 2f);
    private readonly DrawingPen _framePen = new(FrameStroke, 1.5f);
    private readonly DrawingPen _marqueePen = new(FrameStroke, 1f);
    private readonly SolidBrush _frameFill = new(FrameFill);
    private readonly SolidBrush _marqueeFill = new(MarqueeFill);
    private NodeSelectionViewModel? _selection;
    private TreeViewModel? _tree;
    private RectangleF _drawnBounds;

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _selectedPen.Dispose();
            _framePen.Dispose();
            _marqueePen.Dispose();
            _frameFill.Dispose();
            _marqueeFill.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>Creates the overlay.</summary>
    public NodeSelectionOverlay()
    {
        IsHitTestVisible = false;
        // 视图铺在画布 0..Width 的盒子里，但负象限里的节点/组选边框要画到盒外。
        // 置 UnboundedHitTest 让 Easel 的剔除改用显式失效包围盒，同时保持不参与命中。
        UnboundedHitTest = true;
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (ReferenceEquals(e.Property, DataContextProperty))
        {
            Bind();
        }
    }

    /// <inheritdoc />
    protected override bool HitTestContent(PointF point)
    {
        if (_selection is null) return false;
        if (_selection.IsMarqueeActive) return true;
        if (!_selection.IsFrameVisible || !_selection.ContainsFramePoint(point.X, point.Y)) return false;

        foreach (var node in _selection.SelectedNodes)
        {
            var anchor = node.Anchor;
            var size = node.Size;
            if (point.X >= anchor.Horizontal && point.X <= anchor.Horizontal + size.Width
                && point.Y >= anchor.Vertical && point.Y <= anchor.Vertical + size.Height)
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    protected override void OnRender(Graphics graphics)
    {
        if (_selection is null) return;

        graphics.SmoothingMode = SmoothingMode.AntiAlias;

        foreach (var node in _selection.SelectedNodes)
        {
            var anchor = node.Anchor;
            var size = node.Size;
            if (size.Width <= 0d || size.Height <= 0d) continue;

            var rect = new RectangleF(
                (float)anchor.Horizontal, (float)anchor.Vertical,
                (float)size.Width, (float)size.Height);
            var path = DrawPath;
            CardTheme.AppendRoundedPath(path, rect, 8f);
            graphics.DrawPath(_selectedPen, path);
        }

        if (_selection.IsFrameVisible && _selection.FrameWidth > 0d && _selection.FrameHeight > 0d)
        {
            var rect = new RectangleF(
                (float)_selection.FrameLeft, (float)_selection.FrameTop,
                (float)_selection.FrameWidth, (float)_selection.FrameHeight);
            var path = DrawPath;
            CardTheme.AppendRoundedPath(path, rect, 8f);
            graphics.FillPath(_frameFill, path);
            graphics.DrawPath(_framePen, path);
        }

        if (_selection.IsMarqueeVisible && _selection.MarqueeWidth > 0d && _selection.MarqueeHeight > 0d)
        {
            var rect = new RectangleF(
                (float)_selection.MarqueeLeft, (float)_selection.MarqueeTop,
                (float)_selection.MarqueeWidth, (float)_selection.MarqueeHeight);
            var path = DrawPath;
            CardTheme.AppendRoundedPath(path, rect, 2f);
            graphics.FillPath(_marqueeFill, path);
            graphics.DrawPath(_marqueePen, path);
        }
    }

    /// <inheritdoc />
    protected override RectangleF GetInvalidationBounds()
    {
        var own = base.GetInvalidationBounds();
        if (_drawnBounds.Width <= 0f || _drawnBounds.Height <= 0f)
        {
            return own;
        }

        return own.Width <= 0f || own.Height <= 0f ? _drawnBounds : RectangleF.Union(own, _drawnBounds);
    }

    private void Bind()
    {
        var tree = DataContext as TreeViewModel;
        if (ReferenceEquals(_tree, tree)) return;

        Detach();
        _tree = tree;
        _selection = tree?.NodeSelection;
        if (_selection is not null)
        {
            _selection.PropertyChanged += OnSelectionPropertyChanged;
        }

        InvalidateSelection();
    }

    private void Detach()
    {
        if (_selection is not null)
        {
            _selection.PropertyChanged -= OnSelectionPropertyChanged;
            _selection = null;
        }

        _tree = null;
        if (_drawnBounds.Width > 0f && _drawnBounds.Height > 0f)
        {
            InvalidateVisual(_drawnBounds);
            _drawnBounds = RectangleF.Empty;
        }
    }

    private void OnSelectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => InvalidateSelection();

    private void InvalidateSelection()
    {
        var next = ComputeDrawnBounds();
        var damage = _drawnBounds;
        if (next.Width > 0f && next.Height > 0f)
        {
            damage = damage.Width > 0f && damage.Height > 0f ? RectangleF.Union(damage, next) : next;
        }

        _drawnBounds = next;
        if (damage.Width > 0f && damage.Height > 0f)
        {
            InvalidateVisual(damage);
        }
        else
        {
            InvalidateVisual();
        }
    }

    private RectangleF ComputeDrawnBounds()
    {
        if (_selection is null) return RectangleF.Empty;

        var bounds = RectangleF.Empty;
        var any = false;
        foreach (var node in _selection.SelectedNodes)
        {
            var anchor = node.Anchor;
            var size = node.Size;
            if (size.Width <= 0d || size.Height <= 0d) continue;
            Add(new RectangleF(
                (float)anchor.Horizontal, (float)anchor.Vertical,
                (float)size.Width, (float)size.Height));
        }

        if (_selection.IsFrameVisible && _selection.FrameWidth > 0d && _selection.FrameHeight > 0d)
        {
            Add(new RectangleF(
                (float)_selection.FrameLeft, (float)_selection.FrameTop,
                (float)_selection.FrameWidth, (float)_selection.FrameHeight));
        }

        if (_selection.IsMarqueeVisible && _selection.MarqueeWidth > 0d && _selection.MarqueeHeight > 0d)
        {
            Add(new RectangleF(
                (float)_selection.MarqueeLeft, (float)_selection.MarqueeTop,
                (float)_selection.MarqueeWidth, (float)_selection.MarqueeHeight));
        }

        return any ? bounds : RectangleF.Empty;

        void Add(RectangleF rect)
        {
            rect.Inflate(4f, 4f);
            bounds = any ? RectangleF.Union(bounds, rect) : rect;
            any = true;
        }
    }
}
