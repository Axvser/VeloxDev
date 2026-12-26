using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.ViewHosting;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>
/// A minimap overlay for WPF that renders a thumbnail overview of all nodes,
/// links, and the visible viewport in the top-right corner.
/// Only the viewport indicator rectangle can be dragged to navigate.
/// </summary>
/// <remarks>
/// Tree subscription, content/viewport mapping, placement and drag math live in the Core
/// <see cref="MinimapPipeline"/>. This class keeps the dependency properties, the platform drawing,
/// and the mouse handlers that feed the input layer.
/// </remarks>
public class WorkflowMinimapOverlay : FrameworkElement, IWorkflowMinimapOverlay
{
    // ── 依赖属性 ────────────────────────────────────────────────────────────

    // 滚动/视口偏移只移动视口块，不动节点几何：走 OnViewportChanged（只重算视口矩形），
    // 而非 OnPropChanged（整套放置与 O(节点数) 的映射列表）。
    public static readonly DependencyProperty ScrollOffsetXProperty =
        DependencyProperty.Register(nameof(ScrollOffsetX), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(0d, OnViewportChanged));

    public static readonly DependencyProperty ScrollOffsetYProperty =
        DependencyProperty.Register(nameof(ScrollOffsetY), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(0d, OnViewportChanged));

    public static readonly DependencyProperty ContentOffsetXProperty =
        DependencyProperty.Register(nameof(ContentOffsetX), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(0d, OnViewportChanged));

    public static readonly DependencyProperty ContentOffsetYProperty =
        DependencyProperty.Register(nameof(ContentOffsetY), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(0d, OnViewportChanged));

    public static readonly DependencyProperty WorkflowTreeProperty =
        DependencyProperty.Register(nameof(WorkflowTree), typeof(ITreeComponent), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(null, (d, e) => ((WorkflowMinimapOverlay)d).OnTreeValueChanged((ITreeComponent?)e.NewValue)));

    public static readonly DependencyProperty ViewportWidthProperty =
        DependencyProperty.Register(nameof(ViewportWidth), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(1d, OnViewportChanged));

    public static readonly DependencyProperty ViewportHeightProperty =
        DependencyProperty.Register(nameof(ViewportHeight), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(1d, OnViewportChanged));

    public static readonly DependencyProperty IsMinimapVisibleProperty =
        DependencyProperty.Register(nameof(IsMinimapVisible), typeof(bool), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(true, OnPropChanged));

    public static readonly DependencyProperty MinimapWidthProperty =
        DependencyProperty.Register(nameof(MinimapWidth), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(200d, OnPropChanged));

    public static readonly DependencyProperty MinimapHeightProperty =
        DependencyProperty.Register(nameof(MinimapHeight), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(140d, OnPropChanged));

    public static readonly DependencyProperty MinimapMarginProperty =
        DependencyProperty.Register(nameof(MinimapMargin), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(12d, OnPropChanged));

    public static readonly DependencyProperty AvailableRightProperty =
        DependencyProperty.Register(nameof(AvailableRight), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(0d, OnPropChanged));

    public static readonly DependencyProperty AvailableTopProperty =
        DependencyProperty.Register(nameof(AvailableTop), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(0d, OnPropChanged));

    public static readonly DependencyProperty AvailableBottomProperty =
        DependencyProperty.Register(nameof(AvailableBottom), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(0d, OnPropChanged));

    public static readonly DependencyProperty RulerThicknessProperty =
        DependencyProperty.Register(nameof(RulerThickness), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(28d, OnPropChanged));

    public static readonly DependencyProperty LinkStrokeThicknessProperty =
        DependencyProperty.Register(nameof(LinkStrokeThickness), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(2.0, OnPropChanged));

    // ── 画刷/样式属性 ───────────────────────────────────────────────────────

    public static readonly DependencyProperty MinimapBackgroundProperty =
        DependencyProperty.Register(nameof(MinimapBackground), typeof(Brush), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(FrozenBrush(Color.FromArgb(0x33, 0x1E, 0x1E, 0x1E)), OnPropChanged));

    public static readonly DependencyProperty MinimapBorderBrushProperty =
        DependencyProperty.Register(nameof(MinimapBorderBrush), typeof(Brush), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(FrozenBrush(Color.FromArgb(220, 148, 163, 184)), OnPropChanged));

    public static readonly DependencyProperty NodeBrushProperty =
        DependencyProperty.Register(nameof(NodeBrush), typeof(Brush), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(FrozenBrush(Color.FromArgb(220, 56, 189, 248)), OnPropChanged));

    public static readonly DependencyProperty LinkBrushProperty =
        DependencyProperty.Register(nameof(LinkBrush), typeof(Brush), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(FrozenBrush(Color.FromArgb(180, 180, 200, 220)), OnPropChanged));

    public static readonly DependencyProperty ViewportStrokeProperty =
        DependencyProperty.Register(nameof(ViewportStroke), typeof(Brush), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(FrozenBrush(Color.FromArgb(240, 255, 255, 255)), OnPropChanged));

    public static readonly DependencyProperty ViewportFillProperty =
        DependencyProperty.Register(nameof(ViewportFill), typeof(Brush), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(FrozenBrush(Color.FromArgb(40, 255, 255, 255)), OnPropChanged));

    public static readonly DependencyProperty ViewportStrokeThicknessProperty =
        DependencyProperty.Register(nameof(ViewportStrokeThickness), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(1.5, OnPropChanged));

    public static readonly DependencyProperty SelectionFillProperty =
        DependencyProperty.Register(nameof(SelectionFill), typeof(Brush), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(FrozenBrush(Color.FromArgb(0x14, 0x4F, 0xC1, 0xFF)), OnPropChanged));

    public static readonly DependencyProperty SelectionStrokeProperty =
        DependencyProperty.Register(nameof(SelectionStroke), typeof(Brush), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(FrozenBrush(Color.FromArgb(0xCC, 0x4F, 0xC1, 0xFF)), OnPropChanged));

    public static readonly DependencyProperty SelectionStrokeThicknessProperty =
        DependencyProperty.Register(nameof(SelectionStrokeThickness), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(1.5, OnPropChanged));

    public static readonly DependencyProperty MinimapCornerRadiusProperty =
        DependencyProperty.Register(nameof(MinimapCornerRadius), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(4.0, OnPropChanged));

    public static readonly DependencyProperty MinimapBorderThicknessProperty =
        DependencyProperty.Register(nameof(MinimapBorderThickness), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(1.0, OnPropChanged));

    public static readonly DependencyProperty NodeCornerRadiusProperty =
        DependencyProperty.Register(nameof(NodeCornerRadius), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(1.0, OnPropChanged));

    public static readonly DependencyProperty ContentPaddingProperty =
        DependencyProperty.Register(nameof(ContentPadding), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(2.0, OnPropChanged));

    public static readonly DependencyProperty MinimapMinSizeProperty =
        DependencyProperty.Register(nameof(MinimapMinSize), typeof(double), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(20.0, OnPropChanged));

    public static readonly DependencyProperty ScrollViewerNameProperty =
        DependencyProperty.Register(nameof(ScrollViewerName), typeof(string), typeof(WorkflowMinimapOverlay),
            new FrameworkPropertyMetadata(null));

    // ── CLR 访问器 ───────────────────────────────────────────────────────────

    public double ScrollOffsetX { get => (double)GetValue(ScrollOffsetXProperty); set => SetValue(ScrollOffsetXProperty, value); }
    public double ScrollOffsetY { get => (double)GetValue(ScrollOffsetYProperty); set => SetValue(ScrollOffsetYProperty, value); }
    public double ContentOffsetX { get => (double)GetValue(ContentOffsetXProperty); set => SetValue(ContentOffsetXProperty, value); }
    public double ContentOffsetY { get => (double)GetValue(ContentOffsetYProperty); set => SetValue(ContentOffsetYProperty, value); }
    /// <inheritdoc />
    public double RulerBand => 0;
    public ITreeComponent? WorkflowTree { get => (ITreeComponent?)GetValue(WorkflowTreeProperty); set => SetValue(WorkflowTreeProperty, value); }
    public double ViewportWidth { get => (double)GetValue(ViewportWidthProperty); set => SetValue(ViewportWidthProperty, value); }
    public double ViewportHeight { get => (double)GetValue(ViewportHeightProperty); set => SetValue(ViewportHeightProperty, value); }
    public bool IsMinimapVisible { get => (bool)GetValue(IsMinimapVisibleProperty); set => SetValue(IsMinimapVisibleProperty, value); }
    public double MinimapWidth { get => (double)GetValue(MinimapWidthProperty); set => SetValue(MinimapWidthProperty, value); }
    public double MinimapHeight { get => (double)GetValue(MinimapHeightProperty); set => SetValue(MinimapHeightProperty, value); }
    /// <inheritdoc />
    public double MinimapMargin { get => (double)GetValue(MinimapMarginProperty); set => SetValue(MinimapMarginProperty, value); }
    /// <inheritdoc />
    public double AvailableRight { get => (double)GetValue(AvailableRightProperty); set => SetValue(AvailableRightProperty, value); }
    /// <inheritdoc />
    public double AvailableTop { get => (double)GetValue(AvailableTopProperty); set => SetValue(AvailableTopProperty, value); }
    /// <inheritdoc />
    public double AvailableBottom { get => (double)GetValue(AvailableBottomProperty); set => SetValue(AvailableBottomProperty, value); }
    public double RulerThickness { get => (double)GetValue(RulerThicknessProperty); set => SetValue(RulerThicknessProperty, value); }
    public double LinkStrokeThickness { get => (double)GetValue(LinkStrokeThicknessProperty); set => SetValue(LinkStrokeThicknessProperty, value); }
    public Brush? MinimapBackground { get => (Brush?)GetValue(MinimapBackgroundProperty); set => SetValue(MinimapBackgroundProperty, value); }
    public Brush? MinimapBorderBrush { get => (Brush?)GetValue(MinimapBorderBrushProperty); set => SetValue(MinimapBorderBrushProperty, value); }
    public Brush? NodeBrush { get => (Brush?)GetValue(NodeBrushProperty); set => SetValue(NodeBrushProperty, value); }
    public Brush? LinkBrush { get => (Brush?)GetValue(LinkBrushProperty); set => SetValue(LinkBrushProperty, value); }
    public Brush? ViewportStroke { get => (Brush?)GetValue(ViewportStrokeProperty); set => SetValue(ViewportStrokeProperty, value); }
    public Brush? ViewportFill { get => (Brush?)GetValue(ViewportFillProperty); set => SetValue(ViewportFillProperty, value); }
    public double ViewportStrokeThickness { get => (double)GetValue(ViewportStrokeThicknessProperty); set => SetValue(ViewportStrokeThicknessProperty, value); }
    public Brush? SelectionFill { get => (Brush?)GetValue(SelectionFillProperty); set => SetValue(SelectionFillProperty, value); }
    public Brush? SelectionStroke { get => (Brush?)GetValue(SelectionStrokeProperty); set => SetValue(SelectionStrokeProperty, value); }
    public double SelectionStrokeThickness { get => (double)GetValue(SelectionStrokeThicknessProperty); set => SetValue(SelectionStrokeThicknessProperty, value); }
    public double MinimapCornerRadius { get => (double)GetValue(MinimapCornerRadiusProperty); set => SetValue(MinimapCornerRadiusProperty, value); }
    public double MinimapBorderThickness { get => (double)GetValue(MinimapBorderThicknessProperty); set => SetValue(MinimapBorderThicknessProperty, value); }
    public double NodeCornerRadius { get => (double)GetValue(NodeCornerRadiusProperty); set => SetValue(NodeCornerRadiusProperty, value); }
    public double ContentPadding { get => (double)GetValue(ContentPaddingProperty); set => SetValue(ContentPaddingProperty, value); }
    public double MinimapMinSize { get => (double)GetValue(MinimapMinSizeProperty); set => SetValue(MinimapMinSizeProperty, value); }
    public string? ScrollViewerName { get => (string?)GetValue(ScrollViewerNameProperty); set => SetValue(ScrollViewerNameProperty, value); }

    // ── 状态 ────────────────────────────────────────────────────────────────

    private readonly MinimapPipeline pipeline;
    private readonly MinimapInputHost inputHost;
    private readonly Action invalidateVisual;
    private ScrollViewer? scrollViewer;

    public WorkflowMinimapOverlay()
    {
        invalidateVisual = InvalidateVisual;
        inputHost = new MinimapInputHost(this);
        pipeline = new MinimapPipeline(new MinimapRenderer(this), new MinimapViewportHost(this), inputHost);
        pipeline.RenderRequested += OnPipelineRenderRequested;

        // 全表面浮层：模板让它铺满表面，小地图自己画在 context 给出的“可用右上角”。
        IsHitTestVisible = true;
        Focusable = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    // 拖拽导航要把滚动写回宿主表面，宿主表面按名字解析。
    internal ScrollViewer? MinimapScrollViewer => scrollViewer;

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters)
    {
        RefreshPipelineSettings();
        var pt = hitTestParameters.HitPoint;
        var bounds = pipeline.MinimapRect;
        var rect = new Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        return rect.Contains(pt) ? new PointHitTestResult(this, pt) : null;
    }

    private void OnLoaded(object? s, RoutedEventArgs e)
    {
        ResolveScrollViewer();

        // 卸载时退过订；重新挂回可视树要把同一棵树重新订上。
        pipeline.Tree = WorkflowTree;
        RefreshPipelineSettings();
    }

    private void OnUnloaded(object? s, RoutedEventArgs e)
    {
        // 防内存泄漏：覆盖层从可视树移除时（如关闭标签页），退订所有树事件、清掉对 ViewModel 对象的强引用。
        pipeline.Tree = null;
        pipeline.PointerCaptureLost();
        inputHost.IsPressed = false;
        scrollViewer = null;
    }

    private void ResolveScrollViewer()
    {
        if (string.IsNullOrWhiteSpace(ScrollViewerName))
        {
            return;
        }

        // 沿可视树上溯找 UserControl（名称作用域属主）。UserControl 的 FindName 能找到其 XAML 里所有命名元素，而 Window.FindName 看不进 UserControl 名称作用域。
        DependencyObject? el = this;
        while (el is not null)
        {
            if (el is UserControl uc)
            {
                var found = uc.FindName(ScrollViewerName);
                if (found is ScrollViewer sv)
                {
                    scrollViewer = sv;
                }

                break;
            }

            el = VisualTreeHelper.GetParent(el);
        }
    }

    // ── 设置同步 ────────────────────────────────────────────────────────────

    private void OnTreeValueChanged(ITreeComponent? tree) => pipeline.Tree = tree;

    private static void OnPropChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((WorkflowMinimapOverlay)d).OnSettingChanged();

    private static void OnViewportChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((WorkflowMinimapOverlay)d).OnViewportSettingChanged();

    // 默认画刷是类型级共享的 Freezable：冻结后既不会被误改，也能跨 dispatcher 使用。
    private static SolidColorBrush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void OnSettingChanged()
    {
        // 尺寸/放置/可用区/节点圆角变了：整套映射都要重算。
        RefreshPipelineSettings();
        pipeline.Invalidate();
    }

    private void OnViewportSettingChanged()
    {
        // 只移动视口块：节点映射与放置沿用上一趟，避免每次滚动重建 O(节点数) 的列表。
        pipeline.InvalidateViewport();
    }

    private void OnPipelineRenderRequested(object? s, EventArgs e) => MarkDirty();

    private void MarkDirty()
    {
        if (!IsVisible)
        {
            return;
        }

        // OnNodePropertyChanged / OnSlotPropertyChanged 可能从 TickManager 循环线程触发（经 BroadcastVisibleItemLayout）；InvalidateVisual 必须在 UI 线程，需要时派发。
        if (Dispatcher.CheckAccess())
        {
            InvalidateVisual();
        }
        else
        {
            // 复用缓存的委托：方法组转委托每次都会分配一枚。
            Dispatcher.BeginInvoke(invalidateVisual);
        }
    }

    // 可用区来自 surface：右侧让开竖滚动条，顶部让开水平刻度，底部让开横滚动条。
    private void RefreshPipelineSettings()
    {
        var width = Math.Max(0, RenderSize.Width);
        var height = Math.Max(0, RenderSize.Height);
        var right = AvailableRight > 0 ? AvailableRight : width;
        var top = Math.Max(0, AvailableTop);
        var bottom = AvailableBottom > top ? AvailableBottom : height;

        pipeline.Metrics = new MinimapMetrics
        {
            Width = MinimapWidth,
            Height = MinimapHeight,
            MinSize = MinimapMinSize,
            Padding = ContentPadding,
            NodeCornerRadius = NodeCornerRadius,
            MinimapCornerRadius = MinimapCornerRadius,
            MinimumThumbSize = 2d,
            Available = new SurfaceAvailableArea
            {
                Right = right,
                Top = top,
                Bottom = bottom,
                Margin = MinimapMargin,
            },
        };
        pipeline.IsVisible = IsMinimapVisible;
    }

    internal void ApplyScrollOffsets(double x, double y)
    {
        scrollViewer?.ScrollToHorizontalOffset(x);
        scrollViewer?.ScrollToVerticalOffset(y);
    }

    // ── 命中测试/拖拽 ──────────────────────────────────────────────────────

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var pt = e.GetPosition(this);
        inputHost.PointerPosition = (pt.X, pt.Y);
        inputHost.IsPressed = true;
        if (pipeline.PointerPressed())
        {
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pt = e.GetPosition(this);
        inputHost.PointerPosition = (pt.X, pt.Y);
        if (!pipeline.IsDragging)
        {
            return;
        }

        pipeline.PointerMoved();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        inputHost.IsPressed = false;
        if (!pipeline.IsDragging)
        {
            return;
        }

        pipeline.PointerReleased();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        inputHost.IsPressed = false;
        pipeline.PointerCaptureLost();
        base.OnLostMouseCapture(e);
    }

    // ── 渲染 ────────────────────────────────────────────────────────────────

    // 画笔与裁剪几何按「画刷引用 + 粗细 / 矩形」缓存：每帧比较即可，不必另挂属性失效回调。
    // Pen 只持有画刷引用，画刷自身变色仍会生效。
    private Pen? _borderPen;
    private Pen? _viewportPen;
    private Pen? _selectionPen;
    private RectangleGeometry? _clipGeometry;

    // 节点层只在几何换了时重建：视口每滚一步都逐节点重画，会让 WPF 的保留式绘制内容每帧多分配
    // O(节点数)。不能拿 MappedNodes 的实例当版本 —— Core 的视口更新与单节点更新都就地改写同一份
    // 映射数组 —— 所以缓存键用映射几何的指纹 + 画刷/圆角/偏移，滚动每帧只追加一条 DrawDrawing。
    private DrawingGroup? _nodeLayer;
    private int _nodeLayerFingerprint;
    private bool _nodeLayerKeyValid;
    private Brush? _nodeLayerBrush;
    private double _nodeLayerRadius;
    private double _nodeLayerOffsetX;
    private double _nodeLayerOffsetY;
    private int _nodeLayerStableFrames;

    private static Pen GetPen(ref Pen? cache, Brush brush, double thickness)
    {
        if (cache is null || !ReferenceEquals(cache.Brush, brush) || cache.Thickness != thickness)
            cache = new Pen(brush, thickness);
        return cache;
    }

    private DrawingGroup? GetNodeLayer(
        MinimapDrawContext context, double offsetX, double offsetY, double radius)
    {
        var brush = NodeBrush;
        if (brush is null)
        {
            _nodeLayer = null;
            _nodeLayerKeyValid = false;
            _nodeLayerBrush = null;
            return null;
        }

        var fingerprint = FingerprintMappedNodes(context);
        var sameGeometry = _nodeLayerKeyValid
            && _nodeLayerFingerprint == fingerprint
            && ReferenceEquals(brush, _nodeLayerBrush)
            && _nodeLayerRadius == radius
            && _nodeLayerOffsetX == offsetX
            && _nodeLayerOffsetY == offsetY;

        if (!sameGeometry)
        {
            // 几何换了（拖动节点、选择器重建）：这一帧按原路直接画，不在这里重建绘制层 ——
            // 连续拖动时每帧都重建一份保留式几何比原路径更贵，而拖动本身每帧都在换几何。
            _nodeLayer = null;
            _nodeLayerFingerprint = fingerprint;
            _nodeLayerKeyValid = true;
            _nodeLayerBrush = brush;
            _nodeLayerRadius = radius;
            _nodeLayerOffsetX = offsetX;
            _nodeLayerOffsetY = offsetY;
            _nodeLayerStableFrames = 0;
            return null;
        }

        if (_nodeLayer is not null)
        {
            return _nodeLayer;
        }

        // 同一份映射连续第三帧才建：拖着节点时每帧都换映射，永远到不了这个门槛；滚动时第二帧起就走缓存。
        if (++_nodeLayerStableFrames < 2)
        {
            return null;
        }

        var layer = new DrawingGroup();
        using (var layerDc = layer.Open())
        {
            foreach (var node in context.MappedNodes)
            {
                layerDc.DrawRoundedRectangle(brush, null,
                    new Rect(offsetX + node.Left, offsetY + node.Top, node.Width, node.Height), radius, radius);
            }
        }

        // 默认画刷是冻结的，整层可冻结；冻结后 WPF 缓存它的绘制实现，滚动时不必每帧重走 2000 个子项。
        // 调用方传入可变画刷时 CanFreeze 为假，保持不冻结以免画刷变色被吞掉。
        if (layer.CanFreeze)
        {
            layer.Freeze();
        }

        _nodeLayer = layer;
        return layer;
    }

    // 映射几何的指纹：就地改写让实例不再是版本，只能逐项哈希。索引遍历不装箱枚举器，也不分配。
    private static int FingerprintMappedNodes(MinimapDrawContext context)
    {
        var nodes = context.MappedNodes;
        var hash = 17;
        for (var index = 0; index < nodes.Count; index++)
        {
            var node = nodes[index];
            hash = unchecked(hash * 31 + node.Left.GetHashCode());
            hash = unchecked(hash * 31 + node.Top.GetHashCode());
            hash = unchecked(hash * 31 + node.Width.GetHashCode());
            hash = unchecked(hash * 31 + node.Height.GetHashCode());
        }

        return hash;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var sz = RenderSize;
        if (sz.Width <= 0 || sz.Height <= 0) return;
        RefreshPipelineSettings();
        pipeline.Render(dc);
    }

    internal void DrawMinimapSurface(DrawingContext dc, MinimapDrawContext context) => DrawMinimap(dc, context);

    /// <summary>
    /// Draws the minimap from <paramref name="context"/>. Override and call <c>base</c> to add to the default drawing.
    /// </summary>
    protected virtual void DrawMinimap(DrawingContext dc, MinimapDrawContext context)
    {
        var bounds = context.GetMinimapRect(MinimapMinSize);
        var mmRect = new Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        var offsetX = mmRect.Left;
        var offsetY = mmRect.Top;
        var cr = Math.Max(0, context.MinimapCornerRadius);

        // 缩略图背景
        if (MinimapBackground is not null)
            dc.DrawRoundedRectangle(MinimapBackground, null, mmRect, cr, cr);
        if (MinimapBorderBrush is not null)
            dc.DrawRoundedRectangle(null, GetPen(ref _borderPen, MinimapBorderBrush, MinimapBorderThickness), mmRect, cr, cr);

        if (_clipGeometry is null || _clipGeometry.Rect != mmRect)
            _clipGeometry = new RectangleGeometry(mmRect);
        dc.PushClip(_clipGeometry);
        try
        {
            // 节点：同一份映射沿用缓存的绘制层，滚动时不再逐节点重建保留式绘制内容。
            var nodeRadius = Math.Max(0, context.NodeCornerRadius);
            if (GetNodeLayer(context, offsetX, offsetY, nodeRadius) is { } nodeLayer)
            {
                dc.DrawDrawing(nodeLayer);
            }
            else if (NodeBrush is { } nodeBrush)
            {
                foreach (var node in context.MappedNodes)
                {
                    dc.DrawRoundedRectangle(nodeBrush, null,
                        new Rect(offsetX + node.Left, offsetY + node.Top, node.Width, node.Height), nodeRadius, nodeRadius);
                }
            }

            // 视口指示块
            if (context.HasViewport && !context.MappedViewport.IsEmpty)
            {
                var vp = context.MappedViewport;
                var vr = new Rect(offsetX + vp.Left, offsetY + vp.Top, vp.Width, vp.Height);
                var ncr = Math.Max(0, context.NodeCornerRadius);
                if (ViewportFill is not null)
                    dc.DrawRoundedRectangle(ViewportFill, null, vr, ncr, ncr);
                if (ViewportStroke is not null)
                    dc.DrawRoundedRectangle(null, GetPen(ref _viewportPen, ViewportStroke, ViewportStrokeThickness), vr, ncr, ncr);
            }

            if (context.HasSelectionFrame && !context.MappedSelection.IsEmpty)
            {
                var selection = context.MappedSelection;
                var sr = new Rect(offsetX + selection.Left, offsetY + selection.Top, selection.Width, selection.Height);
                var scr = Math.Max(0, context.NodeCornerRadius);
                if (SelectionFill is not null)
                    dc.DrawRoundedRectangle(SelectionFill, null, sr, scr, scr);
                if (SelectionStroke is not null && SelectionStrokeThickness > 0)
                    dc.DrawRoundedRectangle(null, GetPen(ref _selectionPen, SelectionStroke, SelectionStrokeThickness), sr, scr, scr);
            }
        }
        finally
        {
            dc.Pop();
        }
    }
}
