// VeloxDev customization: The workflow grid. The whole grid lives here — the world-coordinate maths,
// the tick layout and the label formatting — so this file is where its look and its spacing are decided.
using System;
using System.Collections.Generic;
using Jalium.UI;
using Jalium.UI.Controls;
using Jalium.UI.Interop;
using Jalium.UI.Media;
using VeloxDev.WorkflowSystem;

namespace Demo.Views.Workflow;

/// <summary>
/// A workflow-surface decorator that fills the surface, paints the world grid behind its content, exposes the
/// two floating ruler bands (the surface behavior hosts them below the scroll bars), and exposes the
/// scroll/content offsets the surface pushes every pass.
/// </summary>
public sealed class GridDecorator : Grid, IWorkflowGridDecorator, IWorkflowGridDecoratorOverlay
{
    /// <summary>Raised after one of the four scroll/content offsets changes, so a host HUD can mirror it.</summary>
    public event EventHandler? OffsetsChanged;

    /// <summary>Default ruler band thickness, in pixels; the value <see cref="RulerThickness"/> defaults to.</summary>
    public const double DefaultRulerThickness = 36;

    private const double MajorLineEpsilon = 0.001;

    private static readonly Brush SurfaceBrush = new SolidColorBrush(ParseColor("#1E1E1E"));
    private static readonly Brush RulerBrush = new SolidColorBrush(ParseColor("#C8252526"));
    private static readonly SolidColorBrush LabelBrush = new(ParseColor("#888888"));
    private static readonly Pen MinorPen = new(new SolidColorBrush(ParseColor("#2A2D2E")), 1);
    private static readonly Pen MajorPen = new(new SolidColorBrush(ParseColor("#3A3D40")), 1);
    private static readonly Pen AxisPen = new(new SolidColorBrush(ParseColor("#4D4D4D")), 1.2);
    private static readonly Pen TickPen = new(new SolidColorBrush(ParseColor("#555555")), 1);
    private static readonly Pen DividerPen = new(new SolidColorBrush(ParseColor("#3A3D40")), 1);

    // Two self-drawn layers: the grid behind the content and the ruler band above it.
    private readonly GridLayer _gridLayer;
    private readonly RulerLayer _rulerLayer;

    // Ruler labels repeat as the viewport scrolls over the same major ticks; cache the native-backed text.
    private const int MaxCachedLabels = 512;
    private readonly Dictionary<double, FormattedText> _labels = [];

    /// <summary>Identifies the <see cref="RulerThickness"/> dependency property.</summary>
    public static readonly DependencyProperty RulerThicknessProperty = DependencyProperty.Register(
        nameof(RulerThickness), typeof(double), typeof(GridDecorator),
        new PropertyMetadata(DefaultRulerThickness, OnVisualPropertyChanged));

    /// <summary>Identifies the <see cref="ScrollOffsetX"/> dependency property.</summary>
    public static readonly DependencyProperty ScrollOffsetXProperty = DependencyProperty.Register(
        nameof(ScrollOffsetX), typeof(double), typeof(GridDecorator),
        new PropertyMetadata(0d, OnVisualPropertyChanged));

    /// <summary>Identifies the <see cref="ScrollOffsetY"/> dependency property.</summary>
    public static readonly DependencyProperty ScrollOffsetYProperty = DependencyProperty.Register(
        nameof(ScrollOffsetY), typeof(double), typeof(GridDecorator),
        new PropertyMetadata(0d, OnVisualPropertyChanged));

    /// <summary>Identifies the <see cref="ContentOffsetX"/> dependency property.</summary>
    public static readonly DependencyProperty ContentOffsetXProperty = DependencyProperty.Register(
        nameof(ContentOffsetX), typeof(double), typeof(GridDecorator),
        new PropertyMetadata(0d, OnVisualPropertyChanged));

    /// <summary>Identifies the <see cref="ContentOffsetY"/> dependency property.</summary>
    public static readonly DependencyProperty ContentOffsetYProperty = DependencyProperty.Register(
        nameof(ContentOffsetY), typeof(double), typeof(GridDecorator),
        new PropertyMetadata(0d, OnVisualPropertyChanged));

    /// <summary>Identifies the <see cref="GridSpacing"/> dependency property.</summary>
    public static readonly DependencyProperty GridSpacingProperty = DependencyProperty.Register(
        nameof(GridSpacing), typeof(double), typeof(GridDecorator),
        new PropertyMetadata(40d, OnVisualPropertyChanged));

    /// <summary>Identifies the <see cref="MajorLineEvery"/> dependency property.</summary>
    public static readonly DependencyProperty MajorLineEveryProperty = DependencyProperty.Register(
        nameof(MajorLineEvery), typeof(int), typeof(GridDecorator),
        new PropertyMetadata(5, OnVisualPropertyChanged));

    /// <summary>Initializes the decorator and its two self-drawn layers.</summary>
    public GridDecorator()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;

        _gridLayer = new GridLayer(this) { IsHitTestVisible = false };
        _rulerLayer = new RulerLayer(this) { IsHitTestVisible = false };
        Panel.SetZIndex(_rulerLayer, 100);
        Children.Add(_gridLayer);
        Children.Add(_rulerLayer);

        SizeChanged += (_, _) =>
        {
            _gridLayer.InvalidateVisual();
            _rulerLayer.InvalidateVisual();
        };
    }

    // A colour placeholder is always a valid string at generation time; the fallback keeps the unboxing
    // warning-free for a consumer who edits one by hand.
    private static Color ParseColor(string text)
        => ColorConverter.ConvertFromString(text) is Color color ? color : Color.FromArgb(0xFF, 0, 0, 0);

    /// <summary>Ruler band thickness, in pixels.</summary>
    public double RulerThickness { get => (double)GetValue(RulerThicknessProperty)!; set => SetValue(RulerThicknessProperty, value); }

    /// <summary>The surface scroll viewer's horizontal offset.</summary>
    public double ScrollOffsetX { get => (double)GetValue(ScrollOffsetXProperty)!; set => SetValue(ScrollOffsetXProperty, value); }

    /// <summary>The surface scroll viewer's vertical offset.</summary>
    public double ScrollOffsetY { get => (double)GetValue(ScrollOffsetYProperty)!; set => SetValue(ScrollOffsetYProperty, value); }

    /// <summary>The canvas content's horizontal offset (<c>CanvasLayout.ActualOffset.Horizontal</c>).</summary>
    public double ContentOffsetX { get => (double)GetValue(ContentOffsetXProperty)!; set => SetValue(ContentOffsetXProperty, value); }

    /// <summary>The canvas content's vertical offset (<c>CanvasLayout.ActualOffset.Vertical</c>).</summary>
    public double ContentOffsetY { get => (double)GetValue(ContentOffsetYProperty)!; set => SetValue(ContentOffsetYProperty, value); }

    /// <summary>World distance between minor grid lines, in pixels.</summary>
    public double GridSpacing { get => (double)GetValue(GridSpacingProperty)!; set => SetValue(GridSpacingProperty, value); }

    /// <summary>How many minor lines make a major one. Values below one are treated as one.</summary>
    public int MajorLineEvery { get => (int)GetValue(MajorLineEveryProperty)!; set => SetValue(MajorLineEveryProperty, value); }

    /// <inheritdoc />
    public double RulerBand => RulerThickness;

    /// <inheritdoc />
    public object? RulerOverlay => _rulerLayer;

    // Folds the scroll offset into the canvas-local origin so the draw code keeps one coordinate system.
    private double LayerOriginX => ContentOffsetX + RulerThickness - ScrollOffsetX;

    private double LayerOriginY => ContentOffsetY + RulerThickness - ScrollOffsetY;

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is GridDecorator decorator)
        {
            decorator._gridLayer.InvalidateVisual();
            decorator._rulerLayer.InvalidateVisual();

            if (e.Property == ScrollOffsetXProperty || e.Property == ScrollOffsetYProperty
                || e.Property == ContentOffsetXProperty || e.Property == ContentOffsetYProperty)
            {
                decorator.OffsetsChanged?.Invoke(decorator, EventArgs.Empty);
            }
        }
    }

    private FormattedText GetLabel(double value)
    {
        var key = Math.Round(value);
        if (_labels.TryGetValue(key, out var cached)) return cached;
        if (_labels.Count >= MaxCachedLabels) _labels.Clear();

        var label = new FormattedText(Format(value), "Segoe UI", 13) { Foreground = LabelBrush };
        TextMeasurement.MeasureText(label);
        _labels[key] = label;
        return label;
    }

    // World grid; origin is the viewport-local projection of the canvas origin.
    private void DrawGrid(DrawingContext dc, double originX, double originY, double width, double height)
    {
        double step = Math.Max(1, GridSpacing);
        double majorStep = step * Math.Max(1, MajorLineEvery);

        double worldLeft = -originX;
        for (double g = WorkflowSurfaceMath.GridFirstLine(worldLeft, step); g <= worldLeft + width; g += step)
        {
            double x = g + originX;
            Pen pen = g == 0 ? AxisPen : (Math.Abs(g % majorStep) < MajorLineEpsilon ? MajorPen : MinorPen);
            dc.DrawLine(pen, new Point(x, 0), new Point(x, height));
        }

        double worldTop = -originY;
        for (double g = WorkflowSurfaceMath.GridFirstLine(worldTop, step); g <= worldTop + height; g += step)
        {
            double y = g + originY;
            Pen pen = g == 0 ? AxisPen : (Math.Abs(g % majorStep) < MajorLineEpsilon ? MajorPen : MinorPen);
            dc.DrawLine(pen, new Point(0, y), new Point(width, y));
        }
    }

    // Ruler band; scroll is already folded into origin.
    private void DrawRulers(DrawingContext dc, double originX, double originY, double width, double height)
    {
        double ruler = Math.Max(0, RulerThickness);
        double step = Math.Max(1, GridSpacing);
        double majorStep = step * Math.Max(1, MajorLineEvery);

        dc.DrawRectangle(RulerBrush, null, new Rect(0, 0, width, ruler));
        dc.DrawRectangle(RulerBrush, null, new Rect(0, 0, ruler, height));
        dc.DrawLine(DividerPen, new Point(ruler, 0), new Point(ruler, height));
        dc.DrawLine(DividerPen, new Point(0, ruler), new Point(width, ruler));

        // Top ruler ticks at the world grid lines crossing the viewport.
        double worldLeft = WorkflowSurfaceMath.GridCanvasLeft(0, originX);
        for (double g = WorkflowSurfaceMath.GridFirstLine(worldLeft, step); g + originX <= width; g += step)
        {
            double x = g + originX;
            if (x < ruler) continue;
            bool major = IsMajor(g, majorStep);
            double tick = major ? ruler - 6 : Math.Max(6, ruler * 0.35);
            dc.DrawLine(IsNearZero(g) ? AxisPen : TickPen, new Point(x, ruler), new Point(x, ruler - tick));
            if (major)
            {
                dc.DrawText(GetLabel(g), new Point(x + 3, 2));
            }
        }

        // Left ruler ticks at the world grid lines crossing the viewport.
        double worldTop = WorkflowSurfaceMath.GridCanvasTop(0, originY);
        for (double g = WorkflowSurfaceMath.GridFirstLine(worldTop, step); g + originY <= height; g += step)
        {
            double y = g + originY;
            if (y < ruler) continue;
            bool major = IsMajor(g, majorStep);
            double tick = major ? ruler - 6 : Math.Max(6, ruler * 0.35);
            dc.DrawLine(IsNearZero(g) ? AxisPen : TickPen, new Point(ruler, y), new Point(ruler - tick, y));
            if (major)
            {
                dc.DrawText(GetLabel(g), new Point(3, y + 2));
            }
        }
    }

    private static bool IsMajor(double g, double majorStep) => Math.Abs(g % majorStep) < MajorLineEpsilon;

    private static bool IsNearZero(double g) => Math.Abs(g) < MajorLineEpsilon;

    private static string Format(double value)
    {
        double abs = Math.Abs(value);
        if (abs < 10000) return Math.Round(value).ToString();
        if (abs < 1000000) return Math.Round(value / 1000.0, 1).ToString() + "K";
        return Math.Round(value / 1000000.0, 1).ToString() + "M";
    }

    // Bottom layer: surface fill + world grid.
    private sealed class GridLayer(GridDecorator owner) : FrameworkElement
    {
        // Fully qualify Size: Core's Size shadows Jalium.UI.Size here.
        protected override Jalium.UI.Size MeasureOverride(Jalium.UI.Size availableSize) => availableSize;

        protected override void OnRender(DrawingContext dc)
        {
            var size = RenderSize;
            if (size.Width <= 0 || size.Height <= 0) return;

            dc.DrawRectangle(SurfaceBrush, null, new Rect(0, 0, size.Width, size.Height));
            owner.DrawGrid(dc, owner.LayerOriginX, owner.LayerOriginY, size.Width, size.Height);
        }
    }

    // Top layer: the floating ruler band.
    private sealed class RulerLayer(GridDecorator owner) : FrameworkElement
    {
        protected override Jalium.UI.Size MeasureOverride(Jalium.UI.Size availableSize) => availableSize;

        protected override void OnRender(DrawingContext dc)
        {
            var size = RenderSize;
            if (size.Width <= 0 || size.Height <= 0) return;

            owner.DrawRulers(dc, owner.LayerOriginX, owner.LayerOriginY, size.Width, size.Height);
        }
    }
}
