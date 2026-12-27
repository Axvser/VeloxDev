using System;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Jalium.UI;
using Jalium.UI.Controls;
using Jalium.UI.Controls.Primitives;
using Jalium.UI.Input;
using Jalium.UI.Media;
using Jalium.UI.Threading;
using VeloxDev.WorkflowSystem.StandardEx;
using PlatformInput = Jalium.UI.Input;
using Wf = VeloxDev.WorkflowSystem;
using WfInput = VeloxDev.WorkflowSystem.Input;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>
/// The Jalium workflow surface: it finds the template's named parts, keeps the view pool bound to the tree's
/// visible set, drives the viewport and the pan, and forwards pointer and keyboard input to Core's shared input router.
/// </summary>
/// <remarks>
/// <para>
/// It is a <b>host of named parts</b>, not a control you derive from. Put it on the tree template's root and name
/// the parts it should drive:
/// <code>
/// behaviors:WorkflowSurfaceBehavior.IsEnabled="True"
/// behaviors:WorkflowSurfaceBehavior.ScrollViewerName="PART_ScrollViewer"
/// behaviors:WorkflowSurfaceBehavior.CanvasName="PART_Canvas"
/// </code>
/// The tree itself comes from the host's <see cref="FrameworkElement.DataContext"/>.
/// </para>
/// <para>
/// Cards, ports and links are <b>not</b> handled here: those are markup, and each view's own behavior
/// (<c>WorkflowNodeDragBehavior</c>, <c>WorkflowSlotConnectionBehavior</c>, <c>WorkflowSlotLayoutBehavior</c>,
/// <c>WorkflowLinkBounds</c>) owns its gestures. This class only knows about the surface — the world transform,
/// the viewport, and the pointer stream that hover, link deletion and the context menu are decided from.
/// </para>
/// </remarks>
public static class WorkflowSurfaceBehavior
{
    /// <summary>The resource key the view pool's template selector is looked up under.</summary>
    /// <remarks>One name across the seven adapters, so a host that moves platform does not relearn it.</remarks>
    public const string TemplateSelectorKey = "WorkflowTemplateSelector";

    private const double ZoomPinLifetimeMs = 250d;

    /// <summary>Lower bound for the canvas size, so a nearly-empty tree still has a pannable surface.</summary>
    public const double CanvasWidth = 2000d;

    /// <summary>The vertical counterpart of <see cref="CanvasWidth"/>.</summary>
    public const double CanvasHeight = 2000d;

    private sealed class SurfaceState
    {
        public FrameworkElement Host = null!;

        // 部件解析与订阅配对都在 Core 的注册表里：同引用不重订，换件先退旧再进新，Detach 时逐条释放。
        public SurfacePartRegistry Parts { get; } = new();

        public List<IDisposable> PartBindings { get; } = [];

        public ScrollViewer? ScrollViewer => Parts.Get<ScrollViewer>(WorkflowSurfacePart.ScrollViewer);

        public Panel? Canvas => Parts.Get<Panel>(WorkflowSurfacePart.Canvas);

        public FrameworkElement? GridDecoratorElement => Parts.Get<FrameworkElement>(WorkflowSurfacePart.GridDecorator);

        public IWorkflowGridDecorator? GridDecorator => GridDecoratorElement as IWorkflowGridDecorator;

        // 刻度层由适配器在装饰器视觉树里按约定名找出来托管；找不到槽位时退回裁剪兜底。
        public FrameworkElement? RulerOverlay { get; set; }
        public FrameworkElement? ClippedRulerFallback { get; set; }
        public Geometry? SavedRulerClip { get; set; }

        public IWorkflowMinimapOverlay? MinimapOverlay
            => Parts.Get<FrameworkElement>(WorkflowSurfacePart.MinimapOverlay) as IWorkflowMinimapOverlay;

        public FrameworkElement? PointerPressSource => Parts.Get<FrameworkElement>(WorkflowSurfacePart.PointerPressSource);

        public ITreeComponent? Tree;

        public WorkflowInput? Input;

        // 挂在输入路由上的画布滚动口。本类拥有它、宿主拿它去滚；换树时连同 Input 一起换新。
        public IWorkflowSurfaceScroller? Scroller;
        public SurfaceViewportRestoreHostProxy RestoreProxy { get; } = new();
        public WorkflowSurfaceComposition? Surface;

        // 刚刚那一次按下建出来的句柄；订阅者否决了它，平移与组件就都不动手。
        public WorkflowEventHandle? PressHandle;

        // 这一笔按下已经路由过 —— 组件自己路由的，或表面在按下源上路由的，谁先跑谁留下它。
        // 存的是**事件对象本身**：一次物理按下自始至终是同一个 args 实例走完整条隧道，下一次按下必然是
        // 新实例，所以没有谁需要去清它，也就漏不到下一笔。用 bool 就得有人负责收尾，而收尾的人选不出来。
        public MouseButtonEventArgs? RoutedPress;

        // Jalium 的指针事件不带点击次数；由画布局部坐标与按钮合成双击计数。
        public WorkflowClickTracker ClickTracker { get; } = new();

        public ContextMenu? LinkMenu;

        public ILinkComponent? MenuLink;

        // 菜单处理器按菜单实例只挂一次：资源里的 ContextMenu 是复用的，每次右键都 += 会越积越多，
        // 且每个闭包都把当次点中的连线留住。换菜单先退旧的，Detach 时一并退掉。
        public ContextMenu? MenuHandlerMenu;

        public RoutedEventHandler? MenuClosedHandler;

        // 复用的画布位移：模板把 RenderTransform 绑到它上面，就地改 X/Y 不再每次滚动新建一个。
        public TranslateTransform? CanvasTransform;

        public bool IsPanning;

        public Point PanStart;

        public double PanStartHorizontal;

        public double PanStartVertical;

        // 提交的缩放滚动目标，连同**提交那一刻 viewer 所在的位置**（Base）。Jalium 的 ScrollTo 可能异步
        // 落地：落地前发来的旧偏移不能改写视口，否则下一次 Virtualize 会把刚物化的连线剔掉，而节点（按自己
        // 的矩形进池）留下 —— 深缩放闪断。Base 用来分辨这一笔是谁造成的：viewer 若还停在 Base，就是缩放
        // 那次 ScrollTo 的陈旧回声（压住）；已经挪去别处（滚轮 / 平移 / 小地图）就照写真实位置。
        public (double X, double Y, double BaseX, double BaseY, long Ticks)? ZoomPin;

        // pin 的主动到期器：惰性判（只在下次 UpdateViewport 时看 age）会让爆发之后再无事件的模型视口
        // 无限期停在缩放目标上，所以到期就由它来收。
        public DispatcherTimer? ZoomPinTimer;

        public PropertyChangedEventHandler? LayoutChangedHandler;

        public INotifyPropertyChanged? LayoutSource;

        // 解订要用同一个委托实例，所以每一处订阅都留一份。
        public MouseButtonEventHandler? PressSourceDownHandler;

        public MouseEventHandler? MouseMoveHandler;

        public MouseButtonEventHandler? MouseUpHandler;

        public MouseWheelEventHandler? MouseWheelHandler;

        public MouseWheelEventHandler? ZoomWheelHandler;

        public PlatformInput.KeyEventHandler? KeyDownHandler;

        public PlatformInput.KeyEventHandler? KeyUpHandler;

        public MouseEventHandler? LostCaptureHandler;

        public RequestBringIntoViewEventHandler? BringIntoViewHandler;

        public MouseEventHandler? MouseLeaveHandler;

        public EventHandler<WfInput.PointerPressedEventArgs>? InputPressedHandler;

        public EventHandler<ILinkComponent>? LinkRemovedHandler;

        // 视口恢复状态机：捕获、排队、只恢复一次都在 Core，本类只提供延迟与落点。
        public SurfaceViewportRestoreCore? Restore;

        // 虚拟连线端点的落点：SetPointer 会把它拷成新 Anchor，所以这个实例同样只在一次移动内有效。
        // 只在 Helper 没实现 ITreePointerTarget 的回退路径里用；键事件已走输入映射器。
        public Anchor PointerAnchor { get; } = new();

        // 最后一次指针的世界坐标。滚动/缩放不产生 move，但在途 VirtualLink 需要用它重喂端点。
        public Point LastPointerWorld;
        public bool HasPointerWorld;

        // 一次缩放提交里先测量节点、后重画连线；两趟合并成一趟时收集到的连线视图，到这里复用。
        public List<FrameworkElement> ZoomLinks { get; } = [];

        public Action? ZoomLinksAction;
    }

    /// <summary>The attached property that turns the surface on for a host.</summary>
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(WorkflowSurfaceBehavior), new PropertyMetadata(false, OnIsEnabledChanged));

    /// <summary>The attached property naming the <see cref="ScrollViewer"/> whose offsets define the viewport.</summary>
    public static readonly DependencyProperty ScrollViewerNameProperty = DependencyProperty.RegisterAttached(
        "ScrollViewerName", typeof(string), typeof(WorkflowSurfaceBehavior), new PropertyMetadata(null, OnPartNameChanged));

    /// <summary>The attached property naming the panel the view pool fills.</summary>
    public static readonly DependencyProperty CanvasNameProperty = DependencyProperty.RegisterAttached(
        "CanvasName", typeof(string), typeof(WorkflowSurfaceBehavior), new PropertyMetadata(null, OnPartNameChanged));

    /// <summary>The attached property naming the grid-and-ruler decorator.</summary>
    public static readonly DependencyProperty GridDecoratorNameProperty = DependencyProperty.RegisterAttached(
        "GridDecoratorName", typeof(string), typeof(WorkflowSurfaceBehavior), new PropertyMetadata(null, OnPartNameChanged));

    /// <summary>The attached property naming the element a press must land on to start a pan.</summary>
    public static readonly DependencyProperty PointerPressSourceNameProperty = DependencyProperty.RegisterAttached(
        "PointerPressSourceName", typeof(string), typeof(WorkflowSurfaceBehavior), new PropertyMetadata(null, OnPartNameChanged));

    /// <summary>The attached property naming the minimap overlay.</summary>
    public static readonly DependencyProperty MinimapOverlayNameProperty = DependencyProperty.RegisterAttached(
        "MinimapOverlayName", typeof(string), typeof(WorkflowSurfaceBehavior), new PropertyMetadata(null, OnPartNameChanged));

    /// <summary>The attached property that lets the surface drive a zoom gesture of its own.</summary>
    public static readonly DependencyProperty ZoomEnabledProperty = DependencyProperty.RegisterAttached(
        "ZoomEnabled", typeof(bool), typeof(WorkflowSurfaceBehavior), new PropertyMetadata(false, OnZoomEnabledChanged));

    /// <summary>
    /// The transform that carries the world-to-view translation, published on the surface host.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The node and link templates bind their <c>RenderTransform</c> to this, which is how every pooled view
    /// follows the world translate. WPF ships the same value as <c>WorkflowCanvasTransformBehavior.Transform</c>;
    /// the difference here is only that this platform's bindings cannot read an attached property, so the value
    /// is <b>attached here and mirrored onto a plain property by the tree view's own class</b> (see the
    /// <c>workflow-tree-view</c> template) — the templates then bind to that plain property.
    /// </para>
    /// <para>
    /// Setting it on the host rather than the canvas is what lets a slot's anchor be measured with the other six
    /// adapters' contract (<c>WorkflowSurfaceMath.SlotAnchorFromVisualCenter</c>): the translation is inside the
    /// measured subtree, so the measurement must subtract it.
    /// </para>
    /// </remarks>
    public static readonly DependencyProperty CanvasTransformProperty = DependencyProperty.RegisterAttached(
        "CanvasTransform", typeof(Transform), typeof(WorkflowSurfaceBehavior), new PropertyMetadata(null));

    /// <summary>Reads the <c>CanvasTransform</c> attached property from <paramref name="element"/>.</summary>
    public static Transform? GetCanvasTransform(DependencyObject element) => (Transform?)element.GetValue(CanvasTransformProperty);

    /// <summary>Sets the <c>CanvasTransform</c> attached property on <paramref name="element"/>.</summary>
    public static void SetCanvasTransform(DependencyObject element, Transform? value) => element.SetValue(CanvasTransformProperty, value);

    /// <summary>The attached property naming the resource that holds the context menu shown for a link.</summary>
    /// <remarks>
    /// A key rather than the menu itself: this property sits on the surface's own root, where a
    /// <c>{StaticResource}</c> would be evaluated before the dictionary that defines it. The key is resolved by
    /// this behavior once the host is loaded, which sidesteps that ordering.
    /// </remarks>
    public static readonly DependencyProperty LinkMenuKeyProperty = DependencyProperty.RegisterAttached(
        "LinkMenuKey", typeof(string), typeof(WorkflowSurfaceBehavior), new PropertyMetadata(null, OnPartNameChanged));

    private static readonly ConditionalWeakTable<FrameworkElement, SurfaceState> States = new();

    /// <summary>Reads the <c>IsEnabled</c> attached property from <paramref name="element"/>.</summary>
    public static bool GetIsEnabled(DependencyObject element) => element.GetValue(IsEnabledProperty) is true;

    /// <summary>Sets the <c>IsEnabled</c> attached property on <paramref name="element"/>.</summary>
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>Reads the <c>ScrollViewerName</c> attached property from <paramref name="element"/>.</summary>
    public static string? GetScrollViewerName(DependencyObject element) => (string?)element.GetValue(ScrollViewerNameProperty);

    /// <summary>Sets the <c>ScrollViewerName</c> attached property on <paramref name="element"/>.</summary>
    public static void SetScrollViewerName(DependencyObject element, string? value) => element.SetValue(ScrollViewerNameProperty, value);

    /// <summary>Reads the <c>CanvasName</c> attached property from <paramref name="element"/>.</summary>
    public static string? GetCanvasName(DependencyObject element) => (string?)element.GetValue(CanvasNameProperty);

    /// <summary>Sets the <c>CanvasName</c> attached property on <paramref name="element"/>.</summary>
    public static void SetCanvasName(DependencyObject element, string? value) => element.SetValue(CanvasNameProperty, value);

    /// <summary>Reads the <c>GridDecoratorName</c> attached property from <paramref name="element"/>.</summary>
    public static string? GetGridDecoratorName(DependencyObject element) => (string?)element.GetValue(GridDecoratorNameProperty);

    /// <summary>Sets the <c>GridDecoratorName</c> attached property on <paramref name="element"/>.</summary>
    public static void SetGridDecoratorName(DependencyObject element, string? value) => element.SetValue(GridDecoratorNameProperty, value);

    /// <summary>Reads the <c>PointerPressSourceName</c> attached property from <paramref name="element"/>.</summary>
    public static string? GetPointerPressSourceName(DependencyObject element) => (string?)element.GetValue(PointerPressSourceNameProperty);

    /// <summary>Sets the <c>PointerPressSourceName</c> attached property on <paramref name="element"/>.</summary>
    public static void SetPointerPressSourceName(DependencyObject element, string? value) => element.SetValue(PointerPressSourceNameProperty, value);

    /// <summary>Reads the <c>MinimapOverlayName</c> attached property from <paramref name="element"/>.</summary>
    public static string? GetMinimapOverlayName(DependencyObject element) => (string?)element.GetValue(MinimapOverlayNameProperty);

    /// <summary>Sets the <c>MinimapOverlayName</c> attached property on <paramref name="element"/>.</summary>
    public static void SetMinimapOverlayName(DependencyObject element, string? value) => element.SetValue(MinimapOverlayNameProperty, value);

    /// <summary>Reads the <c>ZoomEnabled</c> attached property from <paramref name="element"/>.</summary>
    public static bool GetZoomEnabled(DependencyObject element) => element.GetValue(ZoomEnabledProperty) is true;

    /// <summary>Sets the <c>ZoomEnabled</c> attached property on <paramref name="element"/>.</summary>
    public static void SetZoomEnabled(DependencyObject element, bool value) => element.SetValue(ZoomEnabledProperty, value);

    /// <summary>Reads the <c>LinkMenuKey</c> attached property from <paramref name="element"/>.</summary>
    public static string? GetLinkMenuKey(DependencyObject element) => (string?)element.GetValue(LinkMenuKeyProperty);

    /// <summary>Sets the <c>LinkMenuKey</c> attached property on <paramref name="element"/>.</summary>
    public static void SetLinkMenuKey(DependencyObject element, string? value) => element.SetValue(LinkMenuKeyProperty, value);

    /// <summary>Re-reads the host's named parts and re-syncs the canvas, the viewport and the overlays.</summary>
    /// <param name="host">The element the behavior is enabled on.</param>
    public static void Refresh(FrameworkElement host)
    {
        if (host.GetValue(IsEnabledProperty) is not true || !States.TryGetValue(host, out var state))
        {
            return;
        }

        ResolveNamedParts(host, state);
        EnsureRulerOverlayHosted(state);
        UpdateCanvasSize(state);
        ApplyLayout(state);
        // 捕获必须早于 UpdateViewport —— 那一步会拿控件当前（还没滚过去的）位置覆盖 ViewportOffset。
        CaptureViewportRestore(host, state);
        UpdateViewport(state);
        UpdateOverlays(state);
        QueueViewportRestore(host, state);
        SyncVirtualLink(state);
    }

    private const string RulerOverlayPartName = "PART_RulerOverlay";

    // 滚动/缩放不产生 pointer move，但 VirtualLink 的端点必须跟着视口重算：
    // Sender 端取发起槽当前实测的 Anchor，Receiver 端用最后一次指针世界坐标重喂。
    // 刻度层由适配器按视觉树里的约定名找出：优先模板槽位，其次 ScrollViewer 内容层，
    // 都不可用时退回裁剪兜底；连约定名都没有时裁剪装饰器本身。
    private static void EnsureRulerOverlayHosted(SurfaceState state)
    {
        var viewer = state.ScrollViewer;
        var decorator = state.GridDecoratorElement;
        var ruler = viewer is not null && decorator is not null ? FindRulerOverlay(state, decorator) : null;
        if (!ReferenceEquals(state.RulerOverlay, ruler))
        {
            RestoreRulerClip(state);
            state.RulerOverlay = ruler;
        }

        if (viewer is null || decorator is null)
        {
            RestoreRulerClip(state);
            return;
        }

        if (ruler is null)
        {
            // 装饰器包着 ScrollViewer，裁剪它会连带剪掉滚动条；没有约定名刻度层时保持原样。
            RestoreRulerClip(state);
            return;
        }

        if (TryHostRulerOverlay(viewer, ruler) || TryHostRulerOverlayInsideContent(viewer, ruler))
        {
            RestoreRulerClip(state);
            return;
        }

        RestoreRulerOverlay(decorator, ruler);
        ApplyRulerFallbackClip(state, viewer, ruler);
    }

    private static FrameworkElement? FindRulerOverlay(SurfaceState state, FrameworkElement decorator)
    {
        if (state.RulerOverlay is { } cached && IsDescendantOf(cached, decorator))
        {
            return cached;
        }

        return FindRulerOverlayIn(state, decorator);
    }

    private static bool IsDescendantOf(DependencyObject element, DependencyObject ancestor)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private static FrameworkElement? FindRulerOverlayIn(SurfaceState state, DependencyObject node)
    {
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is null || child is ScrollContentPresenter || ReferenceEquals(child, state.Canvas))
            {
                continue;
            }

            if (child is FrameworkElement element
                && (string.Equals(element.Name, RulerOverlayPartName, StringComparison.Ordinal)
                    || string.Equals(element.Tag as string, RulerOverlayPartName, StringComparison.Ordinal)))
            {
                return element;
            }

            if (FindRulerOverlayIn(state, child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static void ApplyRulerFallbackClip(SurfaceState state, ScrollViewer viewer, FrameworkElement target)
    {
        if (!ReferenceEquals(state.ClippedRulerFallback, target))
        {
            RestoreRulerClip(state);
            state.ClippedRulerFallback = target;
            state.SavedRulerClip = target.Clip;
        }

        if (viewer.ActualWidth <= 0d || viewer.ActualHeight <= 0d)
        {
            return;
        }

        var width = Math.Max(0d, viewer.ActualWidth - GetScrollBarThickness(viewer, vertical: true));
        var height = Math.Max(0d, viewer.ActualHeight - GetScrollBarThickness(viewer, vertical: false));
        if (width <= 0d || height <= 0d)
        {
            return;
        }

        var transform = viewer.TransformToVisual(target);
        if (transform is null)
        {
            return;
        }

        var topLeft = transform.Transform(new Point(0d, 0d));
        var bottomRight = transform.Transform(new Point(width, height));
        var x = Math.Min(topLeft.X, bottomRight.X);
        var y = Math.Min(topLeft.Y, bottomRight.Y);
        var w = Math.Abs(bottomRight.X - topLeft.X);
        var h = Math.Abs(bottomRight.Y - topLeft.Y);
        target.Clip = new RectangleGeometry(new Rect(x, y, w, h));
    }

    private static void RestoreRulerClip(SurfaceState state)
    {
        if (state.ClippedRulerFallback is { } target)
        {
            target.Clip = state.SavedRulerClip;
        }

        state.ClippedRulerFallback = null;
        state.SavedRulerClip = null;
    }

    private static double GetScrollBarThickness(ScrollViewer viewer, bool vertical)
    {
        var visible = vertical
            ? viewer.ComputedVerticalScrollBarVisibility == Visibility.Visible
            : viewer.ComputedHorizontalScrollBarVisibility == Visibility.Visible;
        if (!visible)
        {
            return 0d;
        }

        return vertical
            ? Math.Max(0d, viewer.ActualWidth - viewer.ViewportWidth)
            : Math.Max(0d, viewer.ActualHeight - viewer.ViewportHeight);
    }

    // Jalium 的 ScrollViewer 没有模板根：视觉子级只有内容和两根滚动条。刻度层因此放进内容里，
    // 按 ScrollViewer 尺寸排布并按滚动偏移反向平移，滚动条在内容之后绘制所以仍压在它上面。
    private static bool TryHostRulerOverlayInsideContent(ScrollViewer viewer, FrameworkElement ruler)
    {
        // 经典滚动条槽会把内容裁到视口（不含槽），刻度层填不满槽；滚动条收起成细线时槽里会露出一条笔画缺块。
        // 改用覆盖式滚动条：内容铺满整幅视口，滚动条在内容之后绘制，刻度层因此完整且仍在滚动条之下。
        if (!viewer.IsOverlayScrollBarEnabled)
        {
            viewer.IsOverlayScrollBarEnabled = true;
        }

        if (viewer.Content is Grid existingHost && existingHost.Children.Contains(ruler))
        {
            PinRulerInsideContent(viewer, ruler);
            return true;
        }

        if (viewer.Content is not FrameworkElement content || ReferenceEquals(content, ruler))
        {
            return false;
        }

        if (VisualTreeHelper.GetParent(ruler) is Panel oldParent)
        {
            oldParent.Children.Remove(ruler);
        }

        viewer.Content = null;
        var host = new Grid();
        host.Children.Add(content);
        host.Children.Add(ruler);
        ruler.HorizontalAlignment = HorizontalAlignment.Left;
        ruler.VerticalAlignment = VerticalAlignment.Top;
        ruler.IsHitTestVisible = false;
        Panel.SetZIndex(ruler, 1);
        viewer.Content = host;
        PinRulerInsideContent(viewer, ruler);
        return true;
    }

    private static void PinRulerInsideContent(ScrollViewer viewer, FrameworkElement ruler)
    {
        var width = Math.Max(0d, viewer.ActualWidth);
        var height = Math.Max(0d, viewer.ActualHeight);
        if (double.IsNaN(ruler.Width) || Math.Abs(ruler.Width - width) > 0.5d)
        {
            ruler.Width = width;
        }

        if (double.IsNaN(ruler.Height) || Math.Abs(ruler.Height - height) > 0.5d)
        {
            ruler.Height = height;
        }

        var x = viewer.HorizontalOffset;
        var y = viewer.VerticalOffset;
        if (ruler.RenderTransform is TranslateTransform transform)
        {
            if (Math.Abs(transform.X - x) > 0.25d)
            {
                transform.X = x;
            }

            if (Math.Abs(transform.Y - y) > 0.25d)
            {
                transform.Y = y;
            }

            return;
        }

        ruler.RenderTransform = new TranslateTransform(x, y);
    }

    private static bool TryHostRulerOverlay(ScrollViewer viewer, FrameworkElement ruler)
    {
        var presenter = FindTemplatePresenter(viewer);
        if (presenter is null || VisualTreeHelper.GetParent(presenter) is not Grid panel)
        {
            return false;
        }

        var verticalBar = FindTemplateScrollBar(viewer, 0);
        var horizontalBar = FindTemplateScrollBar(viewer, 1);
        if (verticalBar is null || horizontalBar is null || ReferenceEquals(verticalBar, horizontalBar))
        {
            return false;
        }

        var presenterChild = GetDirectChild(panel, presenter);
        var verticalChild = GetDirectChild(panel, verticalBar);
        var horizontalChild = GetDirectChild(panel, horizontalBar);
        if (presenterChild is null || verticalChild is null || horizontalChild is null)
        {
            return false;
        }

        var presenterIndex = panel.Children.IndexOf(presenterChild);
        var firstBarIndex = Math.Min(panel.Children.IndexOf(verticalChild), panel.Children.IndexOf(horizontalChild));
        if (presenterIndex < 0 || firstBarIndex <= presenterIndex)
        {
            return false;
        }

        var existingIndex = VisualTreeHelper.GetParent(ruler) is Panel existingParent && ReferenceEquals(existingParent, panel)
            ? panel.Children.IndexOf(ruler)
            : -1;
        if (existingIndex > presenterIndex && existingIndex < firstBarIndex)
        {
            return true;
        }

        if (VisualTreeHelper.GetParent(ruler) is Panel oldParent)
        {
            oldParent.Children.Remove(ruler);
        }

        firstBarIndex = Math.Min(panel.Children.IndexOf(verticalChild), panel.Children.IndexOf(horizontalChild));
        Grid.SetRow(ruler, 0);
        Grid.SetColumn(ruler, 0);
        Grid.SetRowSpan(ruler, Math.Max(1, panel.RowDefinitions.Count));
        Grid.SetColumnSpan(ruler, Math.Max(1, panel.ColumnDefinitions.Count));
        ruler.HorizontalAlignment = HorizontalAlignment.Stretch;
        ruler.VerticalAlignment = VerticalAlignment.Stretch;
        ruler.IsHitTestVisible = false;
        Panel.SetZIndex(ruler, 0);
        panel.Children.Insert(Math.Clamp(firstBarIndex, 0, panel.Children.Count), ruler);
        return true;
    }

    private static void RestoreRulerOverlay(FrameworkElement? decorator, FrameworkElement ruler)
    {
        if (decorator is not Panel panel || ReferenceEquals(VisualTreeHelper.GetParent(ruler), panel))
        {
            return;
        }

        if (VisualTreeHelper.GetParent(ruler) is Panel oldParent)
        {
            oldParent.Children.Remove(ruler);
        }

        Panel.SetZIndex(ruler, 100);
        panel.Children.Add(ruler);
    }

    // 只走模板壳：遇到内容呈现器就不再向下，画布里节点自带的 ScrollViewer 不参与解析。
    private static ScrollContentPresenter? FindTemplatePresenter(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is null)
            {
                continue;
            }

            if (child is ScrollContentPresenter presenter)
            {
                return presenter;
            }

            if (FindTemplatePresenter(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    // 模板壳里前两根 ScrollBar 就是两台滚动条；只收不重复的实例。
    private static ScrollBar? FindTemplateScrollBar(DependencyObject root, int ordinal)
    {
        var found = new List<ScrollBar>();
        CollectTemplateScrollBars(root, found);
        return ordinal < found.Count ? found[ordinal] : null;
    }

    private static void CollectTemplateScrollBars(DependencyObject root, List<ScrollBar> found)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is null || child is ScrollContentPresenter)
            {
                continue;
            }

            if (child is ScrollBar bar && !found.Contains(bar))
            {
                found.Add(bar);
            }

            CollectTemplateScrollBars(child, found);
        }
    }

    private static UIElement? GetDirectChild(Panel panel, DependencyObject descendant)
    {
        DependencyObject? current = descendant;
        while (current is not null && !ReferenceEquals(current, panel))
        {
            var parent = VisualTreeHelper.GetParent(current);
            if (ReferenceEquals(parent, panel))
            {
                return current as UIElement;
            }

            current = parent;
        }

        return null;
    }

    private static void SyncVirtualLink(SurfaceState state)
    {
        if (state.Tree is not { } tree || !state.HasPointerWorld || !tree.VirtualLink.IsVisible)
        {
            return;
        }

        var input = WorkflowInput.For(tree);
        if (input.ConnectionSender is not { } senderSlot)
        {
            if (tree.ResetVirtualLinkCommand.CanExecute(null))
            {
                tree.ResetVirtualLinkCommand.Execute(null);
            }

            return;
        }

        if (tree.VirtualLink.Sender is { } sender)
        {
            sender.Anchor = senderSlot.Anchor;
        }

        var world = state.LastPointerWorld;
        if (tree.GetHelper() is WfInput.ITreePointerTarget pointerTarget)
        {
            pointerTarget.SetPointerPosition(world.X, world.Y);
        }
        else
        {
            state.PointerAnchor.Horizontal = world.X;
            state.PointerAnchor.Vertical = world.Y;
            state.PointerAnchor.Layer = 0;
            tree.SetPointerCommand.Execute(state.PointerAnchor);
        }

        tree.StandardSetPreviewReceiver(SlotHitTestEx.HitTest(tree, world.X, world.Y));
    }

    /// <summary>Centers the view on a world point, growing the canvas if the target scroll runs past an edge.</summary>
    /// <param name="host">The element the behavior is enabled on.</param>
    /// <param name="localX">The canvas-local X.</param>
    /// <param name="localY">The canvas-local Y.</param>
    /// <remarks>Shared by the pan and the minimap's drag-to-pan.</remarks>
    public static void NavigateToCanvasLocal(FrameworkElement host, double localX, double localY)
    {
        if (!States.TryGetValue(host, out var state) || state.ScrollViewer is null || state.Tree is null)
        {
            return;
        }

        // 换算、夹取、越界撑大与居中都在 SurfaceScrollerCore，本类只提供读取与写入 ScrollViewer 的宿主。
        new SurfaceScrollerCore(new JaliumSurfaceScrollHost(state)).CenterOn(localX, localY);
    }

    /// <summary>
    /// Re-runs viewport virtualization against the current scroll offsets.
    /// </summary>
    /// <param name="host">The element the behavior is enabled on.</param>
    /// <remarks>
    /// The helper otherwise virtualizes on its ~10 fps dirty timer, so after a zoom burst the pooled views lag
    /// the freshly collapsed anchors by up to ~100 ms. Call this once the scale and the offsets have settled.
    /// </remarks>
    public static void NotifyZoomCommitted(FrameworkElement host)
        => NotifyZoomCommitted(host, double.NaN, double.NaN);

    /// <summary>Re-runs viewport virtualization against a committed scroll target.</summary>
    /// <param name="host">The element the behavior is enabled on.</param>
    /// <param name="horizontalOffset">The committed horizontal offset, or <see cref="double.NaN"/> to read the viewer's.</param>
    /// <param name="verticalOffset">The committed vertical offset, or <see cref="double.NaN"/> to read the viewer's.</param>
    public static void NotifyZoomCommitted(FrameworkElement host, double horizontalOffset, double verticalOffset)
    {
        if (!States.TryGetValue(host, out var state) || state.Tree is not { } tree)
        {
            return;
        }

        if (double.IsNaN(horizontalOffset))
        {
            horizontalOffset = state.ScrollViewer?.HorizontalOffset ?? 0d;
        }

        if (double.IsNaN(verticalOffset))
        {
            verticalOffset = state.ScrollViewer?.VerticalOffset ?? 0d;
        }

        // 钉住提交的目标：Jalium 可能在落地前发一次带旧偏移的 ScrollChanged，那会覆盖掉下面要写的窗口。
        ArmZoomPin(state, horizontalOffset, verticalOffset);
        UpdateViewport(state, horizontalOffset, verticalOffset);
        tree.GetHelper().Virtualize(tree.GetHelper().Viewport);
        UpdateOverlays(state);

        // The slots are measured through the canvas transform, which just changed with the new
        // ActualOffset/Scale. Without a re-measure the anchors (and every link anchored to them)
        // stay at the pre-zoom visual, and the error survives zooming back out.
        if (state.Canvas is not null)
        {
            // One pass over the canvas: measure node views inline, and collect the link views instead of
            // walking the whole child list a second time in the deferred callback. The deferred callback
            // replays only what this pass found; a link materialized after it renders fresh anyway.
            state.ZoomLinks.Clear();
            foreach (var child in state.Canvas.Children)
            {
                if (child is not FrameworkElement view)
                {
                    continue;
                }

                // NotifyZoomCommitted runs after the caller's UpdateLayout, so the slot geometry is
                // final: measure inline. Scheduling it for the render batch leaves one frame where
                // the nodes have moved and the links still use the previous anchors (jitter).
                if (view.DataContext is INodeComponent)
                {
                    WorkflowSlotLayoutBehavior.SyncNow(view);
                }
                else if (view.DataContext is ILinkComponent)
                {
                    state.ZoomLinks.Add(view);
                }
            }

            // The slot anchors are written later in the render batch; repaint the link views once
            // after it so a zoom notch never lands with the previous frame's endpoints.
            var links = state.ZoomLinks;
            state.ZoomLinksAction ??= () =>
            {
                if (state.Canvas is null)
                {
                    return;
                }

                foreach (var link in links)
                {
                    link.InvalidateVisual();
                }
            };
            host.Dispatcher.BeginInvoke(DispatcherPriority.Render, state.ZoomLinksAction);
        }

        SyncVirtualLink(state);
        host.InvalidateVisual();
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement host)
        {
            return;
        }

        if (e.NewValue is true)
        {
            Attach(host);
            return;
        }

        Detach(host);
    }

    private static void OnPartNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement host && host.GetValue(IsEnabledProperty) is true)
        {
            Refresh(host);
        }
    }

    private static void Attach(FrameworkElement host)
    {
        Detach(host);

        var state = new SurfaceState { Host = host, Restore = new SurfaceViewportRestoreCore() };
        States.Add(host, state);

        // 表面必须能拿焦点：Delete 只有这一条到达本层的路。
        host.Focusable = true;

        state.MouseMoveHandler = OnMouseMove;
        state.MouseUpHandler = OnMouseUp;
        state.KeyDownHandler = OnKeyDown;
        state.KeyUpHandler = OnKeyUp;
        state.LostCaptureHandler = OnLostMouseCapture;
        state.BringIntoViewHandler = OnRequestBringIntoView;
        state.MouseLeaveHandler = OnMouseLeave;

        host.Loaded += OnLoaded;
        host.Unloaded += OnUnloaded;
        host.DataContextChanged += OnDataContextChanged;
        // 按下**不挂宿主**：Jalium 的隧道在这条树上到不了宿主（实测：宿主上的 PreviewMouseDown 从不
        // 触发，而 PreviewMouseMove 照常触发），挂在宿主上的按下处理器是永不执行的路由器。按下改由
        // 具名按下源与节点、插槽各自负责，见 OnPointerPressSourceDown 与 RouteComponentPress。
        host.AddHandler(UIElement.PreviewMouseMoveEvent, state.MouseMoveHandler);
        host.AddHandler(UIElement.PreviewMouseUpEvent, state.MouseUpHandler);
        // 普通滚轮不挂宿主：改挂画布的冒泡相，由 ResolveNamedParts 在画布解析出来时装（见 HookWheel）。
        host.AddHandler(UIElement.KeyDownEvent, state.KeyDownHandler);
        host.AddHandler(UIElement.KeyUpEvent, state.KeyUpHandler);
        host.AddHandler(UIElement.LostMouseCaptureEvent, state.LostCaptureHandler);
        host.AddHandler(FrameworkElement.RequestBringIntoViewEvent, state.BringIntoViewHandler);
        host.MouseLeave += state.MouseLeaveHandler;

        ResolveNamedParts(host, state);

        if (host.IsLoaded)
        {
            BindTree(host, state);
        }
    }

    private static void Detach(FrameworkElement host)
    {
        if (!States.TryGetValue(host, out var state))
        {
            return;
        }

        UnbindTree(state);
        ReleaseParts(state);

        state.ZoomPin = null;
        state.ZoomPinTimer?.Stop();
        state.ZoomPinTimer = null;

        host.Loaded -= OnLoaded;
        host.Unloaded -= OnUnloaded;
        host.DataContextChanged -= OnDataContextChanged;
        RemoveHandler(host, UIElement.PreviewMouseMoveEvent, state.MouseMoveHandler);
        RemoveHandler(host, UIElement.PreviewMouseUpEvent, state.MouseUpHandler);
        RemoveHandler(host, UIElement.KeyDownEvent, state.KeyDownHandler);
        RemoveHandler(host, UIElement.KeyUpEvent, state.KeyUpHandler);
        RemoveHandler(host, UIElement.LostMouseCaptureEvent, state.LostCaptureHandler);
        RemoveHandler(host, FrameworkElement.RequestBringIntoViewEvent, state.BringIntoViewHandler);

        if (state.MouseLeaveHandler is not null)
        {
            host.MouseLeave -= state.MouseLeaveHandler;
        }

        States.Remove(host);
    }

    // 订阅用的是委托实例，解订必须给同一个实例；字段可能为空（Attach 中途失败），所以在这里挡一下。
    private static void RemoveHandler(UIElement element, RoutedEvent routedEvent, Delegate? handler)
    {
        if (handler is not null)
        {
            element.RemoveHandler(routedEvent, handler);
        }
    }

    private static void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement host && States.TryGetValue(host, out var state))
        {
            BindTree(host, state);
            Refresh(host);
        }
    }

    private static void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement host && States.TryGetValue(host, out var state))
        {
            state.ZoomPin = null;
            state.ZoomPinTimer?.Stop();
            var wasPanning = state.IsPanning;
            state.IsPanning = false;
            if (wasPanning)
            {
                ClearPanPrefetch(state);
            }
        }
    }

    private static void OnDataContextChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not FrameworkElement host || !States.TryGetValue(host, out var state))
        {
            return;
        }

        UnbindTree(state);
        if (host.IsLoaded)
        {
            BindTree(host, state);
        }

        Refresh(host);
    }

    // ── 部件解析 ──────────────────────────────────────────────────────────

    private static void ResolveNamedParts(FrameworkElement host, SurfaceState state)
    {
        // 状态可能由 Refresh 自己新建（先于 Attach）：绑定没建过就先补上，否则部件会被登记但没人订阅。
        if (state.PartBindings.Count == 0)
        {
            BindParts(host, state);
        }

        // 每次 Refresh 都重解析；注册表按引用比较，没换过的部件不会重订任何东西。
        state.Parts.Set(
            WorkflowSurfacePart.ScrollViewer, ResolvePart<ScrollViewer>(host, GetScrollViewerName(host)));
        state.Parts.Set(
            WorkflowSurfacePart.Canvas, ResolvePart<Panel>(host, GetCanvasName(host)));
        state.Parts.Set(
            WorkflowSurfacePart.GridDecorator, ResolvePart<FrameworkElement>(host, GetGridDecoratorName(host)));
        state.Parts.Set(
            WorkflowSurfacePart.MinimapOverlay, ResolvePart<FrameworkElement>(host, GetMinimapOverlayName(host)));
        state.Parts.Set(
            WorkflowSurfacePart.PointerPressSource, ResolvePart<FrameworkElement>(host, GetPointerPressSourceName(host)));
    }

    // 订阅随部件走：绑定负责「先退旧、再进新」，并把每个部件持有的处理器收在一条订阅里。
    private static void BindParts(FrameworkElement host, SurfaceState state)
    {
        var parts = state.Parts;

        state.PartBindings.Add(new SurfacePartBinding<ScrollViewer>(
            parts,
            WorkflowSurfacePart.ScrollViewer,
            viewer =>
            {
                viewer.ScrollChanged += OnScrollViewerChanged;
                viewer.SizeChanged += OnScrollViewerSizeChanged;
                // 视口可能晚于 ZoomEnabled 解析出来，所以这里也挂一次（幂等）。
                HookZoom(host, state);
            },
            viewer =>
            {
                viewer.PreviewMouseWheel -= state.ZoomWheelHandler;
                viewer.ScrollChanged -= OnScrollViewerChanged;
                viewer.SizeChanged -= OnScrollViewerSizeChanged;
            }));

        state.PartBindings.Add(new SurfacePartBinding<Panel>(
            parts,
            WorkflowSurfacePart.Canvas,
            canvas => HookWheel(state, canvas),
            canvas => UnhookWheel(state, canvas)));

        state.PartBindings.Add(new SurfacePartBinding<FrameworkElement>(
            parts,
            WorkflowSurfacePart.PointerPressSource,
            source =>
            {
                // 「起平移」挂在具名按下源的预览相上，与 WPF 同形。挂在宿主的冒泡相上收不到：
                // 滚动视口那一层会把 MouseDown 标成已处理，宿主的处理器于是整场不触发（实测踩到的）。
                state.PressSourceDownHandler ??= OnPointerPressSourceDown;
                source.PreviewMouseDown += state.PressSourceDownHandler;
            },
            source =>
            {
                if (state.PressSourceDownHandler is not null)
                {
                    source.PreviewMouseDown -= state.PressSourceDownHandler;
                }
            }));
    }

    private static void ReleaseParts(SurfaceState state)
    {
        // 先释放绑定（各自退订当前部件），再清空注册表：Clear 时已经没人订阅，不会重复退订。
        foreach (var binding in state.PartBindings)
        {
            binding.Dispose();
        }

        state.PartBindings.Clear();
        state.Parts.Clear();
    }

    private static T? ResolvePart<T>(FrameworkElement host, string? name) where T : class
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return host.FindName(name!) as T;
    }

    private static void OnZoomEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement host && States.TryGetValue(host, out var state))
        {
            HookZoom(host, state);
        }
    }

    // 普通滚轮挂**画布**（滚动容器的后代）的冒泡相，并带 handledEventsToo。
    // 不挂宿主隧道相：在隧道里置 Handled 会把整个冒泡相抹掉 —— 卡片内层 ScrollViewer 因此一次都滚不到。
    // 画布在 ScrollContentPresenter 之前，冒泡相里 Handled 真挡得住 —— 与 WinUI 那条同形
    // （见 memory/modules/WorkflowSystem/adapters/wpf.md §三·1 与 §三点六）。
    // handledEventsToo:true 是给已被卡片置 Handled 的那一笔留门（卡片自己不处理滚轮）。
    private static void HookWheel(SurfaceState state, Panel canvas)
    {
        state.MouseWheelHandler ??= OnMouseWheel;
        canvas.AddHandler(Mouse.MouseWheelEvent, state.MouseWheelHandler, true);
    }

    // 摘除要用同一个委托实例；绑定把「挂上的那台画布」原样交回来，所以换件不会摘错。
    private static void UnhookWheel(SurfaceState state, Panel canvas)
    {
        if (state.MouseWheelHandler is not null)
        {
            canvas.RemoveHandler(Mouse.MouseWheelEvent, state.MouseWheelHandler);
        }
    }

    // 缩放归表面：Ctrl + 滚轮。挂在 ScrollViewer 的**预览**上，否则滚轮会先被它拿去滚动。
    private static void HookZoom(FrameworkElement host, SurfaceState state)
    {
        state.ZoomWheelHandler ??= OnZoomPreviewMouseWheel;

        if (state.ScrollViewer is { } viewer)
        {
            viewer.PreviewMouseWheel -= state.ZoomWheelHandler;
            if (GetZoomEnabled(host))
            {
                viewer.PreviewMouseWheel += state.ZoomWheelHandler;
            }
        }
    }

    private static void OnZoomPreviewMouseWheel(object? sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewer
            || FindHost(viewer) is not { } host
            || !States.TryGetValue(host, out var state)
            || state.Tree is not { } tree)
        {
            return;
        }

        if (e.KeyboardModifiers != ModifierKeys.Control)
        {
            return;
        }

        // Ctrl+滚轮也先过路由：订阅者在树自己的 InputRelay 上置 PreventDefault 就是「这一次别缩放」。
        // 不读它，这条唯一不进路由的手势就没人能否决。非 Ctrl 的滚轮走 OnMouseWheel 那条，两支笔互不重叠。
        var zoomWorld = WorldPoint(state, e);
        state.LastPointerWorld = zoomWorld;
        state.HasPointerWorld = true;
        var zoomHandle = RoutePointer(state, host, e.GetPosition(host), zoomWorld, e.OriginalSource as DependencyObject,
            PointerRouteKind.Wheel, e.KeyboardModifiers, wheelDelta: e.Delta / 120d);
        if (zoomHandle.PreventDefault)
        {
            e.Handled = true;
            return;
        }

        // 滚轮向上（增量为正）放大。Scale 是**折叠因子** —— 数值越大节点越小，所以放大要除以 1.1。
        var factor = e.Delta > 0 ? 1d / 1.1 : 1.1;
        var layout = tree.Layout;
        var next = Math.Max(0.1, Math.Min(10d, layout.Scale.Horizontal * factor));

        if (layout.ZoomCenter == ZoomCenter.ViewportCenter)
        {
            // 钉住视口中心下方的世界点，绕它折叠，再滚动让那个点不动。
            var (worldX, worldY) = WorkflowSurfaceMath.WorldAtViewportCenter(
                viewer.HorizontalOffset, viewer.VerticalOffset, viewer.ViewportWidth, viewer.ViewportHeight, layout);
            layout.CollapsePivot = new Anchor(worldX, worldY, 0);
            layout.Scale = new Scale(next, next);

            // 深度放大把负向内容折叠过固定画布位移；必须在采纳新偏移前扩大覆盖。
            WorkflowSurfaceMath.EnsureNegativeCover(tree);

            // 先让 ScrollViewer 采纳（可能自动延伸的）范围，再读最大值 —— 否则夹取落在陈旧范围上，
            // 枢轴偏离中心，下一格又重捕一次，读起来就是缩放抖动。
            UpdateCanvasSize(state);
            ApplyLayout(state);
            host.UpdateLayout();
            viewer.UpdateLayout();

            var (targetX, targetY) = WorkflowSurfaceMath.PivotCenterScroll(
                worldX, worldY, layout, viewer.ViewportWidth, viewer.ViewportHeight);
            var maxH = viewer.ScrollableWidth;
            var maxV = viewer.ScrollableHeight;

            // 越界扩展画布，让枢轴总能到达；单纯夹取会把枢轴推离中心并逐格漂移。
            var newX = WorkflowSurfaceMath.ClampScrollOffset(targetX, maxH, layout, horizontal: true);
            var newY = WorkflowSurfaceMath.ClampScrollOffset(targetY, maxV, layout, horizontal: false);
            if (Math.Abs(newX - targetX) > double.Epsilon || Math.Abs(newY - targetY) > double.Epsilon)
            {
                UpdateCanvasSize(state);
                ApplyLayout(state);
                host.UpdateLayout();
                viewer.UpdateLayout();
                maxH = viewer.ScrollableWidth;
                maxV = viewer.ScrollableHeight;
            }

            var committedX = WorkflowSurfaceMath.ClampValue(targetX, 0, maxH);
            var committedY = WorkflowSurfaceMath.ClampValue(targetY, 0, maxV);
            viewer.ScrollToHorizontalOffset(committedX);
            viewer.ScrollToVerticalOffset(committedY);

            // 立刻按提交后的几何重跑一次虚拟化：本家的 ScrollTo 异步落地，等它的脏 tick 会让刚物化的
            // 连线被陈旧视口剔掉约 100ms（深缩放闪断）。
            NotifyZoomCommitted(host, committedX, committedY);
        }
        else
        {
            layout.Scale = new Scale(next, next);
            if (WorkflowSurfaceMath.EnsureNegativeCover(tree))
            {
                UpdateCanvasSize(state);
                ApplyLayout(state);
                host.UpdateLayout();
                viewer.UpdateLayout();
            }

            NotifyZoomCommitted(host);
        }

        e.Handled = true;
    }

    private static void OnScrollViewerChanged(object? sender, ScrollChangedEventArgs e) => RefreshFor(sender);

    private static void OnScrollViewerSizeChanged(object? sender, SizeChangedEventArgs e) => RefreshFor(sender);

    private static void RefreshFor(object? source)
    {
        if (source is DependencyObject node && FindHost(node) is { } host)
        {
            Refresh(host);
        }
    }

    /// <summary>
    /// The tree the surface at or above <paramref name="element"/> is showing, if any.
    /// </summary>
    /// <param name="element">Any element inside the surface — a slot view, a node card, the canvas.</param>
    /// <returns>The tree, or <see langword="null"/> when the element is not inside an enabled surface.</returns>
    /// <remarks>
    /// A slot's own <see cref="FrameworkElement.DataContext"/> is the slot, not the tree, so anything that needs
    /// the tree (cancelling a connection, for one) has to reach the host first.
    /// </remarks>
    public static ITreeComponent? TreeOf(DependencyObject element)
        => FindHost(element)?.DataContext as ITreeComponent;

    private static FrameworkElement? FindHost(DependencyObject source)
    {
        foreach (var ancestor in EnumerateSelfAndVisualAncestors(source))
        {
            if (ancestor is FrameworkElement element && element.GetValue(IsEnabledProperty) is true)
            {
                return element;
            }
        }

        return null;
    }

    // ── 树绑定 ────────────────────────────────────────────────────────────

    private static void BindTree(FrameworkElement host, SurfaceState state)
    {
        if (host.DataContext is not ITreeComponent tree || ReferenceEquals(tree, state.Tree))
        {
            return;
        }

        state.Tree = tree;
        AttachInteraction(state);

        if (state.Canvas is not null)
        {
            if (host.FindResource(TemplateSelectorKey) is DataTemplateSelector selector)
            {
                ViewPool.SetTemplateSelector(state.Canvas, selector);
            }

            ViewPool.SetItemsSource(state.Canvas, tree.GetHelper().VisibleItems);
        }

        if (tree.Layout is INotifyPropertyChanged layout)
        {
            state.LayoutSource = layout;
            state.LayoutChangedHandler = (_, e) => OnLayoutPropertyChanged(host, state, e);
            layout.PropertyChanged += state.LayoutChangedHandler;
        }

        UpdateCanvasSize(state);
        ApplyLayout(state);
        // 这条绑定路径先于 Refresh 跑，所以捕获也要在这里先做一次；否则 UpdateViewport 的写回会先抹掉存档。
        CaptureViewportRestore(host, state);
        UpdateViewport(state);
        UpdateOverlays(state);
        QueueViewportRestore(host, state);
    }

    private static void UnbindTree(SurfaceState state)
    {
        DetachInteraction(state);

        // 换树 / 拆表面时把菜单处理器一起退掉，否则复用的 ContextMenu 会留住上一棵树的闭包。
        state.LinkMenu?.Close();
        DetachMenuHandler(state);
        state.LinkMenu = null;
        state.MenuLink = null;

        if (state.LayoutSource is not null && state.LayoutChangedHandler is not null)
        {
            state.LayoutSource.PropertyChanged -= state.LayoutChangedHandler;
            state.LayoutSource = null;
            state.LayoutChangedHandler = null;
        }

        if (state.Canvas is not null)
        {
            ViewPool.SetItemsSource(state.Canvas, null);
            ViewPool.SetTemplateSelector(state.Canvas, null);
        }

        state.Tree = null;
    }

    private static void OnLayoutPropertyChanged(FrameworkElement host, SurfaceState state, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "ActualSize" or "ActualOffset" or "Scale")
        {
            UpdateCanvasSize(state);
            ApplyLayout(state);
            UpdateViewport(state);
            UpdateOverlays(state);
            host.InvalidateVisual();
        }
    }

    // ── 画布、视口、叠加层 ────────────────────────────────────────────────

    private static double RulerBand(SurfaceState state) => state.GridDecorator?.RulerBand ?? 36d;

    private static void UpdateCanvasSize(SurfaceState state)
    {
        if (state.Canvas is null || state.Tree is null)
        {
            return;
        }

        // 滚动不改变 max(2000, ActualSize)；同值再 InvalidateMeasure 会让每个滚动步都重测整块画布。
        var width = Math.Max(CanvasWidth, state.Tree.Layout.ActualSize.Width);
        var height = Math.Max(CanvasHeight, state.Tree.Layout.ActualSize.Height);
        if (state.Canvas.Width == width && state.Canvas.Height == height)
        {
            return;
        }

        state.Canvas.Width = width;
        state.Canvas.Height = height;
        state.Canvas.InvalidateMeasure();
    }


    private static void PushCanvasTransform(SurfaceState state)
    {
        if (state.Canvas is null || state.CanvasTransform is null)
        {
            return;
        }

        foreach (var child in state.Canvas.Children)
        {
            if (child is FrameworkElement view && !ReferenceEquals(view.RenderTransform, state.CanvasTransform))
            {
                view.RenderTransform = state.CanvasTransform;
            }
        }
    }

    private static void ApplyLayout(SurfaceState state)
    {
        if (state.Canvas is null || state.Tree is null)
        {
            return;
        }

        var offset = state.Tree.Layout.ActualOffset;
        var transform = state.CanvasTransform;
        if (transform is null)
        {
            // 世界位移**发布在宿主上**（附着属性），由节点/连线模板绑到各自的 RenderTransform —— 与 WPF 同一条路。
            // 挂在宿主而不是画布上，是槽锚点能用其余六家那个契约的前提：位移在被测量子树之内，测量时就该减掉它。
            state.CanvasTransform = transform = new TranslateTransform(offset.Horizontal, offset.Vertical);
            SetCanvasTransform(state.Host, transform);
            PushCanvasTransform(state);
            return;
        }

        if (transform.X == offset.Horizontal && transform.Y == offset.Vertical)
        {
            return;
        }

        // 复用同一个 TranslateTransform：绑到它上面的每个模板都跟着变，不再每步换一个新对象。
        transform.X = offset.Horizontal;
        transform.Y = offset.Vertical;
        // 共享对象变 X/Y 不会触发附着属性的 PropertyChanged；已存在的池化子视图若在
        // 变换创建前绑定过，RenderTransform 仍是 null，必须在这里补推。
        PushCanvasTransform(state);
        state.Host.InvalidateVisual();
    }

    private static void UpdateViewport(SurfaceState state)
    {
        if (state.ScrollViewer is { } viewer && state.ZoomPin is { } pin)
        {
            var landed = Math.Abs(viewer.HorizontalOffset - pin.X) < 0.5
                      && Math.Abs(viewer.VerticalOffset - pin.Y) < 0.5;
            var ageMs = (DateTime.UtcNow.Ticks - pin.Ticks) / TimeSpan.TicksPerMillisecond;

            if (landed || ageMs > ZoomPinLifetimeMs)
            {
                state.ZoomPin = null;
            }
            else if (Math.Abs(viewer.HorizontalOffset - pin.BaseX) < 0.5
                  && Math.Abs(viewer.VerticalOffset - pin.BaseY) < 0.5)
            {
                // viewer 还停在提交前的位置 —— 这一笔只能是缩放那次 ScrollTo 的陈旧回声，压住它，
                // 照写提交后的目标。（pin 存在的理由就是这一条：别让陈旧窗口把刚物化的连线裁掉。）
                UpdateViewport(state, pin.X, pin.Y);
                return;
            }
            else
            {
                // viewer 已经离开了提交前的位置 —— 是滚轮 / 平移 / 小地图把它滚走的，这一笔写的是真实
                // 位置，没有理由再压。压了就是「屏上是新视口、池里是旧视口的项」。
                state.ZoomPin = null;
            }
        }

        UpdateViewport(state, state.ScrollViewer?.HorizontalOffset ?? 0d, state.ScrollViewer?.VerticalOffset ?? 0d);
    }

    // 记下提交的目标与提交那一刻 viewer 的位置，并**主动**排一个到期器。惰性到期只在「下一次有人来调
    // UpdateViewport」时才判 —— 爆发之后再没有后续滚动 / 尺寸 / 缩放事件时，pin 会一直挂着。
    private static void ArmZoomPin(SurfaceState state, double horizontalOffset, double verticalOffset)
    {
        state.ZoomPin = (
            horizontalOffset,
            verticalOffset,
            state.ScrollViewer?.HorizontalOffset ?? horizontalOffset,
            state.ScrollViewer?.VerticalOffset ?? verticalOffset,
            DateTime.UtcNow.Ticks);

        var timer = state.ZoomPinTimer;
        if (timer is null)
        {
            timer = new DispatcherTimer(DispatcherPriority.Normal, state.Host.Dispatcher);
            timer.Tick += (_, _) => ExpireZoomPin(state);
            state.ZoomPinTimer = timer;
        }

        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(ZoomPinLifetimeMs);
        timer.Start();
    }

    private static void ExpireZoomPin(SurfaceState state)
    {
        state.ZoomPinTimer?.Stop();
        if (state.ZoomPin is null)
        {
            return;
        }

        // 到期即清，并按 viewer 的真实位置重写模型视口 —— 把「一直停在缩放目标」这个状态主动收掉，
        // 而不是等下一次事件（那可能永远不来）。
        state.ZoomPin = null;
        UpdateViewport(state);
        UpdateOverlays(state);
        state.Host.InvalidateVisual();
    }

    private static void UpdateViewport(SurfaceState state, double horizontalOffset, double verticalOffset)
    {
        if (state.Tree is not { } tree)
        {
            return;
        }

        var viewportWidth = state.ScrollViewer?.ViewportWidth ?? 0d;
        var viewportHeight = state.ScrollViewer?.ViewportHeight ?? 0d;

        // 把浮动标尺带算进虚拟化，免得靠它内侧那条边的节点提前一个标尺厚度被剔除。
        tree.SetVirtualizeInset(left: RulerBand(state), top: RulerBand(state));

        if (viewportWidth <= 0d || viewportHeight <= 0d)
        {
            // 视口还没测量（树可能早于窗口布局绑上，而 Jalium 的视口在初次布局时可能不发 ScrollChanged）。
            // 退回整块画布，让第一次 Virtualize 立刻物化出初始的节点与连线，而不是在 0 尺寸视口上空转。
            // 这一支**不写回** ViewportOffset：此时读到的不是用户位置，写回会用一个假位置盖掉存档。
            var layout = tree.Layout;
            tree.GetHelper().Viewport = new Viewport(
                0d, 0d,
                Math.Max(CanvasWidth, layout.ActualSize.Width),
                Math.Max(CanvasHeight, layout.ActualSize.Height));
            return;
        }

        // 视口是画布局部坐标（世界 = 滚动 − ActualOffset），换算与持久化都在 SurfaceMetricsPush.PushViewport。
        SurfaceMetricsPush.PushViewport(ReadMetrics(state, horizontalOffset, verticalOffset), tree);
    }

    private static void UpdateOverlays(SurfaceState state)
    {
        if (state.Tree is not { } tree || state.ScrollViewer is null)
        {
            return;
        }

        var metrics = ReadMetrics(state);
        if (state.GridDecorator is { } decorator)
        {
            SurfaceMetricsPush.PushGrid(metrics, decorator, tree);
        }

        if (state.MinimapOverlay is { } minimap)
        {
            SurfaceMetricsPush.PushMinimap(metrics, minimap, tree);
        }
    }

    // 平台读数 → Core 的快照。可用边缘的减法、滚动/内容偏移的换算都在 Core，本类只报事实。
    private static SurfaceMetrics ReadMetrics(SurfaceState state)
        => ReadMetrics(
            state,
            state.ScrollViewer?.HorizontalOffset ?? 0d,
            state.ScrollViewer?.VerticalOffset ?? 0d);

    private static SurfaceMetrics ReadMetrics(SurfaceState state, double horizontalOffset, double verticalOffset)
    {
        var viewer = state.ScrollViewer;
        var tree = state.Tree;
        if (viewer is null || tree is null)
        {
            return default;
        }

        var overlayElement = state.MinimapOverlay as FrameworkElement;
        var overlayWidth = overlayElement?.ActualWidth ?? 0d;
        var overlayHeight = overlayElement?.ActualHeight ?? 0d;
        if (overlayWidth <= 0d) overlayWidth = viewer.ActualWidth;
        if (overlayHeight <= 0d) overlayHeight = viewer.ActualHeight;

        // 本家没有 WPF 的 SystemParameters.VerticalScrollBarWidth：ViewportWidth 是内容区（不含滚动条），
        // 与 ActualWidth 的差值就是滚动条占掉的那一条；只在 Computed 可见时减，避免把边框/内边距当成滚动条。
        var verticalBar = viewer.ComputedVerticalScrollBarVisibility == Visibility.Visible
            ? Math.Max(0d, viewer.ActualWidth - viewer.ViewportWidth)
            : 0d;
        var horizontalBar = viewer.ComputedHorizontalScrollBarVisibility == Visibility.Visible
            ? Math.Max(0d, viewer.ActualHeight - viewer.ViewportHeight)
            : 0d;
        var rulerBand = state.GridDecorator?.RulerBand ?? 0d;
        var margin = state.MinimapOverlay?.MinimapMargin ?? 0d;

        return SurfaceMetrics.Create(
            horizontalOffset,
            verticalOffset,
            tree.Layout.ActualOffset.Horizontal,
            tree.Layout.ActualOffset.Vertical,
            viewer.ViewportWidth,
            viewer.ViewportHeight,
            overlayWidth,
            overlayHeight,
            rulerBand,
            verticalBar,
            horizontalBar,
            margin);
    }

    // 树刚挂上来且不是上一棵：把它存档里的视口位置排进待恢复（世界 → 滚动）。
    // 必须在任何 UpdateViewport 之前 —— 那一步会拿控件当前（还没滚过去的）位置覆盖 ViewportOffset。
    private static void CaptureViewportRestore(FrameworkElement host, SurfaceState state)
    {
        if (host.DataContext is not ITreeComponent viewModel) return;
        state.Restore?.Capture(viewModel);
    }

    // 布局稳定后再滚：DataContext 变化这一刻控件往往还没排版，Extent 还是 0，直接滚会被夹没。
    // 控件也还没解析出来时就保留待恢复标记 —— 下一次 Refresh 会再排一次，这就是重试。
    private static void QueueViewportRestore(FrameworkElement host, SurfaceState state)
    {
        var restoreHost = new JaliumViewportRestoreHost(host, state);
        state.RestoreProxy.Target = restoreHost;
        state.Restore?.Schedule(restoreHost, () =>
        {
            UpdateViewport(state);
            UpdateOverlays(state);
        });
    }

    // ── 输入 ──────────────────────────────────────────────────────────────

    private static void AttachInteraction(SurfaceState state)
    {
        if (state.Tree is not { } tree)
        {
            return;
        }

        var input = WorkflowInput.For(tree);
        state.Input = input;

        // 画布滚动归适配器（见 OnMouseWheel）：订阅方被拦下之后从这里滚，不必知道这家用的是 ScrollViewer。
        // 换算、夹取、越界撑大与居中都在 SurfaceScrollerCore，本类只把 ScrollViewer 的读数与写入包成宿主。
        var scroller = new SurfaceScrollerCore(new JaliumSurfaceScrollHost(state));
        state.Scroller = scroller;
        state.Surface = new WorkflowSurfaceComposition(
            scroller,
            scroller,
            new DelegateSurfaceMetricsSource(() => ReadMetrics(state)),
            state.RestoreProxy);
        input.Scroller = state.Surface;
        input.Navigator = state.Surface;
        input.ScrollHost = scroller.Host;
        input.EnableEscapePreset();

        if (tree.GetHelper() is WfInput.IInputEvents events)
        {
            state.InputPressedHandler = (_, e) => OnLinkPointerPressed(state, e);
            events.Input.PointerPressed += state.InputPressedHandler;
        }

        state.LinkRemovedHandler = (_, link) => OnLinkRemoved(state, link);
        tree.GetHelper().LinkRemoved += state.LinkRemovedHandler;
    }

    private static void DetachInteraction(SurfaceState state)
    {
        // 只在还挂着自己那一个时才摘：同一棵树上两个表面时，摘别人的会把对方的滚动口一起清掉。
        if (state.Input is { } released && ReferenceEquals(released.Scroller, state.Surface))
        {
            released.Scroller = null;
            released.Navigator = null;
            released.ScrollHost = null;
        }

        state.Scroller = null;

        if (state.Tree is not { } tree)
        {
            state.Input = null;
            return;
        }

        var helper = tree.GetHelper();
        if (helper is WfInput.IInputEvents events && state.InputPressedHandler is not null)
        {
            events.Input.PointerPressed -= state.InputPressedHandler;
        }

        if (state.LinkRemovedHandler is not null)
        {
            helper.LinkRemoved -= state.LinkRemovedHandler;
        }

        // 解绑时菜单还开着就先收：Closed 会顺手把挂起放开。
        state.LinkMenu?.Close();
        state.InputPressedHandler = null;
        state.LinkRemovedHandler = null;
        state.Input = null;
    }

    private static void OnRequestBringIntoView(object? sender, RequestBringIntoViewEventArgs e)
    {
        // 只拦目标是自己（整块画布）的那一次：卡片里的控件发起的请求照旧往上冒，
        // 否则平台会把整块画布卷进视口、画布跳原点。
        if (sender is FrameworkElement host && ReferenceEquals(e.TargetObject, host))
        {
            e.Handled = true;
        }
    }

    // 起平移，并且**路由这一笔按下**。挂在具名按下源的预览相上（见 ResolveNamedParts）：宿主上收不到，
    // 按下源上收得到（实测），所以这里就是表面能拿到句柄的唯一位置 —— 句柄在手，订阅者才能否决这一次平移。
    private static void OnPointerPressSourceDown(object? sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement source
            || FindHost(source) is not { } host
            || !States.TryGetValue(host, out var state)
            || state.ScrollViewer is null)
        {
            return;
        }

        // 键要有人接：焦点得落在表面自己身上，Ctrl+Z 才有路由 —— 先前只在**悬停到连线**时收焦点，
        // 点一下空白画布是收不到的，键于是静默不来。卡片里的可编辑控件除外：在那里按 Ctrl+Z 撤的该是文字。
        // 隧道相保证这一条对落在卡片上的按下也成立（按下源是卡片的祖先）。
        if (!IsInsideEditable(e.OriginalSource as DependencyObject))
        {
            host.Focus();
        }

        if (e.ChangedButton != PlatformInput.MouseButton.Left)
        {
            return;
        }

        // 按在卡片/端口上的那一按是它们自己的手势 —— 具名源可能包着它们，所以这一道仍要有。
        if (e.OriginalSource is DependencyObject originalSource && !IsBlankSurfaceInteraction(originalSource, state))
        {
            return;
        }

        // 这一笔可能已经由节点卡片或插槽自己路由过（两者与按下源谁先跑，取决于路径怎么搭起来，
        // 这里不做假设）：这次不归表面 —— 不平移，也不再路由。
        if (ReferenceEquals(state.RoutedPress, e))
        {
            return;
        }

        state.PressHandle = RoutePointer(state, host, e.GetPosition(host), WorldPoint(state, e), e.OriginalSource as DependencyObject,
            PointerRouteKind.Pressed, e.KeyboardModifiers, e.ChangedButton);
        state.RoutedPress = e;

        // 订阅者在这一笔上说「走自己的路」，平移就让开。
        if (state.PressHandle.PreventDefault)
        {
            return;
        }

        state.IsPanning = true;
        state.ZoomPin = null;
        state.PanStart = e.GetPosition(host);
        state.PanStartHorizontal = state.ScrollViewer.HorizontalOffset;
        state.PanStartVertical = state.ScrollViewer.VerticalOffset;
        host.CaptureMouse();
        e.Handled = true;
    }

    private static void OnMouseMove(object? sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement host || !States.TryGetValue(host, out var state))
        {
            return;
        }

        if (state.IsPanning)
        {
            PanMoved(host, state, e);
            return;
        }

        if (state.Tree is not { } tree)
        {
            return;
        }

        // 拉线时指针下挂着橡皮筋：把指针的世界坐标喂给树，虚拟连线那一端就跟着走，
        // 池化出来的连线视图按绑定重画 —— 预览是这么来的，表面不自己画一笔。
        var world = WorldPoint(state, e);
        state.LastPointerWorld = world;
        state.HasPointerWorld = true;

        // 橡皮筋只在拖拽期间可见：StandardSendConnection 把两端锚点设到发起槽位、置 IsVisible 之后，
        // 移动才需要把另一端喂给 StandardSetPointer；StandardResetVirtualLink 置回 false 并清空锚点。
        // 隐藏时那条命令对模型没有任何可观察的效果，整条命令（及其通知）这一笔移动可以省掉。
        // 复用的 PointerAnchor 只在这条命令内有效：它把坐标拷进 Receiver.Anchor，不留引用。
        var input = WorkflowInput.For(tree);
        if (tree.VirtualLink is { IsVisible: true, Sender: not null, Receiver: not null }
            && input.ConnectionSender is not null)
        {
            if (tree.GetHelper() is WfInput.ITreePointerTarget pointerTarget)
            {
                pointerTarget.SetPointerPosition(world.X, world.Y);
            }
            else
            {
                state.PointerAnchor.Horizontal = world.X;
                state.PointerAnchor.Vertical = world.Y;
                state.PointerAnchor.Layer = 0;
                tree.SetPointerCommand.Execute(state.PointerAnchor);
            }
        }

        // 没有在途 sender、或左键已经松开（up 落在窗口外）的可见 VirtualLink 是残留：
        // 收掉，不要让它在无按键时继续跟指针。
        if (tree.VirtualLink.IsVisible
            && (input.ConnectionSender is null || e.LeftButton != MouseButtonState.Pressed))
        {
            if (tree.ResetVirtualLinkCommand.CanExecute(null))
            {
                tree.ResetVirtualLinkCommand.Execute(null);
            }
        }

        // 橡皮筋挂着的那段时间不转发 PointerMoved，否则沿途经过的实连线会一路亮起；
        // 候选接收口仍报给树，槽的 preview 位与虚拟连线的阶段由几何命中回答。
        if (tree.VirtualLink.IsVisible)
        {
            tree.StandardSetPreviewReceiver(SlotHitTestEx.HitTest(tree, world.X, world.Y));
            return;
        }

        RoutePointer(state, host, e.GetPosition(host), world, e.OriginalSource as DependencyObject,
            PointerRouteKind.Moved, e.KeyboardModifiers);
    }

    private static void PanMoved(FrameworkElement host, SurfaceState state, MouseEventArgs e)
    {
        if (state.ScrollViewer is not { } viewer || state.Tree is not { } tree)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            state.IsPanning = false;
            ClearPanPrefetch(state);
            host.ReleaseMouseCapture();
            return;
        }

        var current = e.GetPosition(host);
        var desiredHorizontal = state.PanStartHorizontal + (state.PanStart.X - current.X);
        var desiredVertical = state.PanStartVertical + (state.PanStart.Y - current.Y);

        // 越界延伸的规范做法（与其余六家同一策略）：按轴长的一个离散增量长大，而不是每越界一帧长一个像素。
        var newHorizontal = WorkflowSurfaceMath.ClampScrollOffset(
            desiredHorizontal, viewer.ScrollableWidth, tree.Layout, horizontal: true,
            extendRatio: WorkflowSurfaceMath.DefaultPanExtendRatio);
        var newVertical = WorkflowSurfaceMath.ClampScrollOffset(
            desiredVertical, viewer.ScrollableHeight, tree.Layout, horizontal: false,
            extendRatio: WorkflowSurfaceMath.DefaultPanExtendRatio);

        if (newHorizontal != desiredHorizontal || newVertical != desiredVertical)
        {
            UpdateCanvasSize(state);
            ApplyLayout(state);
            viewer.UpdateLayout();
            newHorizontal = Math.Min(newHorizontal, viewer.ScrollableWidth);
            newVertical = Math.Min(newVertical, viewer.ScrollableHeight);

            // 平移越界延展改变了 ActualOffset；节点已按新变换布局，槽锚点必须重测，
            // 否则之后建立的连线会偏一个延展量，甚至在可见集里也不画。
            if (state.Canvas is not null)
            {
                foreach (var child in state.Canvas.Children)
                {
                    if (child is FrameworkElement view && view.DataContext is INodeComponent)
                    {
                        WorkflowSlotLayoutBehavior.SyncNow(view);
                    }
                }
            }

            SyncVirtualLink(state);
        }

        var appliedHorizontal = WorkflowSurfaceMath.ClampValue(newHorizontal, 0d, viewer.ScrollableWidth);
        var appliedVertical = WorkflowSurfaceMath.ClampValue(newVertical, 0d, viewer.ScrollableHeight);
        viewer.ScrollToHorizontalOffset(appliedHorizontal);
        viewer.ScrollToVerticalOffset(appliedVertical);

        state.PanStart = current;
        state.PanStartHorizontal = appliedHorizontal;
        state.PanStartVertical = appliedVertical;

        tree.PrepareVirtualizePanPrefetch(
            appliedHorizontal, appliedVertical, viewer.ViewportWidth, viewer.ViewportHeight);
        UpdateViewport(state, appliedHorizontal, appliedVertical);
        UpdateOverlays(state);
        e.Handled = true;
    }

    private static void OnMouseUp(object? sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement host || !States.TryGetValue(host, out var state))
        {
            return;
        }

        if (state.Tree is not null)
        {
            RoutePointer(state, host, e.GetPosition(host), WorldPoint(state, e), e.OriginalSource as DependencyObject,
                PointerRouteKind.Released, e.KeyboardModifiers, e.ChangedButton);
        }

        if (state.IsPanning)
        {
            state.IsPanning = false;
            ClearPanPrefetch(state);
            host.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }

        // 松手后橡皮筋还挂着 —— 兜底把它收掉，但这**只在松手没落到端口上时**才做：
        // 宿主的处理器在预览相，排在槽自己那个预览处理器**之前**，若不加这一道，就会在槽有机会完成
        // 连接之前先把虚拟连线收掉（实测：所有连线都连不成）。
        // 落在端口上的那三次出口（连成 / 松回自己 / 落在接不了的口）由槽自己收尾。
        if (e.ChangedButton == PlatformInput.MouseButton.Left
            && state.Tree is { } tree
            && tree.VirtualLink.IsVisible
            && (e.OriginalSource is not DependencyObject source || !IsSlotVisual(source)))
        {
            // 落手不在端口视觉上时，用与预览同一套几何命中找接收端；这样落在端口旁的标签上也能连成。
            var world = WorldPoint(state, e);
            state.LastPointerWorld = world;
            state.HasPointerWorld = true;
            var receiver = WorkflowInput.For(tree).ConnectionSender is not null
                ? SlotHitTestEx.HitTest(tree, world.X, world.Y)
                : null;

            if (receiver is not null && tree.ReceiveConnectionCommand.CanExecute(receiver))
            {
                tree.ReceiveConnectionCommand.Execute(receiver);
            }
            else if (tree.ResetVirtualLinkCommand.CanExecute(null))
            {
                tree.ResetVirtualLinkCommand.Execute(null);
            }

            e.Handled = true;
        }
    }

    private static void OnLostMouseCapture(object? sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement host && States.TryGetValue(host, out var state))
        {
            var wasPanning = state.IsPanning;
            state.IsPanning = false;
            if (wasPanning)
            {
                ClearPanPrefetch(state);
            }
            if (state.Tree is { } tree && tree.VirtualLink.IsVisible
                && tree.ResetVirtualLinkCommand.CanExecute(null))
            {
                tree.ResetVirtualLinkCommand.Execute(null);
            }
        }

    }

    private static void ClearPanPrefetch(SurfaceState state)
    {
        if (state.Tree is not { } tree)
        {
            return;
        }

        var viewport = tree.GetHelper().Viewport;
        if (!viewport.IsEmpty)
        {
            tree.ClearVirtualizePrefetch(viewport);
        }
    }

    private static void OnMouseLeave(object? sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement host && States.TryGetValue(host, out var state) && state.Tree is { } tree)
        {
            // 指针离开表面时，连接手势不可能在这里完成；不收起橡皮筋就会留下悬空虚线。
            if (tree.VirtualLink.IsVisible && tree.ResetVirtualLinkCommand.CanExecute(null))
            {
                tree.ResetVirtualLinkCommand.Execute(null);
            }

            var exit = state.HasPointerWorld ? state.LastPointerWorld : new Point(0d, 0d);
            state.HasPointerWorld = false;
            JaliumInputMapper.Exited(
                WorkflowInput.For(tree), exit.X, exit.Y, 0, host, null);
        }
    }

    // 滚轮也进输入面（缩放那条路是 Ctrl+滚轮，归 ScrollViewer 的预览相，两者不重叠）。
    // 普通滚轮**整笔归适配器**：平台的滚动容器一次都不许滚，默认竖滚由这里在路由之后补上。
    // 订阅方置 PreventDefault 就是「这一笔不滚」，由他走 Scroller 决定往哪滚 —— 于是七家宿主是同一段代码。
    // 挂在**画布**的冒泡相（见 HookWheel）：位置与目标都还是**滚动之前**的（画布早于 presenter）。
    private static void OnMouseWheel(object? sender, MouseWheelEventArgs e)
    {
        if (sender is not DependencyObject source
            || FindHost(source) is not { } host
            || !States.TryGetValue(host, out var state)
            || state.Input is null)
        {
            return;
        }

        // Ctrl+滚轮归缩放那一支（挂滚动容器的**预览**相，隧道里比本处理器先跑、并已置 Handled）。
        // 本处理器挂着 handledEventsToo，那一笔照样送到这里，所以必须自己让开，否则同一笔被两支各处理一遍。
        if (e.KeyboardModifiers == ModifierKeys.Control)
        {
            return;
        }

        // 内层闸门：指针底下最近的、且不是画布自己那台的 ScrollViewer，若沿这一笔方向还有余量，这一笔归它。
        // 这家**有原生滚动链**（到边不置 Handled、冒泡给外层），所以这里不是「抢」而是「别插手」：
        // 不置 Handled、不路由、不默认滚，让平台那一笔照常落在内层。到边返回 false，这一笔照旧走本类的
        // 路由 → 裁决 → 默认滚 —— 于是「画布接」是本类自己滚的、可被订阅者否决，不是平台链送过来的。
        // 本家 `MouseWheelEventArgs` 只有纵轴 `Delta`（没有 `DeltaX`），所以横轴恒 0。
        if (InnerScrollViewerHasRoom(e.OriginalSource as DependencyObject, state, 0d, e.Delta))
        {
            return;
        }

        // 用户主动滚动优先于缩放提交的陈旧回声：先解除 pin，这一笔按真实位置写回。
        state.ZoomPin = null;
        var wheelWorld = WorldPoint(state, e);
        state.LastPointerWorld = wheelWorld;
        state.HasPointerWorld = true;
        var handle = RoutePointer(state, host, e.GetPosition(host), wheelWorld, e.OriginalSource as DependencyObject,
            PointerRouteKind.Wheel, e.KeyboardModifiers, wheelDelta: e.Delta / 120d);

        // 到这里为止平台一次都没滚过 —— 拦下来，再按裁决决定这一笔的归属。
        e.Handled = true;
        if (!handle.PreventDefault)
        {
            state.Scroller?.ScrollBy(0d, e.Delta / 120d);
        }
    }

    // 内层闸门用：沿可视祖先链找**最近的、且不是画布自己那台的** ScrollViewer，判它沿这一笔方向还有没有余量。
    // 「最近的」即判据：到边就意味着这一笔不归它 —— 不再往外找第二台（画布自己那台之上没有别的滚动容器）。
    // 判据 = 沿方向的绝对余量：向下滚（delta < 0）看 VerticalOffset < ScrollableHeight，向上滚看 VerticalOffset > 0，横轴同理。
    private static bool InnerScrollViewerHasRoom(
        DependencyObject? source, SurfaceState state, double deltaX, double deltaY)
    {
        if (source is null || (deltaX == 0d && deltaY == 0d))
        {
            return false;
        }

        foreach (var candidate in EnumerateSelfAndVisualAncestors(source))
        {
            if (candidate is not ScrollViewer inner || ReferenceEquals(inner, state.ScrollViewer))
            {
                continue;
            }

            var verticalRoom = deltaY < 0d
                ? inner.VerticalOffset < inner.ScrollableHeight
                : inner.VerticalOffset > 0d;
            var horizontalRoom = deltaX < 0d
                ? inner.HorizontalOffset < inner.ScrollableWidth
                : inner.HorizontalOffset > 0d;

            // 这一笔里非零的那几轴都要有余量才算「归它」；单轴滚轮到了边就该由画布接。
            return (deltaY == 0d || verticalRoom) && (deltaX == 0d || horizontalRoom);
        }

        return false;
    }

    // 画布滚动的宿主层：只报告 ScrollViewer 的读数、写偏移、让布局认下长大的范围。
    // 换算/夹取/居中/越界撑大都在 SurfaceScrollerCore，本类不再保留一份。
    private sealed class JaliumSurfaceScrollHost : ISurfaceScrollHost
    {
        private readonly SurfaceState state;

        public JaliumSurfaceScrollHost(SurfaceState state) => this.state = state;

        public CanvasLayout? Layout => state.Tree?.Layout;

        public double ViewportWidth => state.ScrollViewer?.ViewportWidth ?? 0d;

        public double ViewportHeight => state.ScrollViewer?.ViewportHeight ?? 0d;

        public double HorizontalOffset => state.ScrollViewer?.HorizontalOffset ?? 0d;

        public double VerticalOffset => state.ScrollViewer?.VerticalOffset ?? 0d;

        public double HorizontalMaximum => state.ScrollViewer?.ScrollableWidth ?? 0d;

        public double VerticalMaximum => state.ScrollViewer?.ScrollableHeight ?? 0d;

        // 本类的滚轮事件已归一成一格 = 1（见 OnMouseWheel），一格滚 48 与 Jalium 原生一致。
        public SurfaceWheelProfile WheelProfile => SurfaceWheelProfile.FromPixels(1d, 48d);

        public void ApplyOffset(double? horizontalOffset, double? verticalOffset)
        {
            if (state.ScrollViewer is not { } viewer) return;

            // 只写传进来的那几轴：零增量的另一轴不许被夹回范围。
            if (horizontalOffset is { } x) viewer.ScrollToHorizontalOffset(x);
            if (verticalOffset is { } y) viewer.ScrollToVerticalOffset(y);
        }

        public void ExpandCanvas()
        {
            // extent 是懒的：重算 + UpdateLayout 让 ScrollViewer 认下新范围，Core 随后重读上限。
            UpdateCanvasSize(state);
            ApplyLayout(state);
            state.Canvas?.UpdateLayout();
            state.ScrollViewer?.UpdateLayout();
            state.Host.UpdateLayout();

            // 负向延展改变了 ActualOffset（共享 CanvasTransform）。节点视图已按新变换布局，
            // 但槽锚点仍是在旧变换下量的；扩展后立刻重测，否则连线会永久偏一个延展量。
            if (state.Canvas is null)
            {
                return;
            }

            foreach (var child in state.Canvas.Children)
            {
                if (child is FrameworkElement view && view.DataContext is INodeComponent)
                {
                    WorkflowSlotLayoutBehavior.SyncNow(view);
                }
            }

            SyncVirtualLink(state);
        }
    }

    // 视口恢复的宿主层：延迟到 Loaded 相、检查仍然挂着、把恢复结果写进 ScrollViewer。
    private sealed class JaliumViewportRestoreHost : ISurfaceViewportRestoreHost
    {
        private readonly FrameworkElement host;
        private readonly SurfaceState state;

        public JaliumViewportRestoreHost(FrameworkElement host, SurfaceState state)
        {
            this.host = host;
            this.state = state;
        }

        public bool IsRestoreEnabled => host.GetValue(IsEnabledProperty) is true && state.ScrollViewer is not null;

        public double HorizontalMaximum => state.ScrollViewer?.ScrollableWidth ?? 0d;

        public double VerticalMaximum => state.ScrollViewer?.ScrollableHeight ?? 0d;

        public void ApplyOffset(double horizontalOffset, double verticalOffset)
        {
            if (state.ScrollViewer is not { } viewer) return;

            viewer.ScrollToHorizontalOffset(horizontalOffset);
            viewer.ScrollToVerticalOffset(verticalOffset);
        }

        public void DeferRestore(Action restore)
            => host.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(restore));
    }

    private static void OnKeyDown(object? sender, PlatformInput.KeyEventArgs e)
    {
        if (sender is not FrameworkElement host || !States.TryGetValue(host, out var state) || state.Input is not { } input)
        {
            return;
        }

        // 键也过输入路由。target 用路由**已经在维护**的那个指针目标，不再要求「指针停在一条线上」：
        // Ctrl+Z 是树级的键，指针在空白画布上时链的尽头仍是树。
        JaliumInputMapper.KeyDown(
            input, e.Key, (int)e.Key, false, e.KeyboardModifiers, host, input.PointerTarget);

        // 只吞本层自己那一手管的键。先前只在指针下有连线时才转发、且无条件吞 Delete，方向键与翻页键因此
        // 进不来；其余六家也只吞 Delete，与它们同形。
        if (e.Key == Key.Delete)
        {
            e.Handled = true;
        }
    }

    private static void OnKeyUp(object? sender, PlatformInput.KeyEventArgs e)
    {
        if (sender is not FrameworkElement host || !States.TryGetValue(host, out var state) || state.Input is not { } input)
        {
            return;
        }

        JaliumInputMapper.KeyUp(
            input, e.Key, (int)e.Key, false, e.KeyboardModifiers, host, input.PointerTarget);
    }

    // 四种指针动作只差构造哪个 args；句柄、位置与目标的取法相同。用枚举而不是 Func<...>：每个事件
    // 捕获宿主与平台事件对象的闭包是这条路径上最大的一笔托管分配。
    private enum PointerRouteKind
    {
        Moved,
        Pressed,
        Released,
        Wheel,
    }

    // ── 路由寿命契约 ──────────────────────────────────────────────────────
    // 指针事件由输入映射器从 Core 的池租用（Rent*），句柄与位置都随实例走：
    //   1. 租到的实例只在本次同步 Route 期间有效；Route 在 finally 里把它还回池，下一次同种 Rent 会改写
    //      位置、清零句柄否决位。订阅者要在路由之后留存，必须 Snapshot()（或 Position.Clone()）。
    //   2. 句柄的标志在 **Rent 时** 清零、归还时不清，所以本类可以像其余六家一样在 Route 返回后立刻读
    //      args.Handle 的裁决；但不要把这个句柄存进跨事件的字段。
    //   3. 回车/退出等 Core 在路由里合成的 entered/exited 已经各自 Snapshot 位置，可以安全留存。
    // 这条契约在 Jalium 的输入面上成立：订阅者（含本类 OnLinkPointerPressed）都在回调内同步读完，
    // 没有任何一处把 e.Position / e.Handle 存进字段。
    // 两个系各取一次：anchor 是宿主系（菜单定位按宿主坐标算屏幕坐标），world 是画布系。
    // 命中判定在 Core 里拿指针去比 node.Anchor / node.Size（模型系），画布自己带着世界位移，
    // 所以画布系坐标**就是**模型系 —— 不需要再减什么，减了就是那个静默的系统性偏移。
    private static WorkflowEventHandle RoutePointer(
        SurfaceState state,
        FrameworkElement host,
        Point anchorPoint,
        Point worldPoint,
        DependencyObject? hit,
        PointerRouteKind kind,
        ModifierKeys modifiers,
        PlatformInput.MouseButton? button = null,
        double wheelDelta = 0d)
    {
        if (state.Input is not { } input)
        {
            // 表面还没绑树，这一笔不会被路由 —— 返回一个不参与池的句柄，调用方读到的就是「没否决」。
            return new WorkflowEventHandle();
        }

        var target = ResolveTarget(hit, input.Tree, worldPoint.X, worldPoint.Y, input.HitRadius);
        return RouteTo(state, host, anchorPoint, target, kind, modifiers, button, wheelDelta);
    }

    // 已经知道目标是谁的那一处（组件自报家门）走这里，不再由指针位置反推。
    private static WorkflowEventHandle RouteTo(
        SurfaceState state,
        FrameworkElement host,
        Point anchorPoint,
        IWorkflowComponent? target,
        PointerRouteKind kind,
        ModifierKeys modifiers,
        PlatformInput.MouseButton? button,
        double wheelDelta = 0d)
    {
        if (state.Input is not { } input)
        {
            return new WorkflowEventHandle();
        }

        var clickCount = kind == PointerRouteKind.Pressed
            ? state.ClickTracker.Next(anchorPoint.X, anchorPoint.Y, button is { } b ? (int)b : 0)
            : 1;
        var handle = kind switch
        {
            PointerRouteKind.Pressed => JaliumInputMapper.Pressed(
                input, anchorPoint.X, anchorPoint.Y, 0, host, target, button!.Value, clickCount, modifiers),
            PointerRouteKind.Released => JaliumInputMapper.Released(
                input, anchorPoint.X, anchorPoint.Y, 0, host, target, button!.Value, clickCount, modifiers),
            PointerRouteKind.Wheel => JaliumInputMapper.Wheel(
                input, anchorPoint.X, anchorPoint.Y, 0, host, target, wheelDelta, modifiers),
            _ => JaliumInputMapper.Moved(
                input, anchorPoint.X, anchorPoint.Y, 0, host, target, modifiers),
        };

        // 句柄的否决位在 Rent 时清零、归还时不清，所以这里读到的仍是本次裁决。
        // 命中一条线就把键盘焦点收到表面：Delete 才进得来（与其余六家一致）。
        if (input.HoveredLink is not null)
        {
            host.Focus();
        }

        return handle;
    }

    // 指针底下是什么，由适配器回答 —— 节点和插槽也是答案的一部分。只认连线的话，路由的 Target 就永远
    // 只是「连线或空白」，`WorkflowInput.Chain` 里 slot → node → tree 那条链于是永远走不到。
    private static IWorkflowComponent? ResolveTarget(
        DependencyObject? hit, ITreeComponent tree, double x, double y, double radius)
    {
        // 直接走父链，不用 yield：每次移动一个迭代器对象，是这条路径上第二大的固定分配。
        var candidate = hit;
        while (candidate is not null)
        {
            if (candidate is FrameworkElement element)
            {
                switch (element.DataContext)
                {
                    case INodeComponent node:
                        return node;
                    case ISlotComponent slot:
                        return slot;
                }
            }

            candidate = VisualTreeHelper.GetParent(candidate);
        }

        return tree.HitTestVisibleLinks(x, y, radius);
    }

    // 组件（节点卡片 / 插槽）把落在自己身上的按下交回来路由：这家没有一条覆盖到组件的宿主隧道，
    // 组件比按下源更深、在隧道里更晚跑，句柄只能由它们各自取。target 就是组件本身，
    // `WorkflowInput.Chain` 里 slot → node → tree 那条链才走得通。解析不出宿主或树时返回 null，
    // 调用方按「没否决」处理。
    internal static WorkflowEventHandle? RouteComponentPress(
        DependencyObject? control, IWorkflowComponent component, MouseButtonEventArgs e)
    {
        if (control is null)
        {
            return null;
        }

        var host = FindHost(control);
        if (host is null
            || !States.TryGetValue(host, out var state)
            || state.Tree is null
            || state.ScrollViewer is null)
        {
            return null;
        }

        // 这一笔已经由表面在按下源上路由过（谁先跑不一定，所以两边都问一遍）：句柄现成，
        // 再路由一次就是把同一笔按下送给订阅者两遍。
        if (ReferenceEquals(state.RoutedPress, e))
        {
            return state.PressHandle;
        }

        var handle = RouteTo(state, host, e.GetPosition(host), component,
            PointerRouteKind.Pressed, e.KeyboardModifiers, e.ChangedButton);

        // 标记这一笔已路由：表面在按下源上不再重复路由同一个物理按下。
        state.RoutedPress = e;
        state.PressHandle = handle;
        return handle;
    }

    // 画布局部系带 ActualOffset（负向覆盖/缩放扩展会改它），模型系要减掉它 —— 与其余六家同一条换算。
    private static Point WorldPoint(SurfaceState state, MouseEventArgs e)
    {
        if (state.Canvas is null || state.Tree is null)
        {
            return e.GetPosition(state.Host);
        }

        var point = e.GetPosition(state.Canvas);
        var layout = state.Tree.Layout;
        return new Point(
            WorkflowSurfaceMath.ToCanvasLocal(point.X, layout.ActualOffset.Horizontal),
            WorkflowSurfaceMath.ToCanvasLocal(point.Y, layout.ActualOffset.Vertical));
    }

    // 「空白」= 按下的东西是表面自己的部件之一，而不是落在卡片或端口上。
    // 判据与 WPF 同形：先排除节点与端口的视觉，再排除滚动条，最后要求命中链上出现
    // 画布 / 滚动视口 / 指定的按下源 / 网格装饰器之一 —— `PointerPressSourceName` 就是在这里被消费的。
    private static bool IsBlankSurfaceInteraction(DependencyObject source, SurfaceState state)
    {
        // 一条父链一次走完，三个判据各记一个标志：原先 ToArray() + 三次 LINQ 每按一次分配一个数组。
        var onNodeOrSlot = false;
        var onScrollBar = false;
        var onSurfacePart = false;
        var onPresenter = false;

        var candidate = source;
        while (candidate is not null)
        {
            onNodeOrSlot |= IsNodeOrSlotVisual(candidate);
            onScrollBar |= candidate is ScrollBar;
            onSurfacePart |= IsSurfacePart(candidate, state);
            onPresenter |= candidate is ScrollContentPresenter;
            candidate = VisualTreeHelper.GetParent(candidate);
        }

        // 先排除节点与端口的视觉，再排除滚动条（按在滚动条上是要滚，不是要平移画布），
        // 最后要求命中链上出现画布 / 滚动视口 / 指定的按下源 / 网格装饰器之一 ——
        // `PointerPressSourceName` 就是在这里被消费的。
        return !onNodeOrSlot && !onScrollBar && (onSurfacePart || onPresenter);
    }

    private static bool IsSurfacePart(DependencyObject candidate, SurfaceState state)
        => ReferenceEquals(candidate, state.Canvas)
        || ReferenceEquals(candidate, state.ScrollViewer)
        || ReferenceEquals(candidate, state.PointerPressSource)
        || ReferenceEquals(candidate, state.GridDecoratorElement);

    private static bool IsNodeOrSlotVisual(DependencyObject source)
        => source is FrameworkElement { DataContext: INodeComponent or ISlotComponent };

    private static bool IsSlotVisual(DependencyObject source)
        => EnumerateSelfAndVisualAncestors(source)
            .OfType<FrameworkElement>()
            .Any(x => x.DataContext is ISlotComponent);

    // 落在可编辑控件里的按下，焦点归那个控件 —— 表面不该把它抢走，否则 Ctrl+Z 撤的是画布而不是文字。
    private static bool IsInsideEditable(DependencyObject? source)
    {
        if (source is null)
        {
            return false;
        }

        foreach (var element in EnumerateSelfAndVisualAncestors(source))
        {
            if (element is TextBox)
            {
                return true;
            }
        }

        return false;
    }

    // 右键菜单归表面：右键落在表面上，而弹出要根视觉坐标、模型给的是画布坐标 —— 只有表面同时知道这两件事。
    // 条目由宿主在资源里声明（LinkMenuKey），库只负责订阅、定位、弹出与开合上报。
    private static void OnLinkPointerPressed(SurfaceState state, WfInput.PointerPressedEventArgs e)
    {
        if (e.Button != WfInput.MouseButton.Right || e.Target is not ILinkComponent link)
        {
            return;
        }

        // 链上更靠前的一级（连线自己）可以否决这次按下 —— 它说不给菜单，这里就不给。
        if (e.Handle.PreventDefault || state.LinkMenu?.IsOpen == true)
        {
            return;
        }

        var host = state.Host;
        var menuKey = GetLinkMenuKey(host);
        if (string.IsNullOrWhiteSpace(menuKey) || host.FindResource(menuKey!) is not ContextMenu menu)
        {
            return;
        }

        state.LinkMenu = menu;
        state.MenuLink = link;

        // 菜单的 DataContext 就是这条连线 —— 条目据此绑定命令（`Command="{Binding DeleteCommand}"`）。
        // 菜单不在视觉树里，继承不到宿主的 DataContext，所以必须在这里显式给。
        menu.DataContext = link;

        // 资源里的菜单是同一个实例，处理器只挂一次：每次右键都 += 会让它按右键次数增长。
        if (!ReferenceEquals(state.MenuHandlerMenu, menu))
        {
            DetachMenuHandler(state);
            state.MenuHandlerMenu = menu;
            state.MenuClosedHandler = (_, _) => OnLinkMenuClosed(state, menu);
            menu.Closed += state.MenuClosedHandler;
        }

        // 菜单一开指针就飞到弹层上：先挂起指针跟踪，那之后的移动不会清掉这次选中的线。
        if (state.Input is { } opening)
        {
            opening.IsSuspended = true;
        }

        menu.Open(ToMenuPosition(host, e.Position));
    }

    // 收起即放开挂起：宿主自己记这一笔账，输入路由只管照做。
    private static void OnLinkMenuClosed(SurfaceState state, ContextMenu menu)
    {
        if (state.Input is { } input)
        {
            input.IsSuspended = false;
        }

        if (ReferenceEquals(state.LinkMenu, menu))
        {
            state.LinkMenu = null;
        }

        state.MenuLink = null;
    }

    // 解订菜单上的 Closed 处理器；换菜单与表面 Detach 都走这里。
    private static void DetachMenuHandler(SurfaceState state)
    {
        if (state.MenuHandlerMenu is { } menu && state.MenuClosedHandler is { } handler)
        {
            menu.Closed -= handler;
        }

        state.MenuHandlerMenu = null;
        state.MenuClosedHandler = null;
    }

    private static void OnLinkRemoved(SurfaceState state, ILinkComponent link)
    {
        // 树报的是离场的那条线，本家只认自己这份菜单指着的那条。
        if (ReferenceEquals(state.MenuLink, link))
        {
            state.LinkMenu?.Close();
        }
    }

    // 报给输入面的位置是表面坐标，换成屏幕坐标、再回到根视觉坐标 —— 菜单最终由平台的 Popup 换算成屏幕位置。
    private static Point ToMenuPosition(FrameworkElement host, Anchor position)
    {
        var screen = host.PointToScreen(new Point(position.Horizontal, position.Vertical));
        return VisualTreeHelper.GetRoot(host) is Visual root ? root.PointFromScreen(screen) : screen;
    }

    private static IEnumerable<DependencyObject> EnumerateSelfAndVisualAncestors(DependencyObject source)
    {
        var current = source;
        while (current is not null)
        {
            yield return current;
            current = VisualTreeHelper.GetParent(current);
        }
    }
}
