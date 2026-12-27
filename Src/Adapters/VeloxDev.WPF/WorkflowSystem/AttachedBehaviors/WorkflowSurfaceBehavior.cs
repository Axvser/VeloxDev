using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PlatformInput = System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;
using Wf = VeloxDev.WorkflowSystem;
using WfInput = VeloxDev.WorkflowSystem.Input;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors
{
public sealed class WorkflowSurfaceBehavior : DependencyObject
{
    private static readonly MouseButtonEventHandler MouseUpHandler = OnMouseUp;

    private sealed class SurfaceState
    {
        public bool IsPanning { get; set; }
        public Point PanStart { get; set; }
        public Vector PanStartOffset { get; set; }

        // 部件解析与订阅配对都在 Core 的注册表里：同引用不重订，换件先退旧再进新，Detach 时逐条释放。
        public SurfacePartRegistry Parts { get; } = new();
        public List<IDisposable> PartBindings { get; } = [];

        public ScrollViewer? ScrollViewer => Parts.Get<ScrollViewer>(WorkflowSurfacePart.ScrollViewer);
        public Canvas? Canvas => Parts.Get<Canvas>(WorkflowSurfacePart.Canvas);
        public FrameworkElement? GridDecorator => Parts.Get<FrameworkElement>(WorkflowSurfacePart.GridDecorator);
        public FrameworkElement? MinimapOverlay => Parts.Get<FrameworkElement>(WorkflowSurfacePart.MinimapOverlay);
        public FrameworkElement? PointerPressSource => Parts.Get<FrameworkElement>(WorkflowSurfacePart.PointerPressSource);

        // 宿主本身：悬停焦点在连线可视对象不可聚焦时的落点（模板/Trimmed 的连线视图就是这种）。
        public UserControl? Host { get; set; }

        // 当前持有键盘焦点的连线可视对象（悬停焦点）。只在换了对象时才 Focus，避免每帧重复取焦点。
        public IInputElement? HoverFocus { get; set; }

        // 连线右键菜单：菜单由模板声明（条目归用户，见 LinkMenuKeyProperty），订阅、定位、弹出、挂起都在这里。
        public ContextMenu? LinkMenu { get; set; }
        public ILinkComponent? MenuLink { get; set; }

        // 这棵树的输入路由：菜单开着时由它挂起指针跟踪，接线的那两个订阅也从它来。
        public WorkflowInput? Input { get; set; }

        // 挂在输入路由上的画布滚动口。本类拥有它、宿主拿它去滚；换树时连同 Input 一起换新。
        public IWorkflowSurfaceScroller? Scroller { get; set; }

        // 刚刚那一次按下建出来的句柄。路由在本类里、比节点与插槽的处理器更早（隧道相），所以句柄
        // 现成 —— 组件行为读它就知道订阅者有没有否决这一笔。每次按下都会重写，不会拿到上一笔的。
        public WorkflowEventHandle? PressHandle { get; set; }
        public EventHandler<WfInput.PointerPressedEventArgs>? MenuPressed { get; set; }
        public EventHandler<ILinkComponent>? MenuLinkRemoved { get; set; }
        public EventHandler<INodeComponent>? NodeRemoved { get; set; }
        public RoutedEventHandler? MenuOpened { get; set; }
        public RoutedEventHandler? MenuClosed { get; set; }

        // 视口恢复状态机：捕获、排队、只恢复一次都在 Core，本类只提供延迟与落点。
        public SurfaceViewportRestoreCore? Restore { get; set; }

        // Refresh 每步都跑：部件名没变就不重新 FindName；任一名没解析到就留 false，下一步重试。
        public bool PartsResolved { get; set; }
        public string? ScrollViewerNameSnapshot { get; set; }
        public string? CanvasNameSnapshot { get; set; }
        public string? GridDecoratorNameSnapshot { get; set; }
        public string? MinimapOverlayNameSnapshot { get; set; }
        public string? PointerPressSourceNameSnapshot { get; set; }

        // 菜单资源按键缓存：键没变且上一次已找到，就不必每步再查资源字典。
        public string? MenuKey { get; set; }
        public bool MenuResolved { get; set; }

        // 接线过的树：同一棵树不重算 WorkflowInput.For，也不重订阅。
        public ITreeComponent? InputTree { get; set; }

        // 视口恢复的宿主与后置动作只建一次；没有待恢复位置时连它们都不建。
        public ISurfaceViewportRestoreHost? RestoreHost { get; set; }
        public SurfaceViewportRestoreHostProxy RestoreProxy { get; } = new();
        public WorkflowSurfaceComposition? Surface { get; set; }
        public Action? RestoreAfter { get; set; }

        // 画布变换只保留一个，改 X/Y 而不是每步 new；同时记下已写入的偏移，没变就不重驱动绑定。
        public TranslateTransform? CanvasTransform { get; set; }

        // 刻度层由适配器从装饰器视觉树里按约定名找出来托管；找不到模板槽位时退回裁剪兜底。
        public FrameworkElement? RulerOverlay { get; set; }
        public FrameworkElement? ClippedRulerFallback { get; set; }
        public Geometry? SavedRulerClip { get; set; }
        public double AppliedOffsetX { get; set; }
        public double AppliedOffsetY { get; set; }
        public bool HasAppliedTransform { get; set; }

        // ScrollChanged 的每步成本：宿主与状态都现成，且偏移/视口/范围全没变就不整趟刷新。
        public ScrollChangedEventHandler? ScrollHandler { get; set; }
        public bool HasScrollSample { get; set; }
        public double LastScrollX { get; set; }
        public double LastScrollY { get; set; }
        public double LastViewportWidth { get; set; }
        public double LastViewportHeight { get; set; }
        public double LastExtentWidth { get; set; }
        public double LastExtentHeight { get; set; }
    }

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(WorkflowSurfaceBehavior),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static readonly DependencyProperty ScrollViewerNameProperty = DependencyProperty.RegisterAttached(
        "ScrollViewerName",
        typeof(string),
        typeof(WorkflowSurfaceBehavior),
        new PropertyMetadata(null));

    public static readonly DependencyProperty CanvasNameProperty = DependencyProperty.RegisterAttached(
        "CanvasName",
        typeof(string),
        typeof(WorkflowSurfaceBehavior),
        new PropertyMetadata(null));

    public static readonly DependencyProperty GridDecoratorNameProperty = DependencyProperty.RegisterAttached(
        "GridDecoratorName",
        typeof(string),
        typeof(WorkflowSurfaceBehavior),
        new PropertyMetadata(null));

    public static readonly DependencyProperty PointerPressSourceNameProperty = DependencyProperty.RegisterAttached(
        "PointerPressSourceName",
        typeof(string),
        typeof(WorkflowSurfaceBehavior),
        new PropertyMetadata(null));

    public static readonly DependencyProperty MinimapOverlayNameProperty = DependencyProperty.RegisterAttached(
        "MinimapOverlayName",
        typeof(string),
        typeof(WorkflowSurfaceBehavior),
        new PropertyMetadata(null));

    public static readonly DependencyProperty ZoomEnabledProperty = DependencyProperty.RegisterAttached(
        "ZoomEnabled",
        typeof(bool),
        typeof(WorkflowSurfaceBehavior),
        new PropertyMetadata(false, OnZoomEnabledChanged));

    /// <summary>
    /// Resource key of the context menu a right press on a link opens. The entries are the user's — declare a
    /// <see cref="ContextMenu"/> resource under that key, put its items in it, and name the key here; the surface
    /// resolves which link, positions the menu, opens it, and suspends the tree's <see cref="WorkflowInput"/> while it is open.
    /// <para>
    /// A key rather than the menu itself: this property sits on the surface's own root element, and a
    /// <c>{StaticResource}</c> there would be resolved before the very resource dictionary that defines it.
    /// </para>
    /// </summary>
    public static readonly DependencyProperty LinkMenuKeyProperty = DependencyProperty.RegisterAttached(
        "LinkMenuKey",
        typeof(string),
        typeof(WorkflowSurfaceBehavior),
        new PropertyMetadata(null));

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State",
        typeof(SurfaceState),
        typeof(WorkflowSurfaceBehavior),
        new PropertyMetadata(null));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    public static string? GetScrollViewerName(DependencyObject element) => (string?)element.GetValue(ScrollViewerNameProperty);
    public static void SetScrollViewerName(DependencyObject element, string? value) => element.SetValue(ScrollViewerNameProperty, value);

    public static string? GetCanvasName(DependencyObject element) => (string?)element.GetValue(CanvasNameProperty);
    public static void SetCanvasName(DependencyObject element, string? value) => element.SetValue(CanvasNameProperty, value);

    public static string? GetGridDecoratorName(DependencyObject element) => (string?)element.GetValue(GridDecoratorNameProperty);
    public static void SetGridDecoratorName(DependencyObject element, string? value) => element.SetValue(GridDecoratorNameProperty, value);

    public static string? GetPointerPressSourceName(DependencyObject element) => (string?)element.GetValue(PointerPressSourceNameProperty);
    public static void SetPointerPressSourceName(DependencyObject element, string? value) => element.SetValue(PointerPressSourceNameProperty, value);

    public static string? GetMinimapOverlayName(DependencyObject element) => (string?)element.GetValue(MinimapOverlayNameProperty);
    public static void SetMinimapOverlayName(DependencyObject element, string? value) => element.SetValue(MinimapOverlayNameProperty, value);

    public static bool GetZoomEnabled(DependencyObject element) => (bool)element.GetValue(ZoomEnabledProperty);
    public static void SetZoomEnabled(DependencyObject element, bool value) => element.SetValue(ZoomEnabledProperty, value);

    public static string? GetLinkMenuKey(DependencyObject element) => (string?)element.GetValue(LinkMenuKeyProperty);
    public static void SetLinkMenuKey(DependencyObject element, string? value) => element.SetValue(LinkMenuKeyProperty, value);

    public static void Refresh(UserControl host)
    {
        if (!GetIsEnabled(host))
        {
            return;
        }

        var state = (SurfaceState?)host.GetValue(StateProperty) ?? new SurfaceState();
        host.SetValue(StateProperty, state);
        // Refresh 可能先于 Attach 跑；把宿主补进状态，延迟恢复与变换复用才有落点。
        state.Host ??= host;
        ResolveNamedControls(host, state);
        EnsureRulerOverlayHosted(state);
        WireLinkMenu(host, state);
        CaptureViewportRestore(host, state);
        // 随后的 UpdateVisibleRegion 会推同一份网格/小地图读数，这里不重复推一遍。
        ApplyLayout(host, state, pushSurfaceMetrics: false);
        UpdateVisibleRegion(host, state);
        QueueViewportRestore(host, state);
    }

    // 连线右键菜单：**条目由模板声明**（资源键挂在 LinkMenuKeyProperty 上），**接线在这里** —— 订输入面、
    // 定位、弹出、挂起指针跟踪，模板因此没有一行交互代码。菜单指着的那条线离树时树会报 LinkRemoved，这里收自己那份。
    private static void WireLinkMenu(UserControl host, SurfaceState state)
    {
        // 资源在 attach 之后才一定就绪（第一次 Refresh 可能早于 Resources 解析完）：键没变且已经找到才跳过，
        // 上一次没找到（或没配键）就继续每步重查，直到资源就绪。
        var key = GetLinkMenuKey(host);
        ContextMenu? menu;
        if (string.IsNullOrWhiteSpace(key))
        {
            menu = null;
        }
        else if (state.MenuResolved && string.Equals(key, state.MenuKey) && state.LinkMenu is not null)
        {
            menu = state.LinkMenu;
        }
        else
        {
            menu = host.TryFindResource(key) as ContextMenu;
            state.MenuKey = key;
            state.MenuResolved = menu is not null;
        }

        if (!ReferenceEquals(menu, state.LinkMenu))
        {
            if (state.LinkMenu is not null)
            {
                if (state.MenuOpened is not null) state.LinkMenu.Opened -= state.MenuOpened;
                if (state.MenuClosed is not null) state.LinkMenu.Closed -= state.MenuClosed;
            }

            state.LinkMenu = menu;
            state.MenuOpened = null;
            state.MenuClosed = null;
            if (menu is not null)
            {
                // 开合由表面自己记账：菜单开着的那段时间，输入路由不再改指针目标。
                state.MenuOpened = (_, _) =>
                {
                    if (state.Input is { } open) open.IsSuspended = true;
                };
                state.MenuClosed = (_, _) =>
                {
                    if (state.Input is { } closed) closed.IsSuspended = false;
                    state.MenuLink = null;
                };
                menu.Opened += state.MenuOpened;
                menu.Closed += state.MenuClosed;
            }
        }

        var tree = host.DataContext as ITreeComponent;

        // 同一棵树上且仍接着线：滚动等每步刷新不必再查路由，也不必重订。
        if (state.Input is not null && ReferenceEquals(tree, state.InputTree))
        {
            return;
        }

        var input = tree is null ? null : WorkflowInput.For(tree);
        if (ReferenceEquals(input, state.Input))
        {
            state.InputTree = tree;
            return;
        }

        if (state.Input is not null)
        {
            UnsubscribeMenu(state);
        }

        state.Input = input;
        state.InputTree = tree;
        if (input is null || tree is null)
        {
            return;
        }

        // 画布滚动归适配器（见 OnLinkPointerWheel）：订阅方被拦下之后从这里滚，不必知道这家用的是 ScrollViewer。
        // 换算、夹取、越界撑大与居中都在 Core，本类只把 ScrollViewer 的读数与写入包成宿主。
        var scroller = new SurfaceScrollerCore(new WpfSurfaceScrollHost(state));
        state.Scroller = scroller;
        state.Surface = new WorkflowSurfaceComposition(
            scroller,
            scroller,
            new DelegateSurfaceMetricsSource(() => ReadMetrics(tree, state)),
            state.RestoreProxy);
        input.Scroller = state.Surface;
        input.Navigator = state.Surface;
        input.ScrollHost = scroller.Host;
        input.EnableEscapePreset();

        state.MenuPressed = (_, e) => ShowLinkMenu(host, state, e);
        state.MenuLinkRemoved = (_, link) =>
        {
            // 「菜单不能比它指着的那条线活得久」：Delete、Undo、Agent 改树都走这条路。
            if (ReferenceEquals(state.MenuLink, link) && state.LinkMenu is { } open) open.IsOpen = false;
            RestoreFocusAfterRemoval(host, link);
        };
        state.NodeRemoved = (_, node) => RestoreFocusAfterRemoval(host, node);
        ((WfInput.IInputEvents)tree.GetHelper()).Input.PointerPressed += state.MenuPressed;
        tree.GetHelper().LinkRemoved += state.MenuLinkRemoved;
        tree.GetHelper().NodeRemoved += state.NodeRemoved;
    }

    private static void UnwireLinkMenu(SurfaceState state)
    {
        if (state.LinkMenu is not null)
        {
            if (state.MenuOpened is not null) state.LinkMenu.Opened -= state.MenuOpened;
            if (state.MenuClosed is not null) state.LinkMenu.Closed -= state.MenuClosed;
            state.LinkMenu = null;
        }

        state.MenuOpened = null;
        state.MenuClosed = null;

        UnsubscribeMenu(state);
    }

    private static void UnsubscribeMenu(SurfaceState state)
    {
        if (state.Input is { } input)
        {
            var helper = input.Tree.GetHelper();
            if (state.MenuPressed is not null && helper is WfInput.IInputEvents events)
            {
                events.Input.PointerPressed -= state.MenuPressed;
            }

            if (state.MenuLinkRemoved is not null) helper.LinkRemoved -= state.MenuLinkRemoved;
            if (state.NodeRemoved is not null) helper.NodeRemoved -= state.NodeRemoved;
        }

        // 只在还挂着自己那一个时才摘：同一棵树上两个表面时，摘别人的会把对方的滚动口一起清掉。
        if (state.Input is { } released && ReferenceEquals(released.Scroller, state.Surface))
        {
            released.Scroller = null;
            released.Navigator = null;
            released.ScrollHost = null;
        }

        state.Scroller = null;
        state.Input = null;
        // 同时放掉接线过的树：离开可视树的表面不该继续强引用树模型。
        state.InputTree = null;
        state.MenuPressed = null;
        state.MenuLinkRemoved = null;
        state.NodeRemoved = null;
        state.MenuLink = null;
    }

    // 右键落在表面上，而弹出要屏幕坐标；只有表面同时知道画布与屏幕两件事，所以菜单由表面弹。
    private static void ShowLinkMenu(UserControl host, SurfaceState state, WfInput.PointerPressedEventArgs e)
    {
        // 只有右键、且落在连线上才弹：空白画布没有可操作的对象。
        if (e.Button != WfInput.MouseButton.Right) return;
        if (e.Target is not ILinkComponent link) return;
        if (state.LinkMenu is null || state.Canvas is null) return;
        if (host.DataContext is not ITreeComponent tree) return;

        // 链上更靠前的一级（连线自己）可以否决这次按下 —— 它说不给菜单，这里就不给。
        if (e.Handle.PreventDefault) return;

        state.MenuLink = link;

        // 菜单的 DataContext 就是这条连线，条目据此绑定命令。
        state.LinkMenu.DataContext = link;

        // 画布局部 → 设备坐标：先加 ActualOffset 得到滚动坐标，再由画布换到屏幕；
        // AbsolutePoint 用 DIP，所以最后按 DPI 折回去。
        var scroll = WorkflowSurfaceMath.ToScroll(e.Position.Horizontal, e.Position.Vertical, tree.Layout);
        var device = state.Canvas.PointToScreen(new Point(scroll.Horizontal, scroll.Vertical));
        // netframework4.6.1 没有 VisualTreeHelper.GetDpi，退回呈现源的设备变换，两者给的是同一个缩放。
#if NETFRAMEWORK
        var toDevice = PresentationSource.FromVisual(state.Canvas)?.CompositionTarget?.TransformToDevice;
        var scaleX = toDevice?.M11 ?? 1d;
        var scaleY = toDevice?.M22 ?? 1d;
#else
        var dpi = VisualTreeHelper.GetDpi(state.Canvas);
        var scaleX = dpi.DpiScaleX;
        var scaleY = dpi.DpiScaleY;
#endif

        state.LinkMenu.PlacementTarget = host;
        state.LinkMenu.Placement = PlacementMode.AbsolutePoint;
        state.LinkMenu.HorizontalOffset = device.X / scaleX;
        state.LinkMenu.VerticalOffset = device.Y / scaleY;
        state.LinkMenu.IsOpen = true;
    }

    // 树刚挂上来且不是上一棵：把它存档里的视口位置排进待恢复（世界 → 滚动）。
    // 必须在 UpdateVisibleRegion 之前 —— 那一步会拿控件当前（还没滚过去的）位置覆盖 ViewportOffset。
    private static void CaptureViewportRestore(UserControl host, SurfaceState state)
    {
        if (host.DataContext is not ITreeComponent viewModel) return;
        state.Restore?.Capture(viewModel);
    }

    // 布局稳定后再滚：DataContext 变化这一刻控件往往还没排版，Extent 还是 0，直接滚会被夹没。
    // 控件也还没解析出来时就保留待恢复标记 —— 下一次 Refresh 会再排一次。
    // 绝大多数 Refresh（每次滚动）没有待恢复位置：先在 HasPendingRestore 上挡住，别为无用的 Schedule 建宿主与闭包。
    private static void QueueViewportRestore(UserControl host, SurfaceState state)
    {
        if (state.Restore is null || !state.Restore.HasPendingRestore)
        {
            return;
        }

        state.RestoreHost ??= new WpfViewportRestoreHost(host, state);
        state.RestoreProxy.Target = state.RestoreHost;
        state.RestoreAfter ??= () => UpdateVisibleRegion(host, state);
        state.Restore.Schedule(state.RestoreHost, state.RestoreAfter);
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UserControl control)
        {
            return;
        }

        if (Equals(e.NewValue, true))
        {
            Attach(control);
            return;
        }

        Detach(control);
    }

    private static void Attach(UserControl control)
    {
        Detach(control);

        var state = new SurfaceState { Host = control, Restore = new SurfaceViewportRestoreCore() };
        control.SetValue(StateProperty, state);

        // 宿主必须能拿焦点，悬停焦点才有落点、Delete 才有路由。`UserControl` 的 `Focusable` 默认是
        // **false**，所以这里由适配器自己打开 —— 不能指望模板/宿主去设（生成出来的工程不会）。
        control.Focusable = true;
        control.Loaded += OnLoaded;
        control.Unloaded += OnUnloaded;
        control.DataContextChanged += OnDataContextChanged;
        control.PreviewMouseMove += OnPreviewMouseMove;
        control.PreviewMouseDown += OnLinkPointerPressed;
        control.MouseUp += OnLinkPointerReleased;
        control.MouseEnter += OnLinkPointerEntered;
        control.MouseLeave += OnLinkPointerExited;
        // 普通滚轮走宿主的**预览**相：`ScrollViewer` 是宿主的下代，冒泡相上它先吃掉并标记 handled，
        // 挂冒泡的处理器在能滚的时候一次都不会执行（实测：两格滚轮零到达）。
        control.PreviewMouseWheel += OnLinkPointerWheel;
        control.KeyDown += OnLinkKeyDown;
        control.KeyUp += OnLinkKeyUp;
        control.AddHandler(UIElement.MouseUpEvent, MouseUpHandler, true);
        ResolveNamedControls(control, state);
        Refresh(control);
    }

    private static void Detach(UserControl control)
    {
        control.Loaded -= OnLoaded;
        control.Unloaded -= OnUnloaded;
        control.DataContextChanged -= OnDataContextChanged;
        control.PreviewMouseMove -= OnPreviewMouseMove;
        control.PreviewMouseDown -= OnLinkPointerPressed;
        control.MouseUp -= OnLinkPointerReleased;
        control.MouseEnter -= OnLinkPointerEntered;
        control.MouseLeave -= OnLinkPointerExited;
        control.PreviewMouseWheel -= OnLinkPointerWheel;
        control.KeyDown -= OnLinkKeyDown;
        control.KeyUp -= OnLinkKeyUp;
        control.RemoveHandler(UIElement.MouseUpEvent, MouseUpHandler);

        if (control.GetValue(StateProperty) is SurfaceState state)
        {
            ReleaseParts(state);
            UnwireLinkMenu(state);
        }

        control.ClearValue(StateProperty);
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is UserControl control)
        {
            // 重新挂回可视树时部件可能已被模板重建：强制重新解析一次。
            if (control.GetValue(StateProperty) is SurfaceState state)
            {
                state.PartsResolved = false;
            }

            Refresh(control);
        }
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is UserControl control && control.GetValue(StateProperty) is SurfaceState state)
        {
            var wasPanning = state.IsPanning;
            state.IsPanning = false;
            if (wasPanning)
            {
                ClearPanPrefetch(control.DataContext as ITreeComponent);
            }
            // 树 VM 活得比表面久：离树就摘掉挂在树 helper 上、捕获了 host 的菜单订阅；Loaded 时 Refresh 会重新接上。
            UnsubscribeMenu(state);
        }
    }

    private static void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is UserControl control)
        {
            // 换树可能带来新的部件实例：强制重新解析一次。
            if (control.GetValue(StateProperty) is SurfaceState state)
            {
                state.PartsResolved = false;
            }

            Refresh(control);
        }
    }

    private static void ResolveNamedControls(UserControl control, SurfaceState state)
    {
        // 状态可能由 Refresh 自己新建（先于 Attach）：绑定没建过就先补上，否则部件会被登记但没人订阅。
        if (state.PartBindings.Count == 0)
        {
            BindParts(control, state);
        }

        var scrollName = GetScrollViewerName(control);
        var canvasName = GetCanvasName(control);
        var gridName = GetGridDecoratorName(control);
        var minimapName = GetMinimapOverlayName(control);
        var pressName = GetPointerPressSourceName(control);

        // 名字全没变、且上一趟把配置里的每个名字都解析到过：滚动这类每步刷新不必再 FindName。
        if (state.PartsResolved
            && string.Equals(scrollName, state.ScrollViewerNameSnapshot, StringComparison.Ordinal)
            && string.Equals(canvasName, state.CanvasNameSnapshot, StringComparison.Ordinal)
            && string.Equals(gridName, state.GridDecoratorNameSnapshot, StringComparison.Ordinal)
            && string.Equals(minimapName, state.MinimapOverlayNameSnapshot, StringComparison.Ordinal)
            && string.Equals(pressName, state.PointerPressSourceNameSnapshot, StringComparison.Ordinal))
        {
            return;
        }

        state.Parts.Set(WorkflowSurfacePart.ScrollViewer, ResolveNamed<ScrollViewer>(control, scrollName));
        state.Parts.Set(WorkflowSurfacePart.Canvas, ResolveNamed<Canvas>(control, canvasName));
        state.Parts.Set(WorkflowSurfacePart.GridDecorator, ResolveNamed<FrameworkElement>(control, gridName));
        state.Parts.Set(WorkflowSurfacePart.MinimapOverlay, ResolveNamed<FrameworkElement>(control, minimapName));
        state.Parts.Set(WorkflowSurfacePart.PointerPressSource, ResolveNamed<FrameworkElement>(control, pressName));

        state.ScrollViewerNameSnapshot = scrollName;
        state.CanvasNameSnapshot = canvasName;
        state.GridDecoratorNameSnapshot = gridName;
        state.MinimapOverlayNameSnapshot = minimapName;
        state.PointerPressSourceNameSnapshot = pressName;

        // 配置了名字却没解析到（模板还没应用）：保持 false，下一次 Refresh 再解析。
        state.PartsResolved =
            (string.IsNullOrWhiteSpace(scrollName) || state.ScrollViewer is not null)
            && (string.IsNullOrWhiteSpace(canvasName) || state.Canvas is not null)
            && (string.IsNullOrWhiteSpace(gridName) || state.GridDecorator is not null)
            && (string.IsNullOrWhiteSpace(minimapName) || state.MinimapOverlay is not null)
            && (string.IsNullOrWhiteSpace(pressName) || state.PointerPressSource is not null);
    }

    // 订阅随部件走：绑定负责「先退旧、再进新」，并把每个部件持有的处理器收在一条订阅里。
    private static void BindParts(UserControl host, SurfaceState state)
    {
        var parts = state.Parts;

        // 处理器挂在状态上：每步滚动时宿主与状态都现成，不必沿可视树重新找一遍。
        var scrollHandler = state.ScrollHandler ??= (_, e) => OnScrollChanged(host, state, e);

        state.PartBindings.Add(new SurfacePartBinding<ScrollViewer>(
            parts,
            WorkflowSurfacePart.ScrollViewer,
            viewer =>
            {
                viewer.ScrollChanged += scrollHandler;
                if (GetZoomEnabled(host))
                    HookZoom(state, viewer);
            },
            viewer =>
            {
                UnhookZoom(state, viewer);
                viewer.ScrollChanged -= scrollHandler;
            }));

        state.PartBindings.Add(new SurfacePartBinding<FrameworkElement>(
            parts,
            WorkflowSurfacePart.PointerPressSource,
            source =>
            {
                source.PreviewMouseDown += OnPointerPressed;
                source.PreviewMouseLeftButtonUp += OnSurfaceMouseLeftButtonUp;
            },
            source =>
            {
                source.PreviewMouseDown -= OnPointerPressed;
                source.PreviewMouseLeftButtonUp -= OnSurfaceMouseLeftButtonUp;
            }));
    }

    private static void ReleaseParts(SurfaceState state)
    {
        // 先释放绑定（各自退订当前部件），再清空注册表：Clear 时已经没人订阅，不会重复退订。
        foreach (var binding in state.PartBindings)
            binding.Dispose();

        state.PartBindings.Clear();
        state.Parts.Clear();
    }

    private static T? ResolveNamed<T>(UserControl control, string? name) where T : class
        => string.IsNullOrWhiteSpace(name) ? null : control.FindName(name!) as T;

    private static void OnZoomEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UserControl control
            || control.GetValue(StateProperty) is not SurfaceState state
            || state.ScrollViewer is not { } viewer)
        {
            return;
        }

        if (Equals(e.NewValue, true))
        {
            HookZoom(state, viewer);
        }
        else
        {
            UnhookZoom(state, viewer);
        }
    }

    private static void HookZoom(SurfaceState state, ScrollViewer viewer)
        => viewer.PreviewMouseWheel += OnZoomPreviewMouseWheel;

    private static void UnhookZoom(SurfaceState state, ScrollViewer viewer)
        => viewer.PreviewMouseWheel -= OnZoomPreviewMouseWheel;

    private static void OnZoomPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not DependencyObject source)
        {
            return;
        }

        var host = EnumerateVisualAncestors(source).OfType<UserControl>().FirstOrDefault(GetIsEnabled);
        if (host is null || host.DataContext is not ITreeComponent viewModel)
        {
            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.Control)
        {
            return;
        }

        // Ctrl+滚轮也进路由，订阅者才有机会说「这一次别缩放」。不会造成二次路由：非 Ctrl 的滚轮走
        // OnLinkPointerWheel 那一条，两支笔各走各的。
        if (host.GetValue(StateProperty) is SurfaceState zoomState
            && source is FrameworkElement zoomSource)
        {
            WorkflowEventHandle zoomHandle = RoutePointer(zoomState, viewModel,
                e.GetPosition(zoomState.Canvas ?? zoomSource), zoomSource, e.OriginalSource as DependencyObject,
                PointerRouteKind.Wheel, wheelDelta: e.Delta);

            if (zoomHandle.PreventDefault)
            {
                return;
            }
        }

        // 滚轮向上（增量为正）放大：Scale 是折叠因子，放大要除以 1/1.1。
        var factor = e.Delta > 0 ? 1 / 1.1 : 1.1;
        var next = Math.Max(0.1, Math.Min(10, viewModel.Layout.Scale.Horizontal * factor));
        var layout = viewModel.Layout;

        if (layout.ZoomCenter == ZoomCenter.ViewportCenter
            && host.GetValue(StateProperty) is SurfaceState state
            && state.ScrollViewer is { } sv)
        {
            // 捕获视口中心下方的世界点，绕它折叠节点，再滚动让该点不动：缩放时视口中心附近的节点保持可见。
            // 缩放不动画布几何（ActualOffset == NegativeOffset，固定）——只动滚动，画布位置因此永不抖动。
            var (wx, wy) = WorkflowSurfaceMath.WorldAtViewportCenter(
                sv.HorizontalOffset, sv.VerticalOffset, sv.ViewportWidth, sv.ViewportHeight, layout);
            layout.CollapsePivot = new Anchor(wx, wy, 0);
            layout.Scale = new Scale(next, next);

            // 深度放大把负向内容折叠越过固定画布平移（ActualOffset == NegativeOffset）；必须在 ApplyLayout 采纳新偏移前扩大覆盖。
            // 下面的 PivotCenterScroll 会读到长大的偏移，多出的覆盖被滚动目标吸收、枢轴保持居中 —— 无需手动增量。只有正向内容时无事发生。
            WorkflowSurfaceMath.EnsureNegativeCover(viewModel);

            // 让 ScrollViewer 在读取最大值前采纳（可能自动延伸的）范围。比例低于 1 的放大让画布长大、缩小可能让它变小；夹取必须看到落定的范围，否则枢轴偏离中心、下一格又重捕漂移。
            ApplyLayout(host, state);
            state.Canvas?.UpdateLayout();
            sv.UpdateLayout();
            host.UpdateLayout();

            var (tx, ty) = WorkflowSurfaceMath.PivotCenterScroll(wx, wy, layout, sv.ViewportWidth, sv.ViewportHeight);
            var maxH = GetHorizontalScrollMaximum(sv);
            var maxV = GetVerticalScrollMaximum(sv);

            // 越界扩展画布（与拖过边界同一机制），让枢轴总能到达；单纯夹取会把枢轴推离中心并逐格漂移。
            var newX = WorkflowSurfaceMath.ClampScrollOffset(tx, maxH, layout, horizontal: true);
            var newY = WorkflowSurfaceMath.ClampScrollOffset(ty, maxV, layout, horizontal: false);
            if (Math.Abs(newX - tx) > double.Epsilon || Math.Abs(newY - ty) > double.Epsilon)
            {
                // 扩展改变了范围；重应用并重读最大值，tx/ty 才落在其内。
                ApplyLayout(host, state);
                state.Canvas?.UpdateLayout();
                sv.UpdateLayout();
                host.UpdateLayout();
                maxH = GetHorizontalScrollMaximum(sv);
                maxV = GetVerticalScrollMaximum(sv);
            }

            sv.ScrollToHorizontalOffset(WorkflowSurfaceMath.ClampValue(tx, 0, maxH));
            sv.ScrollToVerticalOffset(WorkflowSurfaceMath.ClampValue(ty, 0, maxV));
        }
        else
        {
            layout.Scale = new Scale(next, next);
            // 世界原点缩放：只有重应用布局时画布平移才变，所以覆盖长大后把新偏移走视口居中分支同样的布局趟推出去（trimmed 示例是视口居中，此路径通常休眠）。
            if (WorkflowSurfaceMath.EnsureNegativeCover(viewModel)
                && host.GetValue(StateProperty) is SurfaceState fallbackState
                && fallbackState.Canvas is { } fallbackCanvas
                && fallbackState.ScrollViewer is { } fallbackViewer)
            {
                ApplyLayout(host, fallbackState);
                fallbackCanvas.UpdateLayout();
                fallbackViewer.UpdateLayout();
                host.UpdateLayout();
            }
        }
        e.Handled = true;
    }

    private static void OnPointerPressed(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement source)
        {
            return;
        }

        var host = EnumerateVisualAncestors(source).OfType<UserControl>().FirstOrDefault(GetIsEnabled);
        if (host is null || host.GetValue(StateProperty) is not SurfaceState state || state.ScrollViewer is null)
        {
            return;
        }

        if (IsMinimapSource(state, e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (e.ChangedButton != PlatformInput.MouseButton.Left)
        {
            return;
        }

        // 只有点击落在空白背景（非节点/插槽/连线或其它交互元素）时才起画布平移。
        if (e.OriginalSource is not DependencyObject originalSource
            || !IsSurfaceBlankInteraction(originalSource, state))
        {
            return;
        }

        // 订阅者在这一笔上说要走自己的路，框架那一手就让开。路由在本类里、比这里更早跑完（隧道相），
        // 句柄已经在了 —— 先前建完就丢，于是这条写进文档的契约在平移上不成立。
        if (state.PressHandle?.PreventDefault == true)
        {
            return;
        }

        state.IsPanning = true;
        state.PanStart = e.GetPosition(host);
        state.PanStartOffset = new Vector(state.ScrollViewer.HorizontalOffset, state.ScrollViewer.VerticalOffset);
        Mouse.Capture(source);
        e.Handled = true;
    }

    private static void OnSurfaceMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement source)
        {
            return;
        }

        var host = EnumerateVisualAncestors(source).OfType<UserControl>().FirstOrDefault(GetIsEnabled);
        if (host is null || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        if (IsMinimapSource(state, e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (host.DataContext is not ITreeComponent viewModel || !viewModel.VirtualLink.IsVisible)
        {
            return;
        }

        if (e.OriginalSource is not DependencyObject originalSource)
        {
            return;
        }

        if (!IsSurfaceBlankInteraction(originalSource, state))
        {
            return;
        }

        viewModel.ResetVirtualLinkCommand.Execute(null);
        e.Handled = true;
    }

    private static void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        OnCanvasPanMoved(host, state, e);
        if (state.IsPanning)
        {
            return;
        }

        if (IsMinimapSourceWhileIdle(state, e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (host.DataContext is not ITreeComponent viewModel || state.Canvas is null)
        {
            return;
        }

        var point = e.GetPosition(state.Canvas);
        var layout = viewModel.Layout;
        var localX = WorkflowSurfaceMath.ToCanvasLocal(point.X, layout.ActualOffset.Horizontal);
        var localY = WorkflowSurfaceMath.ToCanvasLocal(point.Y, layout.ActualOffset.Vertical);
        if (viewModel.GetHelper() is WfInput.ITreePointerTarget pointerTarget)
        {
            pointerTarget.SetPointerPosition(localX, localY);
        }
        else
        {
            viewModel.SetPointerCommand.Execute(new Anchor(localX, localY, 0));
        }

        // 拉线时指针下正挂着橡皮筋，那段时间不转发，否则沿途实连线会一路亮起；
        // 但候选接收口仍要报给树 —— 拖动经过哪些口由几何命中回答，Slot 的 preview 位和虚拟连线的阶段都靠它。
        if (viewModel.VirtualLink.IsVisible)
        {
            viewModel.StandardSetPreviewReceiver(SlotHitTestEx.HitTest(viewModel, localX, localY));
            return;
        }

        RoutePointer(state, viewModel, point, host, e.OriginalSource as DependencyObject, PointerRouteKind.Moved);
    }

    // 悬停到连线上的指针消息：进入与移动走同一条翻译 —— 输入面只看点在哪，不看事件叫什么。
    private static void OnLinkPointerEntered(object sender, MouseEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        if (state.Canvas is null
            || host.DataContext is not ITreeComponent viewModel
            || viewModel.VirtualLink.IsVisible
            || IsMinimapSource(state, e.OriginalSource as DependencyObject))
        {
            return;
        }

        RoutePointer(state, viewModel, e.GetPosition(state.Canvas), host, e.OriginalSource as DependencyObject,
            PointerRouteKind.Entered);
    }

    // 指针离开整块输入面：指针目标跟着走。菜单弹出引起的那一次离开由输入面按 IsSuspended 认出并忽略。
    private static void OnLinkPointerExited(object sender, MouseEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        if (host.DataContext is not ITreeComponent viewModel)
        {
            return;
        }

        var input = WorkflowInput.For(viewModel);
        // 离开事件不带位置（合成 entered/exited 才需要）；租借实例由 Route 在同步返回时归还。
        WpfInputMapper.Exited(input, host);
        FocusHoveredLink(input, state);
    }

    // 按下哪条线由这里判（对着发布出去的曲线），输入面只负责把这次按下发给那一条与其祖先，不置 Handled ——
    // 平移与端口拖线仍要照常收到这次按下。
    private static void OnLinkPointerPressed(object sender, MouseButtonEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        if (state.Canvas is null
            || host.DataContext is not ITreeComponent viewModel)
        {
            return;
        }

        if (!WpfInputMapper.IsSupportedButton(e.ChangedButton)
            || IsMinimapSource(state, e.OriginalSource as DependencyObject))
        {
            return;
        }

        var pressHandle = RoutePointer(state, viewModel, e.GetPosition(state.Canvas), host, e.OriginalSource as DependencyObject,
            PointerRouteKind.Pressed, e.ChangedButton, e.ClickCount);

        // 池化句柄归池、下一次按下会被清位；这个字段要读到同一笔的冒泡阶段（以及其它行为的 GetPressHandle），
        // 所以留一份脱池副本。每次按下一次，不在移动路径上。
        state.PressHandle = new WorkflowEventHandle
        {
            PreventDefault = pressHandle.PreventDefault,
            StopPropagation = pressHandle.StopPropagation,
        };

        // 键要有人接：焦点得落在表面自己身上，Ctrl+Z 才有路由 —— 先前只在**悬停到连线**时收焦点，
        // 点一下空白画布是收不到的，键于是静默不来。卡片里的可编辑控件除外：在那里按 Ctrl+Z 撤的该是文字。
        if (!IsInsideEditable(e.OriginalSource as DependencyObject))
        {
            host.Focus();
        }
    }

    // 落在可编辑控件里的按下，焦点归那个控件 —— 表面不该把它抢走。
    private static bool IsInsideEditable(DependencyObject? source)
    {
        if (source is null) return false;

        foreach (var element in SelfThenAncestors(source))
        {
            if (element is TextBoxBase) return true;
        }

        return false;
    }

    private static void OnLinkPointerReleased(object sender, MouseButtonEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        if (state.Canvas is null
            || host.DataContext is not ITreeComponent viewModel)
        {
            return;
        }

        if (!WpfInputMapper.IsSupportedButton(e.ChangedButton)
            || IsMinimapSourceWhileIdle(state, e.OriginalSource as DependencyObject))
        {
            return;
        }

        RoutePointer(state, viewModel, e.GetPosition(state.Canvas), host, e.OriginalSource as DependencyObject,
            PointerRouteKind.Released, e.ChangedButton, e.ClickCount);
    }

    // 滚轮也进输入面（缩放那条路是 Ctrl+滚轮，归 ScrollViewer 的预览事件，两者不重叠）。
    // 普通滚轮**整笔归适配器**：平台的滚动容器一次都不许滚，默认竖滚由这里在路由之后补上。
    // 订阅方置 PreventDefault 就是「这一笔不滚」，由他走 Scroller 决定往哪滚 —— 于是七家宿主是同一段代码。
    // 挂宿主的预览相（它是 ScrollViewer 的祖先），所以位置与目标都还是**滚动之前**的。
    private static void OnLinkPointerWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        if (state.Canvas is null
            || host.DataContext is not ITreeComponent viewModel
            || Keyboard.Modifiers == ModifierKeys.Control)
        {
            return;
        }

        // 轮子只在画布自己那块区域里归本类。宿主常把侧栏与画布装在同一个 UserControl 里；侧栏列表滚到边后，
        // 事件照样会冒到这里 —— 没有这道门，列表一到上下限就会带着画布一起滚。
        if (!IsWithinScrollViewer(e.OriginalSource as DependencyObject, state.ScrollViewer))
        {
            return;
        }

        // 内层闸门：指针底下最近的、且不是画布自己那台的 ScrollViewer，若沿这一笔方向还有余量，这一笔归它。
        // 本家实测内层 ScrollViewer 恒置 Handled 且从不链式外传（见 memory/modules/WorkflowSystem/adapters/wpf.md §3.6），
        // 所以这里不是「抢」而是「别插手」：不置 Handled、不路由、不默认滚，让它自己那一笔照常落地。
        // 它已经到边时返回 false，这笔于是照旧走本类的路由 → 裁决 → 默认滚（画布接）。
        if (InnerScrollViewerHasRoom(e.OriginalSource as DependencyObject, state, 0d, e.Delta))
        {
            return;
        }

        var handle = RoutePointer(state, viewModel, e.GetPosition(state.Canvas), host, e.OriginalSource as DependencyObject,
            PointerRouteKind.Wheel, wheelDelta: e.Delta);

        // 到这里为止平台一次都没滚过 —— 拦下来，再按裁决决定这一笔的归属。
        e.Handled = true;
        if (!handle.PreventDefault)
        {
            state.Scroller?.ScrollBy(0d, e.Delta);
        }
    }

    // ScrollViewer 的宿主层：只报告当前读数、写偏移、让布局认下长大的范围。
    // 换算/夹取/居中都在 SurfaceScrollerCore，本类不再保留一份。
    private sealed class WpfSurfaceScrollHost : ISurfaceScrollHost
    {
        private readonly SurfaceState state;

        public WpfSurfaceScrollHost(SurfaceState state) => this.state = state;

        public CanvasLayout? Layout => (state.Host?.DataContext as ITreeComponent)?.Layout;

        public double ViewportWidth => state.ScrollViewer?.ViewportWidth ?? 0d;

        public double ViewportHeight => state.ScrollViewer?.ViewportHeight ?? 0d;

        public double HorizontalOffset => state.ScrollViewer?.HorizontalOffset ?? 0d;

        public double VerticalOffset => state.ScrollViewer?.VerticalOffset ?? 0d;

        public double HorizontalMaximum
            => state.ScrollViewer is { } viewer ? GetHorizontalScrollMaximum(viewer) : 0d;

        public double VerticalMaximum
            => state.ScrollViewer is { } viewer ? GetVerticalScrollMaximum(viewer) : 0d;

        // WheelScrollLines 为 -1 是「按页滚」，与 WPF 自己的解释一致；正数则一格 48 = 3 行 × 16。
        public SurfaceWheelProfile WheelProfile => SurfaceWheelProfile.FromLines(
            SurfaceScrollerCore.DefaultWheelDelta,
            SystemParameters.WheelScrollLines,
            SurfaceScrollerCore.DefaultLineHeight);

        public void ApplyOffset(double? horizontalOffset, double? verticalOffset)
        {
            if (state.ScrollViewer is not { } viewer) return;

            // 只写传进来的那几轴：零增量的另一轴不许被夹回范围。
            if (horizontalOffset is { } x) viewer.ScrollToHorizontalOffset(x);
            if (verticalOffset is { } y) viewer.ScrollToVerticalOffset(y);
        }

        public void ExpandCanvas()
        {
            if (state.Host is not { } host) return;

            // extent 是懒的：ApplyLayout + 三连 UpdateLayout 让 ScrollViewer 认下新范围，Core 随后重读上限。
            ApplyLayout(host, state);
            state.Canvas?.UpdateLayout();
            state.ScrollViewer?.UpdateLayout();
            host.UpdateLayout();
        }
    }

    // 视口恢复的宿主层：延迟到 Loaded 相、检查仍然挂着、把恢复结果写进 ScrollViewer。
    private sealed class WpfViewportRestoreHost : ISurfaceViewportRestoreHost
    {
        private readonly UserControl host;
        private readonly SurfaceState state;

        public WpfViewportRestoreHost(UserControl host, SurfaceState state)
        {
            this.host = host;
            this.state = state;
        }

        public bool IsRestoreEnabled => GetIsEnabled(host) && state.ScrollViewer is not null;

        public double HorizontalMaximum
            => state.ScrollViewer is { } viewer ? GetHorizontalScrollMaximum(viewer) : 0d;

        public double VerticalMaximum
            => state.ScrollViewer is { } viewer ? GetVerticalScrollMaximum(viewer) : 0d;

        public void ApplyOffset(double horizontalOffset, double verticalOffset)
        {
            if (state.ScrollViewer is not { } viewer) return;

            viewer.ScrollToHorizontalOffset(horizontalOffset);
            viewer.ScrollToVerticalOffset(verticalOffset);
        }

        public void DeferRestore(Action restore)
            => host.Dispatcher.BeginInvoke(() => restore(), DispatcherPriority.Loaded);
    }

    // 指针进来时统一在这里翻译：Anchor 带上来源视图所在图层当 Z，被指到的那条线由 Core 那条共享的曲线命中判出来 ——
    // 表面一个人画完所有线、没有「每线的可视对象」，所以命中只能对着发布出去的曲线做。
    private static WorkflowEventHandle RoutePointer(
        SurfaceState state, ITreeComponent tree, Point point, FrameworkElement source, DependencyObject? hit,
        PointerRouteKind kind, PlatformInput.MouseButton? button = null, int clickCount = 0, double wheelDelta = 0d)
    {
        // 位置按数值算，不建 Anchor：租借的实参自带一只池化 Anchor，Reset 会就地写回。
        var horizontal = WorkflowSurfaceMath.ToCanvasLocal(point.X, tree.Layout.ActualOffset.Horizontal);
        var vertical = WorkflowSurfaceMath.ToCanvasLocal(point.Y, tree.Layout.ActualOffset.Vertical);
        var layer = Panel.GetZIndex(source);
        var input = WorkflowInput.For(tree);
        var target = ResolveTarget(hit, tree, horizontal, vertical, input.HitRadius);

        var handle = kind switch
        {
            PointerRouteKind.Moved => WpfInputMapper.Moved(input, horizontal, vertical, layer, source, target),
            PointerRouteKind.Entered => WpfInputMapper.Entered(input, horizontal, vertical, layer, source, target),
            PointerRouteKind.Pressed => WpfInputMapper.Pressed(input, horizontal, vertical, layer, source, target, button!.Value, clickCount),
            PointerRouteKind.Released => WpfInputMapper.Released(input, horizontal, vertical, layer, source, target, button!.Value, clickCount),
            _ => WpfInputMapper.Wheel(input, horizontal, vertical, layer, source, target, wheelDelta),
        };

        FocusHoveredLink(input, state);
        return handle;
    }

    private enum PointerRouteKind
    {
        Moved,
        Entered,
        Pressed,
        Released,
        Wheel,
    }

    // 内层闸门用：沿可视祖先链找**最近的、且不是画布自己那台的** ScrollViewer，判它沿这一笔方向还有没有余量。
    // 「最近的」即判据：它到边就意味着这一笔不归它（本家不链式外传），于是返回 false 交给画布 —— 不再往外找第二台。
    // 判据 = 沿方向的绝对余量：向下滚（delta < 0）看 VerticalOffset < ScrollableHeight，向上滚看 VerticalOffset > 0，横轴同理。
    private static bool InnerScrollViewerHasRoom(
        DependencyObject? source, SurfaceState state, double deltaX, double deltaY)
    {
        if (source is null || (deltaX == 0d && deltaY == 0d))
        {
            return false;
        }

        foreach (var candidate in SelfThenAncestors(source))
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

    // 指针底下是什么，由适配器回答 —— 节点和插槽也是答案的一部分。只认连线的话，路由的 Target 就永远
    // 只是「连线或空白」，`WorkflowInput.Chain` 里 slot → node → tree 那条链于是永远走不到。
    // 自身在前，再沿可视祖先往外走。不用 Enumerable.Prepend：本工程多档 TFM，它不都在。
    private static IEnumerable<DependencyObject> SelfThenAncestors(DependencyObject element)
    {
        yield return element;

        foreach (DependencyObject ancestor in EnumerateVisualAncestors(element))
        {
            yield return ancestor;
        }
    }

    private static bool IsMinimapSourceWhileIdle(SurfaceState state, DependencyObject? source)
        => IsMinimapSource(state, source)
           && (state.Host?.DataContext is not ITreeComponent tree
               || !WorkflowInput.For(tree).IsPointerGestureActive);

    private static bool IsMinimapSource(SurfaceState state, DependencyObject? source)
    {
        if (source is null || state.MinimapOverlay is not { } minimap) return false;
        foreach (var candidate in SelfThenAncestors(source))
            if (ReferenceEquals(candidate, minimap)) return true;
        return false;
    }

    private static IWorkflowComponent? ResolveTarget(
        DependencyObject? hit, ITreeComponent tree, double x, double y, double radius)
    {
        if (hit is not null)
        {
            // 含自身：指针可能正好落在节点或插槽视图本身上，那一层不能跳过。
            foreach (DependencyObject candidate in SelfThenAncestors(hit))
            {
                switch (candidate)
                {
                    case FrameworkElement { DataContext: INodeComponent node }:
                        return node;
                    case FrameworkElement { DataContext: ISlotComponent slot }:
                        return slot;
                }
            }
        }

        return tree.HitTestVisibleLinks(x, y, radius);
    }

    // 组件行为用它读这一笔按下的句柄：路由在本类里、比它们更早，句柄只能由这里交出。
    internal static WorkflowEventHandle? GetPressHandle(DependencyObject? descendant)
    {
        if (descendant is null) return null;

        var host = EnumerateVisualAncestors(descendant).OfType<UserControl>().FirstOrDefault(GetIsEnabled);
        return host is null ? null : host.GetValue(StateProperty) is SurfaceState state ? state.PressHandle : null;
    }

    // 悬停把键盘焦点交给能接住它的东西：Delete 才能沿焦点所在子树冒泡到宿主的键路由。
    // 优先交给画出那条线的控件；它不可聚焦时（**模板与 Trimmed 的连线视图默认就是**）退回宿主本身 ——
    // 否则「悬停 + Delete」在生成出来的工程里根本没有路由，而且不报错。
    // 节点卡里的输入框自己处理 Delete 时事件已被标记、冒泡到宿主前就被吃掉，编辑文本不受影响。
    // 被删对象可能正持有键盘焦点（悬停聚焦的连线、节点卡里的控件）；先收回表面，
    // 否则焦点掉到 Window/空处，Delete/Ctrl+Z 等表面键要再点一下画布才路由得到。
    private static void RestoreFocusAfterRemoval(UserControl host, IWorkflowComponent removed)
    {
        if (Keyboard.FocusedElement is not DependencyObject focused) return;
        for (var current = focused; current is not null; current = ParentOf(current))
        {
            if (current is FrameworkElement { DataContext: var data } && ReferenceEquals(data, removed))
            {
                host.Focus();
                return;
            }
        }
    }

    private static DependencyObject? ParentOf(DependencyObject element)
        => element is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(element)
            : LogicalTreeHelper.GetParent(element);

    private static void FocusHoveredLink(WorkflowInput input, SurfaceState state)
    {
        var hovered = input.HoveredLink?.HitTarget()?.Visual as UIElement;
        IInputElement? target = hovered is null
            ? null
            : hovered is { Focusable: true } ? hovered : state.Host;

        if (ReferenceEquals(state.HoverFocus, target))
        {
            return;
        }

        state.HoverFocus = target;
        target?.Focus();
    }

    // Delete 走冒泡而不是隧穿：聚焦的输入框先吃掉它改自己的光标时必须让它赢。
    // 键没有坐标，目标取路由已经在跟踪的那个指针目标 —— 指针不在表面上时它是 null，链的尽头仍是树。
    private static void OnLinkKeyDown(object sender, PlatformInput.KeyEventArgs e)
    {
        if (sender is not UserControl host
            || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        if (host.DataContext is not ITreeComponent viewModel)
        {
            return;
        }

        var input = WorkflowInput.For(viewModel);

        // target 用路由**已经在维护**的那个指针目标，不再要求「指针停在一条线上」：Ctrl+Z 是树级的键，
        // 指针在空白画布上时链的尽头仍是树（占位/拖拽预览那类旧 sender 也不参与判定）。
        WpfInputMapper.KeyDown(input, e.Key, (int)e.Key, e.IsRepeat, host, input.PointerTarget);

        // 只吞本层自己那一手管的键。先前无条件吞，于是指针停在一条线上时方向键、翻页键、空格全被吃掉，
        // 画布那段时间对键盘整段无响应；Avalonia 只有 Delete 走得到这里、Jalium 也只吞 Delete，与它们同形。
        if (e.Key == PlatformInput.Key.Delete)
        {
            e.Handled = true;
        }
    }

    private static void OnLinkKeyUp(object sender, PlatformInput.KeyEventArgs e)
    {
        if (sender is not UserControl host
            || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        if (host.DataContext is not ITreeComponent viewModel)
        {
            return;
        }

        var input = WorkflowInput.For(viewModel);
        WpfInputMapper.KeyUp(input, e.Key, (int)e.Key, e.IsRepeat, host, input.PointerTarget);
    }

    private static void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        if (state.IsPanning)
        {
            state.IsPanning = false;
            ClearPanPrefetch(host.DataContext as ITreeComponent);
            Mouse.Capture(null);
            e.Handled = true;
            return;
        }

        if (e.ChangedButton != PlatformInput.MouseButton.Left)
        {
            return;
        }
    }

    private static void OnScrollChanged(UserControl host, SurfaceState state, ScrollChangedEventArgs e)
    {
        // 偏移、视口、范围全没变就不整趟刷新（ScrollChanged 也会为纯范围变化触发，这几项都要算进样本）。
        if (state.HasScrollSample
            && state.LastScrollX == e.HorizontalOffset
            && state.LastScrollY == e.VerticalOffset
            && state.LastViewportWidth == e.ViewportWidth
            && state.LastViewportHeight == e.ViewportHeight
            && state.LastExtentWidth == e.ExtentWidth
            && state.LastExtentHeight == e.ExtentHeight)
        {
            return;
        }

        state.HasScrollSample = true;
        state.LastScrollX = e.HorizontalOffset;
        state.LastScrollY = e.VerticalOffset;
        state.LastViewportWidth = e.ViewportWidth;
        state.LastViewportHeight = e.ViewportHeight;
        state.LastExtentWidth = e.ExtentWidth;
        state.LastExtentHeight = e.ExtentHeight;

        Refresh(host);
    }

    private static void OnCanvasPanMoved(UserControl host, SurfaceState state, MouseEventArgs e)
    {
        if (!state.IsPanning || state.ScrollViewer is null || host.DataContext is not ITreeComponent viewModel)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            state.IsPanning = false;
            ClearPanPrefetch(viewModel);
            if (Mouse.Captured is not null)
            {
                Mouse.Capture(null);
            }

            return;
        }

        var current = e.GetPosition(host);
        var desiredX = state.PanStartOffset.X + (state.PanStart.X - current.X);
        var desiredY = state.PanStartOffset.Y + (state.PanStart.Y - current.Y);
        var maxH = GetHorizontalScrollMaximum(state.ScrollViewer);
        var maxV = GetVerticalScrollMaximum(state.ScrollViewer);

        // 规范越界夹取：拖过内容边缘时经 Negative/PositiveOffset 扩展画布，再返回夹取后的滚动偏移（WorkflowSurfaceMath.ClampScrollOffset）。
        var newOffsetX = WorkflowSurfaceMath.ClampScrollOffset(
            desiredX, maxH, viewModel.Layout, horizontal: true, extendRatio: WorkflowSurfaceMath.DefaultPanExtendRatio);
        var newOffsetY = WorkflowSurfaceMath.ClampScrollOffset(
            desiredY, maxV, viewModel.Layout, horizontal: false, extendRatio: WorkflowSurfaceMath.DefaultPanExtendRatio);
        var layoutChanged = newOffsetX != desiredX || newOffsetY != desiredY;

        if (layoutChanged)
        {
            ApplyLayout(host, state);
            state.Canvas?.UpdateLayout();
            state.ScrollViewer.UpdateLayout();
            host.UpdateLayout();
            maxH = GetHorizontalScrollMaximum(state.ScrollViewer);
            maxV = GetVerticalScrollMaximum(state.ScrollViewer);
            newOffsetX = Math.Min(newOffsetX, maxH);
            newOffsetY = Math.Min(newOffsetY, maxV);
            state.PanStart = current;
            state.PanStartOffset = new Vector(
                WorkflowSurfaceMath.ClampValue(newOffsetX, 0, maxH),
                WorkflowSurfaceMath.ClampValue(newOffsetY, 0, maxV));
        }

        var appliedOffsetX = WorkflowSurfaceMath.ClampValue(newOffsetX, 0, maxH);
        var appliedOffsetY = WorkflowSurfaceMath.ClampValue(newOffsetY, 0, maxV);

        state.ScrollViewer.ScrollToHorizontalOffset(appliedOffsetX);
        state.ScrollViewer.ScrollToVerticalOffset(appliedOffsetY);
        state.PanStart = current;
        state.PanStartOffset = new Vector(appliedOffsetX, appliedOffsetY);
        viewModel.PrepareVirtualizePanPrefetch(
            appliedOffsetX, appliedOffsetY,
            state.ScrollViewer.ViewportWidth, state.ScrollViewer.ViewportHeight);
        UpdateVisibleRegion(host, state);
        e.Handled = true;
    }

    private static void ClearPanPrefetch(ITreeComponent? viewModel)
    {
        if (viewModel is null)
        {
            return;
        }

        var viewport = viewModel.GetHelper().Viewport;
        if (!viewport.IsEmpty)
        {
            viewModel.ClearVirtualizePrefetch(viewport);
        }
    }

    private static void ApplyLayout(UserControl host, SurfaceState state, bool pushSurfaceMetrics = true)
    {
        if (host.DataContext is not ITreeComponent viewModel || state.Canvas is null)
        {
            return;
        }

        var offset = viewModel.Layout.ActualOffset;
        var transform = state.CanvasTransform;
        if (transform is null)
        {
            // 第一次：建一枚变换并写进宿主的附着属性，节点/连线据此绑定 RenderTransform。
            transform = new TranslateTransform(offset.Horizontal, offset.Vertical);
            state.CanvasTransform = transform;
            state.HasAppliedTransform = true;
            state.AppliedOffsetX = offset.Horizontal;
            state.AppliedOffsetY = offset.Vertical;
            WorkflowCanvasTransformBehavior.Apply(host, transform);
        }
        else if (!state.HasAppliedTransform
            || offset.Horizontal != state.AppliedOffsetX
            || offset.Vertical != state.AppliedOffsetY)
        {
            // 复用同一枚变换、改 X/Y：换一个新 DP 值会让每个节点/连线重新解析一次 RenderTransform 绑定。
            transform.X = offset.Horizontal;
            transform.Y = offset.Vertical;
            state.HasAppliedTransform = true;
            state.AppliedOffsetX = offset.Horizontal;
            state.AppliedOffsetY = offset.Vertical;

            // 值载体可能被别的路径清掉过：确保宿主仍指向这一枚。
            if (!ReferenceEquals(WorkflowCanvasTransformBehavior.GetTransform(host), transform))
            {
                WorkflowCanvasTransformBehavior.Apply(host, transform);
            }
        }

        if (!pushSurfaceMetrics)
        {
            return;
        }

        UpdateGridDecorator(viewModel, state);
        UpdateMinimapOverlay(viewModel, state);
    }

    private static void UpdateVisibleRegion(UserControl host, SurfaceState state)
    {
        if (host.DataContext is not ITreeComponent viewModel || state.ScrollViewer is null)
        {
            return;
        }

        var metrics = ReadMetrics(viewModel, state);
        if (state.GridDecorator is IWorkflowGridDecorator decorator)
        {
            SurfaceMetricsPush.PushGrid(metrics, decorator, viewModel);
        }

        if (state.MinimapOverlay is IWorkflowMinimapOverlay minimap)
        {
            SurfaceMetricsPush.PushMinimap(metrics, minimap, viewModel);
        }

        SurfaceMetricsPush.PushViewport(metrics, viewModel);
    }

    private const string RulerOverlayPartName = "PART_RulerOverlay";

    // 刻度层由适配器按视觉树里的约定名找出，挂进 ScrollViewer 模板根（内容呈现器之后、滚动条之前）；
    // 找不到槽位时裁剪到滚动条以外的视口区域兜底；连约定名都没有时裁剪装饰器本身兜底。
    private static void EnsureRulerOverlayHosted(SurfaceState state)
    {
        var viewer = state.ScrollViewer;
        var decorator = state.GridDecorator;
        var ruler = viewer is not null && decorator is not null ? FindRulerOverlay(decorator) : null;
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

        if (TryHostRulerOverlay(viewer, ruler))
        {
            RestoreRulerClip(state);
            return;
        }

        RestoreRulerOverlay(decorator, ruler);
        ApplyRulerFallbackClip(state, viewer, ruler);
    }

    private static FrameworkElement? FindRulerOverlay(FrameworkElement decorator)
        => FindRulerOverlayIn(decorator);

    private static FrameworkElement? FindRulerOverlayIn(DependencyObject node)
    {
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is ScrollContentPresenter)
            {
                continue;
            }

            if (child is FrameworkElement element
                && (string.Equals(element.Name, RulerOverlayPartName, StringComparison.Ordinal)
                    || string.Equals(element.Tag as string, RulerOverlayPartName, StringComparison.Ordinal)))
            {
                return element;
            }

            if (FindRulerOverlayIn(child) is { } nested)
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

        if (viewer.ActualWidth <= 0 || viewer.ActualHeight <= 0)
        {
            return;
        }

        var width = Math.Max(0, viewer.ActualWidth - GetVisibleScrollBarThickness(viewer, Orientation.Vertical));
        var height = Math.Max(0, viewer.ActualHeight - GetVisibleScrollBarThickness(viewer, Orientation.Horizontal));
        if (width <= 0 || height <= 0)
        {
            return;
        }

        Point origin;
        try
        {
            origin = viewer.TranslatePoint(new Point(0, 0), target);
        }
        catch (InvalidOperationException)
        {
            return;
        }

        target.Clip = new RectangleGeometry(new Rect(origin.X, origin.Y, width, height));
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

    private static double GetVisibleScrollBarThickness(ScrollViewer viewer, Orientation orientation)
    {
        var bar = FindTemplateScrollBar(viewer, viewer, orientation);
        if (bar is not null && bar.Visibility == Visibility.Visible)
        {
            var thickness = orientation == Orientation.Vertical ? bar.ActualWidth : bar.ActualHeight;
            if (thickness > 0)
            {
                return thickness;
            }
        }

        return orientation == Orientation.Vertical
            ? (viewer.ComputedVerticalScrollBarVisibility == Visibility.Visible ? SystemParameters.VerticalScrollBarWidth : 0d)
            : (viewer.ComputedHorizontalScrollBarVisibility == Visibility.Visible ? SystemParameters.HorizontalScrollBarHeight : 0d);
    }

    private static bool TryHostRulerOverlay(ScrollViewer viewer, FrameworkElement ruler)
    {
        var presenter = FindTemplatePresenter(viewer);
        if (presenter is null || VisualTreeHelper.GetParent(presenter) is not Grid panel)
        {
            return false;
        }

        var verticalBar = FindTemplateScrollBar(viewer, viewer, Orientation.Vertical);
        var horizontalBar = FindTemplateScrollBar(viewer, viewer, Orientation.Horizontal);
        if (verticalBar is null || horizontalBar is null)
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

        var existingIndex = ruler.Parent is Panel existingParent && ReferenceEquals(existingParent, panel)
            ? panel.Children.IndexOf(ruler)
            : -1;
        if (existingIndex > presenterIndex && existingIndex < firstBarIndex)
        {
            return true;
        }

        if (ruler.Parent is Panel oldParent)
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
        panel.Children.Insert(Math.Min(Math.Max(firstBarIndex, 0), panel.Children.Count), ruler);
        return true;
    }

    private static void RestoreRulerOverlay(FrameworkElement? decorator, FrameworkElement ruler)
    {
        if (decorator is not Panel panel || ReferenceEquals(ruler.Parent, panel))
        {
            return;
        }

        if (ruler.Parent is Panel oldParent)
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

    private static ScrollBar? FindTemplateScrollBar(DependencyObject root, ScrollViewer owner, Orientation orientation)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollContentPresenter)
            {
                continue;
            }

            if (child is ScrollBar bar
                && ReferenceEquals(bar.TemplatedParent, owner)
                && bar.Orientation == orientation)
            {
                return bar;
            }

            if (FindTemplateScrollBar(child, owner, orientation) is { } nested)
            {
                return nested;
            }
        }

        return null;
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

    private static void UpdateGridDecorator(ITreeComponent viewModel, SurfaceState state)
    {
        if (state.GridDecorator is not IWorkflowGridDecorator decorator || state.ScrollViewer is null)
        {
            return;
        }

        SurfaceMetricsPush.PushGrid(ReadMetrics(viewModel, state), decorator, viewModel);
    }

    private static void UpdateMinimapOverlay(ITreeComponent viewModel, SurfaceState state)
    {
        if (state.MinimapOverlay is not IWorkflowMinimapOverlay minimap || state.ScrollViewer is null)
        {
            return;
        }

        SurfaceMetricsPush.PushMinimap(ReadMetrics(viewModel, state), minimap, viewModel);
    }

    // 平台读数 → Core 的快照。可用右/上/下边缘的减法在 SurfaceMetrics.Create 里，本类只报事实。
    private static SurfaceMetrics ReadMetrics(ITreeComponent viewModel, SurfaceState state)
    {
        var viewer = state.ScrollViewer;
        if (viewer is null)
        {
            return default;
        }

        var overlayWidth = state.MinimapOverlay?.ActualWidth ?? viewer.ActualWidth;
        var overlayHeight = state.MinimapOverlay?.ActualHeight ?? viewer.ActualHeight;
        var verticalBar = viewer.ComputedVerticalScrollBarVisibility == Visibility.Visible
            ? SystemParameters.VerticalScrollBarWidth
            : 0d;
        var horizontalBar = viewer.ComputedHorizontalScrollBarVisibility == Visibility.Visible
            ? SystemParameters.HorizontalScrollBarHeight
            : 0d;
        var rulerBand = state.GridDecorator is IWorkflowGridDecorator decorator ? decorator.RulerBand : 0d;
        var margin = state.MinimapOverlay is IWorkflowMinimapOverlay minimap ? minimap.MinimapMargin : 0d;

        return SurfaceMetrics.Create(
            viewer.HorizontalOffset,
            viewer.VerticalOffset,
            viewModel.Layout.ActualOffset.Horizontal,
            viewModel.Layout.ActualOffset.Vertical,
            viewer.ViewportWidth,
            viewer.ViewportHeight,
            overlayWidth,
            overlayHeight,
            rulerBand,
            verticalBar,
            horizontalBar,
            margin);
    }

    private static double GetHorizontalScrollMaximum(ScrollViewer scrollViewer)
        => WorkflowSurfaceMath.ScrollMax(scrollViewer.ExtentWidth, scrollViewer.ViewportWidth);

    private static double GetVerticalScrollMaximum(ScrollViewer scrollViewer)
        => WorkflowSurfaceMath.ScrollMax(scrollViewer.ExtentHeight, scrollViewer.ViewportHeight);

    private static bool IsSurfaceBlankInteraction(DependencyObject source, SurfaceState state)
    {
        if (IsWorkflowNodeOrSlotVisual(source))
        {
            return false;
        }

        var ancestors = EnumerateVisualAncestors(source).ToArray();
        if (ancestors.Any(IsWorkflowNodeOrSlotVisual))
        {
            return false;
        }

        // 点击 ScrollViewer 的滚动条（Thumb/Track/RepeatButton/ScrollBar）时不起画布平移。
        if (source is System.Windows.Controls.Primitives.ScrollBar
            || ancestors.Any(x => x is System.Windows.Controls.Primitives.ScrollBar))
        {
            return false;
        }

        if (IsWorkflowLinkVisual(source) || ancestors.Any(IsWorkflowLinkVisual))
        {
            return true;
        }

        return source == state.Canvas
            || source == state.ScrollViewer
            || source == state.PointerPressSource
            || source == state.GridDecorator
            || ancestors.Any(x => x == state.Canvas
                || x == state.ScrollViewer
                || x == state.PointerPressSource
                || x == state.GridDecorator
                || x is ScrollContentPresenter);
    }

    private static bool IsWorkflowNodeOrSlotVisual(DependencyObject source)
        => source is FrameworkElement { DataContext: INodeComponent or ISlotComponent };

    private static bool IsWorkflowLinkVisual(DependencyObject source)
        => source is FrameworkElement element
            && (element.DataContext is ILinkComponent
                || string.Equals(element.GetType().Name, "BezierCurveView", StringComparison.Ordinal)
                || string.Equals(element.GetType().Name, "PolylineCurveView", StringComparison.Ordinal));

    private static System.Collections.Generic.IEnumerable<DependencyObject> EnumerateVisualAncestors(DependencyObject source)
    {
        var current = VisualTreeHelper.GetParent(source);
        while (current is not null)
        {
            yield return current;
            current = VisualTreeHelper.GetParent(current);
        }
    }

    // Whether the wheel actually happened over the canvas's own scroll container — the side bar's lists are
    // siblings of it, not descendants, and must keep their wheel to themselves even at their scroll limits.
    private static bool IsWithinScrollViewer(DependencyObject? source, ScrollViewer? viewer)
    {
        if (source is null || viewer is null) return false;
        if (ReferenceEquals(source, viewer)) return true;

        foreach (var ancestor in EnumerateVisualAncestors(source))
        {
            if (ReferenceEquals(ancestor, viewer)) return true;
        }

        return false;
    }
}
}