// VeloxDev customization: Customize line geometry, color, and thickness here.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using Jalium.UI;
using Jalium.UI.Controls;
using Jalium.UI.Media;
using Jalium.UI.Threading;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;
using VeloxDev.WorkflowSystem.Input;

namespace Demo.Views.Workflow;

/// <summary>Cubic Bézier connection that leaves each port horizontally; it publishes its curve for hit-testing.</summary>
public class LinkView : UserControl
{
    // Extension point: the least horizontal pull of the two control points. Keep it in step with the curve
    // that is published for hit-testing below.
    private const double MinimumPull = 40;

    // VeloxDev customization: the hover glow's colour and spread (this demo only).
    private static readonly Color GlowColor = Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
    private const double GlowSpread = 6;

    // The link this view last published a curve to; retracted on rebind so a pooled view cannot leave a
    // stale curve answering for a link that no longer draws here.
    private ILinkComponent? _publishedLink;

    private ILinkComponent? _link;
    private ISlotComponent? _sender;
    private ISlotComponent? _receiver;
    private readonly List<INotifyPropertyChanged> _watchedModels = [];
    private bool _refreshPending;

    // True while Refresh copies the model's anchors into the endpoint properties; the property callbacks
    // re-enter Refresh, so they must be ignored for that pass.
    private bool _syncingEndpoints;

    // Reused across geometry changes so a repaint never allocates.
    private readonly Point[] _points = new Point[4];
    private int _pointCount;
    private double _originX;
    private double _originY;
    private bool _hasBounds;

    private PathGeometry? _geometry;
    private PathFigure? _figure;
    private BezierSegment? _segment;

    private SolidColorBrush? _strokeBrush;
    private Pen? _strokePen;
    private DashStyle? _dashStyle;
    private Color _penColor;
    private double _penThickness;
    private bool _penDashed;

    private SolidColorBrush? _glowBrush;
    private Pen? _glowPen;
    private double _glowPenThickness;

    // Geometry-change cache: a repaint that asks for the same four endpoints reuses the built geometry.
    private ILinkComponent? _geometryLink;
    private double _geometryStartLeft;
    private double _geometryStartTop;
    private double _geometryEndLeft;
    private double _geometryEndTop;

    public LinkView()
    {
        IsHitTestVisible = false;
        Panel.SetZIndex(this, -100);

        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) =>
        {
            Rebind();
            ApplyCanvasTransform();
        };
    }

    /// <summary>The canvas-local X of the start end.</summary>
    public static readonly DependencyProperty StartLeftProperty = DependencyProperty.Register(nameof(StartLeft), typeof(double), typeof(LinkView), new PropertyMetadata(0d, OnRenderChanged));

    /// <summary>The canvas-local Y of the start end.</summary>
    public static readonly DependencyProperty StartTopProperty = DependencyProperty.Register(nameof(StartTop), typeof(double), typeof(LinkView), new PropertyMetadata(0d, OnRenderChanged));

    /// <summary>The canvas-local X of the end end.</summary>
    public static readonly DependencyProperty EndLeftProperty = DependencyProperty.Register(nameof(EndLeft), typeof(double), typeof(LinkView), new PropertyMetadata(0d, OnRenderChanged));

    /// <summary>The canvas-local Y of the end end.</summary>
    public static readonly DependencyProperty EndTopProperty = DependencyProperty.Register(nameof(EndTop), typeof(double), typeof(LinkView), new PropertyMetadata(0d, OnRenderChanged));

    /// <summary>Whether the link should be drawn at all; the model's own visibility is required as well.</summary>
    public static readonly DependencyProperty CanRenderProperty = DependencyProperty.Register(nameof(CanRender), typeof(bool), typeof(LinkView), new PropertyMetadata(true, OnRenderChanged));

    /// <summary>Whether the curve is drawn dashed as a virtual link.</summary>
    public static readonly DependencyProperty IsVirtualProperty = DependencyProperty.Register(nameof(IsVirtual), typeof(bool), typeof(LinkView), new PropertyMetadata(false, OnRenderChanged));

    /// <summary>The stroke colour.</summary>
    public static readonly DependencyProperty LineColorProperty = DependencyProperty.Register(nameof(LineColor), typeof(Color), typeof(LinkView),
        new PropertyMetadata(ParseColor("#DDFFFFFF", Color.FromArgb(0xDD, 0xFF, 0xFF, 0xFF)), OnRenderChanged));

    /// <summary>The stroke width.</summary>
    public static readonly DependencyProperty LineThicknessProperty = DependencyProperty.Register(nameof(LineThickness), typeof(double), typeof(LinkView),
        new PropertyMetadata((double)2, OnRenderChanged));

    /// <summary>The canvas-local X of the start end.</summary>
    public double StartLeft { get => (double)GetValue(StartLeftProperty)!; set => SetValue(StartLeftProperty, value); }

    /// <summary>The canvas-local Y of the start end.</summary>
    public double StartTop { get => (double)GetValue(StartTopProperty)!; set => SetValue(StartTopProperty, value); }

    /// <summary>The canvas-local X of the end end.</summary>
    public double EndLeft { get => (double)GetValue(EndLeftProperty)!; set => SetValue(EndLeftProperty, value); }

    /// <summary>The canvas-local Y of the end end.</summary>
    public double EndTop { get => (double)GetValue(EndTopProperty)!; set => SetValue(EndTopProperty, value); }

    /// <summary>Whether the link should be drawn at all.</summary>
    public bool CanRender { get => GetValue(CanRenderProperty) is true; set => SetValue(CanRenderProperty, value); }

    /// <summary>Whether the curve is drawn dashed as a virtual link.</summary>
    public bool IsVirtual { get => GetValue(IsVirtualProperty) is true; set => SetValue(IsVirtualProperty, value); }

    /// <summary>The stroke colour.</summary>
    public Color LineColor { get => (Color)GetValue(LineColorProperty)!; set => SetValue(LineColorProperty, value); }

    /// <summary>The stroke width.</summary>
    public double LineThickness { get => (double)GetValue(LineThicknessProperty)!; set => SetValue(LineThicknessProperty, value); }

    private static void OnRenderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((LinkView)d).Refresh();

    // Colour tokens are replaced at generation time; fall back when parsing fails.
    private static Color ParseColor(string text, Color fallback)
        => ColorConverter.ConvertFromString(text) is Color color ? color : fallback;

    #region 悬停高亮与删除（本 demo 专属）

    // VeloxDev customization: 悬停高亮是本 demo 的。订这条线自己的 Helper 即可。
    private bool _lit;
    private ILinkComponent? _inputLink;
    private IInputEvents? _inputEvents;

    private void ResubscribeInput()
    {
        var link = DataContext as ILinkComponent;
        if (ReferenceEquals(link, _inputLink)) return;

        UnsubscribeInput();
        if (link?.GetHelper() is not IInputEvents events) return;

        _inputLink = link;
        _inputEvents = events;
        events.Input.PointerEntered += OnPointerEntered;
        events.Input.PointerExited += OnPointerExited;
        events.Input.KeyDown += OnKeyDown;
    }

    private void UnsubscribeInput()
    {
        if (_inputEvents is { } events)
        {
            events.Input.PointerEntered -= OnPointerEntered;
            events.Input.PointerExited -= OnPointerExited;
            events.Input.KeyDown -= OnKeyDown;
            _inputEvents = null;
        }

        _inputLink = null;
        _lit = false;
    }

    private void OnPointerEntered(object? sender, PointerEnteredEventArgs e)
    {
        _lit = true;
        InvalidateVisual();
    }

    private void OnPointerExited(object? sender, PointerExitedEventArgs e)
    {
        _lit = false;
        InvalidateVisual();
    }

    // VeloxDev customization: 删除也是宿主的 —— 删除键在这里落到 DeleteCommand。
    private void OnKeyDown(object? sender, KeyDownEventArgs e)
    {
        if (e.Key != InputKey.Delete || e.Handle.PreventDefault) return;

        if (DataContext is ILinkComponent link && link.DeleteCommand.CanExecute(null))
        {
            link.DeleteCommand.Execute(null);
        }
    }

    #endregion

    private void SyncEndpoints(ILinkComponent link)
    {
        if (_syncingEndpoints) return;

        _syncingEndpoints = true;
        try
        {
            StartLeft = link.Sender.Anchor.Horizontal;
            StartTop = link.Sender.Anchor.Vertical;
            EndLeft = link.Receiver.Anchor.Horizontal;
            EndTop = link.Receiver.Anchor.Vertical;
        }
        finally
        {
            _syncingEndpoints = false;
        }
    }

    // The surface re-exposes its attached canvas transform as a plain CLR property; walk up to it and copy
    // the value. The surface also pushes later changes to every pooled view.
    private void ApplyCanvasTransform()
    {
        for (var current = VisualTreeHelper.GetParent(this); current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement host
                && WorkflowSurfaceBehavior.GetCanvasTransform(host) is Transform transform)
            {
                RenderTransform = transform;
                return;
            }
        }
    }

    private void OnDataContextChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        RetractPublishedCurve();
        _lit = false;
        Rebind();
        ResubscribeInput();
        ApplyCanvasTransform();
    }

    private void Rebind()
    {
        var link = DataContext as ILinkComponent;
        if (!ReferenceEquals(link, _link))
        {
            Rewatch(link);
        }

        Refresh();
    }

    private void Rewatch(ILinkComponent? link)
    {
        Unhook();
        _link = link;
        _sender = link?.Sender;
        _receiver = link?.Receiver;

        // Watch both slots and their nodes: a moving node re-measures its slots later in the frame.
        Watch(_sender);
        Watch(_receiver);
        Watch(link);
    }

    private void Watch(IWorkflowComponent? model)
    {
        var notifying = model as INotifyPropertyChanged;
        if (notifying is not null && !_watchedModels.Contains(notifying))
        {
            _watchedModels.Add(notifying);
            notifying.PropertyChanged += OnModelChanged;
        }

        // A node's anchor change invalidates every slot on its card.
        var node = model is ISlotComponent slot ? slot.Parent : null;
        if (node is not null && !_watchedModels.Contains(node))
        {
            _watchedModels.Add(node);
            node.PropertyChanged += OnModelChanged;
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e) => ScheduleRefresh();

    private void Unhook()
    {
        foreach (var model in _watchedModels)
        {
            model.PropertyChanged -= OnModelChanged;
        }

        _watchedModels.Clear();
        _sender = null;
        _receiver = null;
    }

    // Defer to the render tick so slot anchors have been re-measured.
    private void ScheduleRefresh()
    {
        if (_refreshPending) return;

        _refreshPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            _refreshPending = false;
            Refresh();
        }));
    }

    // Re-reads the geometry and moves the layout box onto it; never runs while drawing.
    private void Refresh()
    {
        if (_syncingEndpoints) return;

        var link = _link;
        if (link is not null)
        {
            if (!ReferenceEquals(link.Sender, _sender) || !ReferenceEquals(link.Receiver, _receiver))
            {
                Rewatch(link);
            }

            SyncEndpoints(link);
        }

        // Draw nothing until the model says visible and the geometry has been measured.
        if (!CanRender || link is null || !link.IsVisible || !link.IsRenderReady()
            || double.IsNaN(StartLeft) || double.IsNaN(StartTop) || double.IsNaN(EndLeft) || double.IsNaN(EndTop))
        {
            Clear();
            return;
        }

        // Same link, same four endpoints: no geometry to rebuild.
        if (_geometryLink is not null
            && ReferenceEquals(link, _geometryLink)
            && StartLeft == _geometryStartLeft && StartTop == _geometryStartTop
            && EndLeft == _geometryEndLeft && EndTop == _geometryEndTop)
        {
            InvalidateVisual();
            return;
        }

        var points = LinkCurve.LinkCurvePoints(link, StartLeft, StartTop, EndLeft, EndTop, MinimumPull);
        if (points.Length < 4)
        {
            Clear();
            return;
        }

        // Size the box to all four control points; the endpoints alone clip the curve's bulge.
        for (var i = 0; i < 4; i++)
        {
            _points[i] = new Point(points[i].X, points[i].Y);
        }
        _pointCount = 4;

        _hasBounds = WorkflowLinkBounds.Apply(this, _points, out _originX, out _originY);
        if (!_hasBounds)
        {
            Clear();
            return;
        }

        UpdateGeometry();

        // Publish the curve the surface hit-tests against — on geometry change, not on every paint.
        PublishCurve(link, LinkCurve.BuildLinkCubic(link, StartLeft, StartTop, EndLeft, EndTop, MinimumPull));

        _geometryLink = link;
        _geometryStartLeft = StartLeft;
        _geometryStartTop = StartTop;
        _geometryEndLeft = EndLeft;
        _geometryEndTop = EndTop;
        InvalidateVisual();
    }

    private void Clear()
    {
        _pointCount = 0;
        _hasBounds = false;
        _geometryLink = null;
        RetractPublishedCurve();
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnRender(DrawingContext ctx)
    {
        base.OnRender(ctx);
        if (!_hasBounds || _geometry is null || _pointCount < 4) return;

        // VeloxDev customization: the hover glow. Delete this block to ship without it.
        if (_lit)
        {
            ctx.DrawGeometry(null, EnsureGlowPen(), _geometry);
        }

        ctx.DrawGeometry(null, EnsurePen(), _geometry);
    }

    // Drag preview: both endpoints are parentless placeholder slots.
    private static bool IsVirtualLink(ILinkComponent link)
        => link.Sender.Parent is null && link.Receiver.Parent is null;

    // Extension point: the control points set the curve's shape. Core derives them from each port's own edge
    // (LinkCurve.LinkCurvePoints) — keep that source if you replace the drawing.
    private void UpdateGeometry()
    {
        Point Local(int i) => new(_points[i].X - _originX, _points[i].Y - _originY);

        if (_geometry is null)
        {
            _figure = new PathFigure { StartPoint = Local(0), IsClosed = false, IsFilled = false };
            _segment = new BezierSegment(Local(1), Local(2), Local(3), true);
            _figure.Segments.Add(_segment);
            _geometry = new PathGeometry();
            _geometry.Figures.Add(_figure);
            return;
        }

        _figure!.StartPoint = Local(0);
        _segment!.Point1 = Local(1);
        _segment.Point2 = Local(2);
        _segment.Point3 = Local(3);
    }

    // The pen follows colour / thickness / dash changes; it is built once and mutated afterwards.
    private Pen EnsurePen()
    {
        var color = LineColor;
        var thickness = LineThickness;
        var dashed = IsVirtual || (_link is { } link && IsVirtualLink(link));

        if (_strokePen is null)
        {
            _strokeBrush = new SolidColorBrush(color);
            _strokePen = new Pen(_strokeBrush, thickness);
            _penColor = color;
            _penThickness = thickness;
        }
        else
        {
            if (_penColor != color)
            {
                _strokeBrush!.Color = color;
                _penColor = color;
            }

            if (_penThickness != thickness)
            {
                _strokePen.Thickness = thickness;
                _penThickness = thickness;
            }
        }

        if (_penDashed != dashed)
        {
            _dashStyle ??= new DashStyle([4d, 2d], 0d);
            _strokePen!.DashStyle = dashed ? _dashStyle : DashStyles.Solid;
            _penDashed = dashed;
        }

        return _strokePen!;
    }


    // 悬停光晕（本 demo 专属）：颜色恒定，只有线宽随属性变化。
    private Pen EnsureGlowPen()
    {
        var thickness = LineThickness + GlowSpread;
        if (_glowPen is null)
        {
            var halo = Color.FromArgb(0x40, GlowColor.R, GlowColor.G, GlowColor.B);
            _glowBrush = new SolidColorBrush(halo);
            _glowPen = new Pen(_glowBrush, thickness);
            _glowPenThickness = thickness;
        }
        else if (_glowPenThickness != thickness)
        {
            _glowPen.Thickness = thickness;
            _glowPenThickness = thickness;
        }

        return _glowPen;
    }

    private void RetractPublishedCurve()
    {
        _publishedLink?.PublishCurve(null);
        _publishedLink = null;
    }

    // Extension point: change the second argument if one view no longer draws exactly one link.
    private void PublishCurve(ILinkComponent link, LinkCurve curve)
    {
        if (!ReferenceEquals(_publishedLink, link))
        {
            _publishedLink?.PublishCurve(null);
            _publishedLink = link;
        }

        link.PublishCurve(curve, this);
    }
}
