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

namespace TemplateNamespace;

/// <summary>
/// Cubic Bézier connection that leaves each port horizontally.
/// </summary>
/// <remarks>
/// <para>
/// The view reads its two ends <b>straight from the model</b> (<c>Sender.Anchor</c> / <c>Receiver.Anchor</c>)
/// rather than from bound properties. On this platform that is not a style choice: a pooled view is rebound many
/// times a second, and a bound endpoint is a frame stale every time — which reads as a link that lags the cards,
/// and as a link drawn from the origin the instant one is created.
/// </para>
/// <para>
/// It also moves its own layout box onto the curve <b>while the model reports a change</b>, never while drawing.
/// This platform's renderer decides whether to draw a child by its layout box, so a box moved during a render pass
/// is always one frame behind what is drawn inside it.
/// </para>
/// <para>
/// The view only paints: it publishes its curve for hit-testing and handles no input itself. Hover feedback is the
/// host's — subscribe <c>IInputEvents</c> on the helper and handle the routed pointer events.
/// </para>
/// </remarks>
public class TemplateClass : UserControl
{
    // Extension point: the least horizontal pull of the two control points. Keep it in step with the curve
    // that is published for hit-testing below.
    private const double MinimumPull = 40;

    // The link this view last published a curve to; retracted on rebind so a pooled view cannot leave a
    // stale curve answering for a link that no longer draws here.
    private ILinkComponent? _publishedLink;

    private ILinkComponent? _link;
    private ISlotComponent? _sender;
    private ISlotComponent? _receiver;
    private PropertyChangedEventHandler? _modelChanged;
    private readonly List<INotifyPropertyChanged> _watchedModels = [];
    private bool _refreshPending;

    // Reused across geometry changes so a repaint never allocates: the four control points and the
    // drawing objects are cached, and the pen only follows a colour / thickness / dash change.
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
    private bool _penBuilt;

    // Geometry-change cache: a repaint that asks for the same four endpoints reuses the built geometry.
    private ILinkComponent? _geometryLink;
    private double _geometryStartLeft;
    private double _geometryStartTop;
    private double _geometryEndLeft;
    private double _geometryEndTop;

    public TemplateClass()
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

    // True while Refresh copies the model's anchors into the endpoint properties; the property callbacks
    // re-enter Refresh, so they must be ignored for that pass.
    private bool _syncingEndpoints;

    #region Dependency properties

    /// <summary>The canvas-local X of the start end.</summary>
    public static readonly DependencyProperty StartLeftProperty =
        DependencyProperty.Register(nameof(StartLeft), typeof(double), typeof(TemplateClass), new PropertyMetadata(0d, OnRenderChanged));

    /// <summary>The canvas-local Y of the start end.</summary>
    public static readonly DependencyProperty StartTopProperty =
        DependencyProperty.Register(nameof(StartTop), typeof(double), typeof(TemplateClass), new PropertyMetadata(0d, OnRenderChanged));

    /// <summary>The canvas-local X of the end end.</summary>
    public static readonly DependencyProperty EndLeftProperty =
        DependencyProperty.Register(nameof(EndLeft), typeof(double), typeof(TemplateClass), new PropertyMetadata(0d, OnRenderChanged));

    /// <summary>The canvas-local Y of the end end.</summary>
    public static readonly DependencyProperty EndTopProperty =
        DependencyProperty.Register(nameof(EndTop), typeof(double), typeof(TemplateClass), new PropertyMetadata(0d, OnRenderChanged));

    /// <summary>The canvas-local X of the start end.</summary>
    public double StartLeft { get => GetValue(StartLeftProperty) is double value ? value : 0d; set => SetValue(StartLeftProperty, value); }

    /// <summary>The canvas-local Y of the start end.</summary>
    public double StartTop { get => GetValue(StartTopProperty) is double value ? value : 0d; set => SetValue(StartTopProperty, value); }

    /// <summary>The canvas-local X of the end end.</summary>
    public double EndLeft { get => GetValue(EndLeftProperty) is double value ? value : 0d; set => SetValue(EndLeftProperty, value); }

    /// <summary>The canvas-local Y of the end end.</summary>
    public double EndTop { get => GetValue(EndTopProperty) is double value ? value : 0d; set => SetValue(EndTopProperty, value); }

    /// <summary>Whether the link should be drawn at all; the model's own visibility is required as well.</summary>
    public static readonly DependencyProperty CanRenderProperty =
        DependencyProperty.Register(nameof(CanRender), typeof(bool), typeof(TemplateClass), new PropertyMetadata(true, OnRenderChanged));

    /// <summary>Whether the curve is drawn dashed as a virtual link.</summary>
    public static readonly DependencyProperty IsVirtualProperty =
        DependencyProperty.Register(nameof(IsVirtual), typeof(bool), typeof(TemplateClass), new PropertyMetadata(false, OnRenderChanged));

    /// <summary>The stroke colour.</summary>
    public static readonly DependencyProperty LineColorProperty =
        DependencyProperty.Register(nameof(LineColor), typeof(Color), typeof(TemplateClass),
            new PropertyMetadata(ParseColor("TemplateLinkColor", Color.FromArgb(0xDD, 0xFF, 0xFF, 0xFF)), OnRenderChanged));

    /// <summary>The stroke width.</summary>
    public static readonly DependencyProperty LineThicknessProperty =
        DependencyProperty.Register(nameof(LineThickness), typeof(double), typeof(TemplateClass),
            new PropertyMetadata((double)TemplateLinkThickness, OnRenderChanged));

    /// <summary>Whether the link should be drawn at all.</summary>
    public bool CanRender { get => GetValue(CanRenderProperty) is true; set => SetValue(CanRenderProperty, value); }

    /// <summary>Whether the curve is drawn dashed as a virtual link.</summary>
    public bool IsVirtual { get => GetValue(IsVirtualProperty) is true; set => SetValue(IsVirtualProperty, value); }

    /// <summary>The stroke colour.</summary>
    public Color LineColor
    {
        get => GetValue(LineColorProperty) is Color color ? color : Colors.White;
        set => SetValue(LineColorProperty, value);
    }

    /// <summary>The stroke width.</summary>
    public double LineThickness
    {
        get => GetValue(LineThicknessProperty) is double value ? value : TemplateLinkThickness;
        set => SetValue(LineThicknessProperty, value);
    }

    private static void OnRenderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((TemplateClass)d).Refresh();

    // Colour tokens are replaced at generation time; fall back when parsing fails.
    private static Color ParseColor(string text, Color fallback)
        => ColorConverter.ConvertFromString(text) is Color color ? color : fallback;

    #endregion

    #region Model binding

    private void SyncEndpoints(ILinkComponent link)
    {
        if (_syncingEndpoints)
        {
            return;
        }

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
        // Rebind: retract the previous curve so a pooled view cannot answer for it.
        _publishedLink?.PublishCurve(null);
        _publishedLink = null;
        Rebind();
        ApplyCanvasTransform();
    }

    private void Rebind()
    {
        var link = DataContext as ILinkComponent;
        if (!ReferenceEquals(link, _link))
        {
            Unhook();

            _link = link;
            _sender = link?.Sender;
            _receiver = link?.Receiver;
            _modelChanged = (_, _) => ScheduleRefresh();

            // Watch both slots and their nodes: a moving node re-measures its slots later in the frame.
            Watch(_sender);
            Watch(_receiver);
            Watch(link);
        }

        Refresh();
    }

    private void Watch(IWorkflowComponent? model)
    {
        if (_modelChanged is null)
        {
            return;
        }

        var notifying = model as INotifyPropertyChanged;
        if (notifying is not null && _watchedModels.Contains(notifying) is false)
        {
            _watchedModels.Add(notifying);
            notifying.PropertyChanged += _modelChanged;
        }

        // A node's anchor change invalidates every slot on its card.
        var node = model is ISlotComponent slot ? slot.Parent : null;
        if (node is not null && _watchedModels.Contains(node) is false)
        {
            _watchedModels.Add(node);
            node.PropertyChanged += _modelChanged;
        }
    }

    // 一条既有 link 被重连到别的槽时，端点引用会换；只订住旧端点的节点会导致新端点移动不再刷新。
    private void Rewatch(ILinkComponent link)
    {
        if (ReferenceEquals(link.Sender, _sender) && ReferenceEquals(link.Receiver, _receiver))
        {
            return;
        }

        Unhook();
        _modelChanged = (_, _) => ScheduleRefresh();
        _sender = link.Sender;
        _receiver = link.Receiver;
        Watch(_sender);
        Watch(_receiver);
        Watch(link);
    }

    private void Unhook()
    {
        if (_modelChanged is not null)
        {
            foreach (var model in _watchedModels)
            {
                model.PropertyChanged -= _modelChanged;
            }
        }

        _watchedModels.Clear();
        _sender = null;
        _receiver = null;
        _modelChanged = null;
    }

    // Defer to the render tick so slot anchors have been re-measured.
    private void ScheduleRefresh()
    {
        if (_refreshPending)
        {
            return;
        }

        _refreshPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            _refreshPending = false;
            Refresh();
        }));
    }

    /// <summary>Re-reads the geometry and moves the layout box onto it; never runs while drawing.</summary>
    private void Refresh()
    {
        if (_syncingEndpoints)
        {
            return;
        }

        var link = _link;
        if (link is not null)
        {
            Rewatch(link);
            SyncEndpoints(link);
        }

        // Draw nothing until the model says visible and the geometry has been measured.
        if (!CanRender || link is null || !link.IsVisible || !link.IsRenderReady()
            || double.IsNaN(StartLeft) || double.IsNaN(StartTop) || double.IsNaN(EndLeft) || double.IsNaN(EndTop))
        {
            _pointCount = 0;
            _hasBounds = false;
            _geometryLink = null;
            RetractPublishedCurve();
            InvalidateVisual();
            return;
        }

        // Same link, same four endpoints: no geometry to rebuild. A repaint (scroll, hover, colour change)
        // reuses the cached geometry; the pen follows a colour/thickness change lazily in OnRender.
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
            _pointCount = 0;
            _hasBounds = false;
            _geometryLink = null;
            RetractPublishedCurve();
            InvalidateVisual();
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
            _pointCount = 0;
            _geometryLink = null;
            RetractPublishedCurve();
            InvalidateVisual();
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

    #endregion

    #region Render

    /// <inheritdoc />
    protected override void OnRender(DrawingContext ctx)
    {
        base.OnRender(ctx);

        // Draw nothing until the model says visible and the geometry has been measured.
        if (!_hasBounds || _geometry is null || _pointCount < 4)
        {
            return;
        }

        // The curve was published from Refresh (geometry change), so a repaint only draws the cached geometry
        // with the cached pen — no LinkCurve, brush, pen or PathGeometry is rebuilt here.
        ctx.DrawGeometry(null, EnsurePen(), _geometry);
    }

    // Drag preview: both endpoints are parentless placeholder slots.
    private static bool IsVirtualLink(ILinkComponent link)
        => link.Sender.Parent is null && link.Receiver.Parent is null;

    // Extension point: the control points set the curve's shape. Core derives them from each port's own edge
    // (LinkCurve.LinkCurvePoints) — keep that source if you replace the drawing.
    private void UpdateGeometry()
    {
        var p0 = new Point(_points[0].X - _originX, _points[0].Y - _originY);
        var p1 = new Point(_points[1].X - _originX, _points[1].Y - _originY);
        var p2 = new Point(_points[2].X - _originX, _points[2].Y - _originY);
        var p3 = new Point(_points[3].X - _originX, _points[3].Y - _originY);

        if (_geometry is null)
        {
            _figure = new PathFigure { StartPoint = p0, IsClosed = false, IsFilled = false };
            _segment = new BezierSegment(p1, p2, p3, true);
            _figure.Segments.Add(_segment);
            _geometry = new PathGeometry();
            _geometry.Figures.Add(_figure);
            return;
        }

        // Reuse the objects across geometry changes rather than allocating a new Path each time.
        _figure!.StartPoint = p0;
        _segment!.Point1 = p1;
        _segment.Point2 = p2;
        _segment.Point3 = p3;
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
            _penBuilt = true;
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

        if (!_penBuilt || _penDashed != dashed)
        {
            _dashStyle ??= new DashStyle([4d, 2d], 0d);
            _strokePen!.DashStyle = dashed ? _dashStyle : DashStyles.Solid;
            _penDashed = dashed;
            _penBuilt = false;
        }

        return _strokePen!;
    }

    // 同一条 link 但当前帧不画时也要收回已发布曲线；否则不可见/未就绪的旧曲线仍能命中。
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

    #endregion
}
