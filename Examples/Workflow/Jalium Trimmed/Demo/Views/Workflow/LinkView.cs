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
/// The view only paints: it publishes its curve for hit-testing and handles no input itself. The hover glow
/// below is <b>this demo's</b> — the template ships the same view without it, so delete those members to get
/// that back.
/// </para>
/// </remarks>
public class LinkView : UserControl
{
    // Extension point: the least horizontal pull of the two control points. Keep it in step with the curve
    // that is published for hit-testing below.
    private const double MinimumPull = 40;

    // VeloxDev customization: the glow's colour and how far it spreads. It reads as the line being lit rather
    // than recoloured — the resting stroke is already near white.
    private static readonly Color GlowColor = Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
    private const double GlowSpread = 6;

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

    // True while Refresh copies the model's anchors into the endpoint properties; the property callbacks
    // re-enter Refresh, so they must be ignored for that pass.
    private bool _syncingEndpoints;

    #region Dependency properties

    /// <summary>The canvas-local X of the start end.</summary>
    public static readonly DependencyProperty StartLeftProperty =
        DependencyProperty.Register(nameof(StartLeft), typeof(double), typeof(LinkView), new PropertyMetadata(0d, OnRenderChanged));

    /// <summary>The canvas-local Y of the start end.</summary>
    public static readonly DependencyProperty StartTopProperty =
        DependencyProperty.Register(nameof(StartTop), typeof(double), typeof(LinkView), new PropertyMetadata(0d, OnRenderChanged));

    /// <summary>The canvas-local X of the end end.</summary>
    public static readonly DependencyProperty EndLeftProperty =
        DependencyProperty.Register(nameof(EndLeft), typeof(double), typeof(LinkView), new PropertyMetadata(0d, OnRenderChanged));

    /// <summary>The canvas-local Y of the end end.</summary>
    public static readonly DependencyProperty EndTopProperty =
        DependencyProperty.Register(nameof(EndTop), typeof(double), typeof(LinkView), new PropertyMetadata(0d, OnRenderChanged));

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
        DependencyProperty.Register(nameof(CanRender), typeof(bool), typeof(LinkView), new PropertyMetadata(true, OnRenderChanged));

    /// <summary>Whether the curve is drawn dashed as a virtual link.</summary>
    public static readonly DependencyProperty IsVirtualProperty =
        DependencyProperty.Register(nameof(IsVirtual), typeof(bool), typeof(LinkView), new PropertyMetadata(false, OnRenderChanged));

    /// <summary>The stroke colour.</summary>
    public static readonly DependencyProperty LineColorProperty =
        DependencyProperty.Register(nameof(LineColor), typeof(Color), typeof(LinkView),
            new PropertyMetadata(Color.FromArgb(0xDD, 0xFF, 0xFF, 0xFF), OnRenderChanged));

    /// <summary>The stroke width.</summary>
    public static readonly DependencyProperty LineThicknessProperty =
        DependencyProperty.Register(nameof(LineThickness), typeof(double), typeof(LinkView),
            new PropertyMetadata((double)2, OnRenderChanged));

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
        get => GetValue(LineThicknessProperty) is double value ? value : 2;
        set => SetValue(LineThicknessProperty, value);
    }

    private static void OnRenderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((LinkView)d).Refresh();

    #endregion

    #region 悬停高亮与删除（本 demo 专属）

    // VeloxDev customization: 悬停高亮是本 demo 的。订**这条线自己的** Helper 就够了 —— 路由会告诉它指针
    // 什么时候进来、什么时候离开，这里不必再去比 target 是谁。视图比树活得短，改绑与摘树都要退订。
    private bool _lit;
    private ILinkComponent? _inputLink;
    private IInputEvents? _inputEvents;

    private void ResubscribeInput()
    {
        var link = DataContext as ILinkComponent;
        if (ReferenceEquals(link, _inputLink))
        {
            return;
        }

        UnsubscribeInput();
        if (link?.GetHelper() is not IInputEvents events)
        {
            return;
        }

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

    // VeloxDev customization: 删除也是宿主的 —— 路由把这次按键交过来（target 就是这条线），删不删、怎么删由这里写。
    private void OnKeyDown(object? sender, KeyDownEventArgs e)
    {
        if (e.Key != InputKey.Delete || e.Handle.PreventDefault)
        {
            return;
        }

        if (DataContext is ILinkComponent link && link.DeleteCommand.CanExecute(null))
        {
            link.DeleteCommand.Execute(null);
        }
    }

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
        // 换绑：先把上一条的曲线收回，免得池化视图留一条陈旧曲线替别人回答命中。
        _publishedLink?.PublishCurve(null);
        _publishedLink = null;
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
            Unhook();

            _link = link;
            _sender = link?.Sender;
            _receiver = link?.Receiver;
            _modelChanged = (_, _) => ScheduleRefresh();

            // 订两端**以及它们各自的节点**：节点动的时候，槽的锚点是适配器在稍后的
            // DispatcherPriority.Render 那一拍重测出来的 —— 只订槽会漏掉「节点已经在动、锚点还没写回」
            // 的那一段（症状是连线整条冻在拖动前的几何上）。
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

        // 节点的锚点变了，它这张卡上的每个槽都要重新量一次 —— 所以也订节点。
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

    // 排到 Render 优先级的下一拍再量：槽锚点的重测也排在那一拍，先来后到保证读到的是重测后的值。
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

        // 同一条线、同样四个端点：几何不必重算。滚动 / 悬停 / 换色引起的重画直接复用缓存，
        // 线宽与颜色在 OnRender 里按需更新画笔。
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

        // 四个控制点一起进盒子 —— 曲线的凸包由它们界定；只按两端点算盒子，会把鼓出端点矩形的那一段切掉。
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

        // 命中判定用的曲线在几何变化时发布，不再每次重画都新建一条 LinkCurve。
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

        // 模型没让画、或者几何还没量过（盒子也还没摆）—— 一笔都不画。
        if (!_hasBounds || _geometry is null || _pointCount < 4)
        {
            return;
        }

        // 曲线在 Refresh（几何变化）时已发布；这里只画缓存的几何与画笔，不再每帧重建。
        // VeloxDev customization: the hover glow. Delete this block to ship without it.
        if (_lit)
        {
            ctx.DrawGeometry(null, EnsureGlowPen(), _geometry);
        }

        ctx.DrawGeometry(null, EnsurePen(), _geometry);
    }

    // 拖拽预览：两端都是占位槽（没有父节点），也就是一条还没落到任何卡片上的线。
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

        _figure!.StartPoint = p0;
        _segment!.Point1 = p1;
        _segment.Point2 = p2;
        _segment.Point3 = p3;
    }

    // 画笔按颜色 / 线宽 / 虚线状态就地更新，不每次重画都新建 Pen 与 Brush。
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

    // 悬停光晕（本 demo 专属）：颜色恒定，只有线宽会随属性变化。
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
