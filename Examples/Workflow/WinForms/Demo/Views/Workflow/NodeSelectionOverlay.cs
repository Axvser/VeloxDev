// VeloxDev customization: host-side multi-selection overlay. Draws the persistent group frame, the Alt
// marquee and the blue outline of each selected node inside the workflow canvas.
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

    private NodeSelectionViewModel? _selection;
    private TreeViewModel? _tree;

    /// <summary>Creates the overlay.</summary>
    public NodeSelectionOverlay()
    {
        IsHitTestVisible = false;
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
    protected override void OnRender(Graphics graphics)
    {
        if (_selection is null) return;

        graphics.SmoothingMode = SmoothingMode.AntiAlias;

        using var selectedPen = new DrawingPen(Selected, 2f);
        foreach (var node in _selection.SelectedNodes)
        {
            var anchor = node.Anchor;
            var size = node.Size;
            if (size.Width <= 0d || size.Height <= 0d) continue;

            var rect = new RectangleF(
                (float)anchor.Horizontal, (float)anchor.Vertical,
                (float)size.Width, (float)size.Height);
            using var path = CardTheme.RoundedPath(rect, 8f);
            graphics.DrawPath(selectedPen, path);
        }

        if (_selection.IsFrameVisible && _selection.FrameWidth > 0d && _selection.FrameHeight > 0d)
        {
            var rect = new RectangleF(
                (float)_selection.FrameLeft, (float)_selection.FrameTop,
                (float)_selection.FrameWidth, (float)_selection.FrameHeight);
            using var path = CardTheme.RoundedPath(rect, 8f);
            using var fill = new SolidBrush(FrameFill);
            using var pen = new DrawingPen(FrameStroke, 1.5f);
            graphics.FillPath(fill, path);
            graphics.DrawPath(pen, path);
        }

        if (_selection.IsMarqueeVisible && _selection.MarqueeWidth > 0d && _selection.MarqueeHeight > 0d)
        {
            var rect = new RectangleF(
                (float)_selection.MarqueeLeft, (float)_selection.MarqueeTop,
                (float)_selection.MarqueeWidth, (float)_selection.MarqueeHeight);
            using var path = CardTheme.RoundedPath(rect, 2f);
            using var fill = new SolidBrush(MarqueeFill);
            using var pen = new DrawingPen(FrameStroke, 1f);
            graphics.FillPath(fill, path);
            graphics.DrawPath(pen, path);
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing) Detach();
        base.Dispose(disposing);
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
        InvalidateVisual();
    }

    private void Detach()
    {
        if (_selection is not null)
        {
            _selection.PropertyChanged -= OnSelectionPropertyChanged;
            _selection = null;
        }
        _tree = null;
    }

    private void OnSelectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => InvalidateVisual();
}
