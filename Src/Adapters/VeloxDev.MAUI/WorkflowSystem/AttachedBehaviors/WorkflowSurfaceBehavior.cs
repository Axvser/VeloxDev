using System.ComponentModel;
using PlatformInput = Microsoft.Maui.Controls;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;
using Wf = VeloxDev.WorkflowSystem;
using WfInput = VeloxDev.WorkflowSystem.Input;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

public sealed class WorkflowSurfaceBehavior
{
    private sealed class SurfaceState
    {
        public ContentView? Host { get; set; }

        // MAUI 的指针事件不带点击次数；由画布局部坐标与按钮合成双击计数。
        public WorkflowClickTracker ClickTracker { get; } = new();

        // 部件解析与订阅配对都在 Core 的注册表里：同引用不重订，换件先退旧再进新，Detach 时逐条释放。
        public SurfacePartRegistry Parts { get; } = new();

        public List<IDisposable> PartBindings { get; } = [];

        public ScrollView? ScrollViewer => Parts.Get<ScrollView>(WorkflowSurfacePart.ScrollViewer);
        public AbsoluteLayout? Canvas => Parts.Get<AbsoluteLayout>(WorkflowSurfacePart.Canvas);
        public View? GridDecorator => Parts.Get<View>(WorkflowSurfacePart.GridDecorator);
        public View? MinimapOverlay => Parts.Get<View>(WorkflowSurfacePart.MinimapOverlay);

        // 刻度层托管：ScrollView 的内容被包进一层 Grid，刻度层随内容视口反向平移，
        // 平台原生滚动条画在 ScrollView 内容之上，因此刻度天然低于两根滚动条。
        public View? RulerOverlay { get; set; }
        public Grid? RulerOverlayHost { get; set; }
        public View? RulerOverlayContent { get; set; }
        public ScrollView? RulerOverlayViewer { get; set; }
        public View? RulerOverlayDecorator { get; set; }
        public double RulerOverlaySavedWidth { get; set; }
        public double RulerOverlaySavedHeight { get; set; }
        public double RulerOverlaySavedTranslationX { get; set; }
        public double RulerOverlaySavedTranslationY { get; set; }
        public LayoutOptions RulerOverlaySavedHorizontal { get; set; }
        public LayoutOptions RulerOverlaySavedVertical { get; set; }
        public int RulerOverlaySavedZIndex { get; set; }
        public bool RulerOverlaySavedInputTransparent { get; set; }
        public View? PointerPressSource => Parts.Get<View>(WorkflowSurfacePart.PointerPressSource);

        public PanGestureRecognizer? PanGesture { get; set; }
        public PinchGestureRecognizer? ZoomGesture { get; set; }
        public double ZoomStartScale { get; set; }
#if WINDOWS
        public Microsoft.UI.Xaml.Input.PointerEventHandler? ZoomWheelHandler { get; set; }

        // 普通滚轮的钩子挂在滚动视口的呈现器上（见 HookWheel）。
        public Microsoft.UI.Xaml.Input.PointerEventHandler? WheelHandler { get; set; }
        public Microsoft.UI.Xaml.UIElement? WheelElement { get; set; }
#endif

        // 挂在输入路由上的画布滚动口。本类拥有它、宿主拿它去滚；换树时连同 Input 一起换新（与 WinUI 同形）。
        // 换算、夹取、越界撑大与居中都在 Core 的 SurfaceScrollerCore，本类只把 ScrollView 的读数与写入包成宿主。
        public SurfaceScrollerCore? Scroller { get; set; }
        public SurfaceViewportRestoreHostProxy RestoreProxy { get; } = new();
        public WorkflowSurfaceComposition? Surface { get; set; }
        public INotifyPropertyChanged? LayoutNotifier { get; set; }
        public PropertyChangedEventHandler? LayoutChangedHandler { get; set; }
        /// <summary>Anchor scroll offset of the current pan gesture — the scroll position the
        /// gesture began at (or the last edge/node-drag re-anchor). Each Running computes the
        /// target ABSOLUTELY as anchor − (Total − anchorTotal), the same math WPF and the minimap
        /// use. No per-delta accumulation: a clamped/rounded ScrollToAsync can't accumulate
        /// bookkeeping drift, which is what jittered during drag and jumped at release.</summary>
        public double PanAccumulatedX { get; set; }
        /// <summary>Anchor scroll offset of the current pan gesture (vertical).</summary>
        public double PanAccumulatedY { get; set; }
        /// <summary>Gesture TotalX at the pan anchor. The pointer's current distance from the
        /// anchor is (TotalX − PanAnchorTotalX); the scroll target is anchor − that distance.</summary>
        public double PanAnchorTotalX { get; set; }
        /// <summary>Gesture TotalY at the pan anchor (vertical).</summary>
        public double PanAnchorTotalY { get; set; }
        // 视口恢复状态机：捕获、排队、只恢复一次都在 Core，本类只提供延迟与落点。
        public SurfaceViewportRestoreCore? Restore { get; set; }
        public bool IsRefreshing { get; set; }
        public bool RefreshQueued { get; set; }
        public bool IsVisibleRegionUpdateQueued { get; set; }
        // MAUI 的 ScrollViewHandler.ViewChanged 先写 VerticalOffset 再写 HorizontalOffset，各发一次 Scrolled。
        // 逐次 Refresh 会让装饰块/缩略图先只动 Y、再只动 X；合并到下一个 UI 轮次后两轴已经都是最终值。
        public bool IsScrollRefreshQueued { get; set; }
        /// <summary>One cancellation source per pan sequence, reused by every frame of it.
        /// It is cancelled and disposed when the sequence settles, never replaced per frame.</summary>
        public CancellationTokenSource? PanCts { get; set; }

        /// <summary>Generation of the newest pan frame; a settled frame must not write the visible region.</summary>
        public long PanFrameId { get; set; }

        /// <summary>True while a pan gesture is active (Started through Completed/Canceled).
        /// No longer gates OnScrolled or the decorator writers — those are always active now so
        /// grid + content track the native offset together. Kept for the diagnostic trace.</summary>
        public bool PanGestureActive { get; set; }

        /// <summary>True while the Windows pointer-driven pan owns the pointer (see
        /// <c>OnPlatformPanPressed</c>).</summary>
        public bool PointerPanActive { get; set; }

        // 订阅者否决了这一笔平移（非 Windows 由手势读句柄得出）：Running 不再提交任何滚动。
        public bool PanPrevented { get; set; }

        /// <summary>Pointer position at the pan anchor, in the press source's coordinate space.
        /// The pointer's distance from the anchor is the same quantity the gesture's TotalX/TotalY
        /// carried.</summary>
        public double PointerAnchorX { get; set; }
        public double PointerAnchorY { get; set; }

        // 连线右键菜单：菜单由模板声明（条目归用户，见 LinkMenuKeyProperty），订阅、定位、弹出、挂起都在这里。
        public MenuFlyout? LinkMenu { get; set; }
        public ILinkComponent? MenuLink { get; set; }

        // 这棵树的输入路由：菜单开着时由它挂起指针跟踪，接线的那两个订阅也从它来。
        public WorkflowInput? Input { get; set; }
        public EventHandler<WfInput.PointerPressedEventArgs>? MenuPressed { get; set; }
        public EventHandler<ILinkComponent>? MenuLinkRemoved { get; set; }

#if WINDOWS
        /// <summary>The press source's platform element with the native pointer handlers attached.</summary>
        public Microsoft.UI.Xaml.UIElement? PlatformPressSource { get; set; }

        // Windows 上正在弹的原生 flyout；输入路由管不到它，由这里 Hide，并在它的 Closed 里清掉。
        public Microsoft.UI.Xaml.Controls.MenuFlyout? OpenFlyout { get; set; }
#else
        // 非 Windows 没有点弹出物：条目物化进这个由适配器自建的浮层（模板不再携带它）。
        public Grid? LinkMenuLayer { get; set; }
        public Grid? LinkMenuScrim { get; set; }
        public Border? LinkMenuHost { get; set; }
        public VerticalStackLayout? LinkMenuItems { get; set; }
        public EventHandler<TappedEventArgs>? MenuScrimTapped { get; set; }
#endif
    }

    public static readonly BindableProperty IsEnabledProperty = BindableProperty.CreateAttached(
        "IsEnabled",
        typeof(bool),
        typeof(WorkflowSurfaceBehavior),
        false,
        propertyChanged: OnIsEnabledChanged);

    public static readonly BindableProperty ScrollViewerNameProperty = BindableProperty.CreateAttached(
        "ScrollViewerName",
        typeof(string),
        typeof(WorkflowSurfaceBehavior),
        null);

    public static readonly BindableProperty CanvasNameProperty = BindableProperty.CreateAttached(
        "CanvasName",
        typeof(string),
        typeof(WorkflowSurfaceBehavior),
        null);

    public static readonly BindableProperty GridDecoratorNameProperty = BindableProperty.CreateAttached(
        "GridDecoratorName",
        typeof(string),
        typeof(WorkflowSurfaceBehavior),
        null);

    public static readonly BindableProperty PointerPressSourceNameProperty = BindableProperty.CreateAttached(
        "PointerPressSourceName",
        typeof(string),
        typeof(WorkflowSurfaceBehavior),
        null);

    public static readonly BindableProperty MinimapOverlayNameProperty = BindableProperty.CreateAttached(
        "MinimapOverlayName",
        typeof(string),
        typeof(WorkflowSurfaceBehavior),
        null);

    public static readonly BindableProperty ZoomEnabledProperty = BindableProperty.CreateAttached(
        "ZoomEnabled",
        typeof(bool),
        typeof(WorkflowSurfaceBehavior),
        false,
        propertyChanged: OnZoomEnabledChanged);

    /// <summary>
    /// Resource key of the context menu a right press on a link opens. The entries are the user's — declare a
    /// <see cref="MenuFlyout"/> resource under that key, put its items in it, and name the key here; the surface
    /// resolves the menu by key, feeds the pressed link to each item, positions it, opens it, and suspends the
    /// tree's <see cref="WorkflowInput"/> while it is open.
    /// <para>
    /// A key rather than the menu itself: this property sits on the surface's own root element, and a
    /// <c>{StaticResource}</c> there would be resolved before the very resource dictionary that defines it.
    /// </para>
    /// </summary>
    public static readonly BindableProperty LinkMenuKeyProperty = BindableProperty.CreateAttached(
        "LinkMenuKey",
        typeof(string),
        typeof(WorkflowSurfaceBehavior),
        null);

    private static readonly BindableProperty StateProperty = BindableProperty.CreateAttached(
        "State",
        typeof(SurfaceState),
        typeof(WorkflowSurfaceBehavior),
        null);

    public static bool GetIsEnabled(BindableObject element) => (bool)element.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(BindableObject element, bool value) => element.SetValue(IsEnabledProperty, value);
    public static bool GetZoomEnabled(BindableObject element) => (bool)element.GetValue(ZoomEnabledProperty);
    public static void SetZoomEnabled(BindableObject element, bool value) => element.SetValue(ZoomEnabledProperty, value);
    public static string? GetScrollViewerName(BindableObject element) => (string?)element.GetValue(ScrollViewerNameProperty);
    public static void SetScrollViewerName(BindableObject element, string? value) => element.SetValue(ScrollViewerNameProperty, value);
    public static string? GetCanvasName(BindableObject element) => (string?)element.GetValue(CanvasNameProperty);
    public static void SetCanvasName(BindableObject element, string? value) => element.SetValue(CanvasNameProperty, value);
    public static string? GetGridDecoratorName(BindableObject element) => (string?)element.GetValue(GridDecoratorNameProperty);
    public static void SetGridDecoratorName(BindableObject element, string? value) => element.SetValue(GridDecoratorNameProperty, value);
    public static string? GetPointerPressSourceName(BindableObject element) => (string?)element.GetValue(PointerPressSourceNameProperty);
    public static void SetPointerPressSourceName(BindableObject element, string? value) => element.SetValue(PointerPressSourceNameProperty, value);
    public static string? GetMinimapOverlayName(BindableObject element) => (string?)element.GetValue(MinimapOverlayNameProperty);
    public static void SetMinimapOverlayName(BindableObject element, string? value) => element.SetValue(MinimapOverlayNameProperty, value);

    /// <summary>Gets the resource key of the link context menu declared for <paramref name="element"/>.</summary>
    public static string? GetLinkMenuKey(BindableObject element) => (string?)element.GetValue(LinkMenuKeyProperty);

    /// <summary>Sets the resource key of the link context menu declared for <paramref name="element"/>.</summary>
    public static void SetLinkMenuKey(BindableObject element, string? value) => element.SetValue(LinkMenuKeyProperty, value);

    public static void Refresh(ContentView host)
    {
        ArgumentNullException.ThrowIfNull(host);

        if (!GetIsEnabled(host))
        {
            return;
        }

        var state = (SurfaceState?)host.GetValue(StateProperty);
        if (state is null)
        {
            return;
        }

        WireLinkMenu(host, state);

        // 重入防护：ApplyLayout 中的画布扩展会触发 Scrolled/SizeChanged 再次调用 Refresh，必须挡住。
        // 没有它，每次扩展级联 2-3 次 Refresh，滚成正反馈的减速螺旋。
        if (state.IsRefreshing)
        {
            return;
        }

        state.IsRefreshing = true;
        try
        {
            EnsureRulerOverlayHosted(state);
            // 捕获必须在 UpdateVisibleRegion 之前：那一步会拿控件当前（还没滚过去的）位置覆盖 ViewportOffset。
            CaptureViewportRestore(host, state);
            ApplyLayout(host, state);
            UpdateVisibleRegion(host, state);
            ScheduleViewportRestore(host, state);
        }
        finally
        {
            state.IsRefreshing = false;
        }
    }

    // 拖拽路径（连线预览、节点移动）在每次指针移动后都想要一次完整 Refresh。指针事件可能一帧来多次，
    // 这里把同一轮内的请求合并成一次主线程冲刷 —— 与链接层/小地图的 ScheduleInvalidate 同一做法。
    internal static void RequestRefresh(ContentView host)
    {
        ArgumentNullException.ThrowIfNull(host);

        if (!GetIsEnabled(host))
        {
            return;
        }

        var state = (SurfaceState?)host.GetValue(StateProperty);
        if (state is null || state.RefreshQueued)
        {
            return;
        }

        state.RefreshQueued = true;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            state.RefreshQueued = false;
            Refresh(host);
        });
    }

    // 连线右键菜单：**条目由模板声明**（挂在 LinkMenuKey 上），**接线在这里** —— 订输入面、定位、弹出、
    // 挂起指针跟踪，模板因此没有一行交互代码。菜单指着的那条线离树时树会报 LinkRemoved，这里收自己那份。
    // MAUI 的 MenuFlyout 是资源、不是可视物，也没有 Opened/Closed，所以挂起由两条呈现路径各自上报。
    private static void WireLinkMenu(ContentView host, SurfaceState state)
    {
        // 资源在 attach 之后才一定就绪（第一次 Refresh 可能早于 Resources 解析完），所以每次 Refresh 都重查一次。
        var key = GetLinkMenuKey(host);
        state.LinkMenu = key is { Length: > 0 } ? FindLinkMenuResource(host, key) : null;

        var input = ResolveTreeViewModel(host, state) is { } tree ? WorkflowInput.For(tree) : null;
        if (ReferenceEquals(input, state.Input))
        {
            return;
        }

        if (state.Input is not null)
        {
            UnsubscribeMenu(state);
        }

        state.Input = input;
        if (input is null)
        {
            return;
        }

        // 画布滚动归适配器（见 OnSurfaceWheel）：订阅方被拦下之后从这里滚，不必知道这家用的是 ScrollView。
        var scroller = new SurfaceScrollerCore(new MauiSurfaceScrollHost(state));
        state.Scroller = scroller;
        state.Surface = new WorkflowSurfaceComposition(
            scroller,
            scroller,
            new DelegateSurfaceMetricsSource(() =>
            {
                var viewer = state.ScrollViewer;
                if (viewer is null) return default;
                var (x, y) = ActualScroll(state);
                return ReadMetrics(
                    state,
                    input.Tree,
                    x,
                    y,
                    SafeDimension(viewer.Width, 1d),
                    SafeDimension(viewer.Height, 1d));
            }),
            state.RestoreProxy);
        input.Scroller = state.Surface;
        input.Navigator = state.Surface;
        input.ScrollHost = scroller.Host;
        input.EnableEscapePreset();

        var bound = input.Tree;
        state.MenuPressed = (_, e) => ShowLinkMenu(host, state, e);
        state.MenuLinkRemoved = (_, link) =>
        {
            // 「菜单不能比它指着的那条线活得久」：Delete、Undo、Agent 改树都走这条路。
            if (!ReferenceEquals(state.MenuLink, link)) return;
#if WINDOWS
            state.OpenFlyout?.Hide();
#else
            DismissLinkMenu(state);
#endif
        };
        ((WfInput.IInputEvents)bound.GetHelper()).Input.PointerPressed += state.MenuPressed;
        bound.GetHelper().LinkRemoved += state.MenuLinkRemoved;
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
        state.MenuPressed = null;
        state.MenuLinkRemoved = null;
        state.MenuLink = null;
    }

    private static void UnwireLinkMenu(SurfaceState state)
    {
        UnsubscribeMenu(state);
        state.LinkMenu = null;

#if WINDOWS
        // 先摘订阅再收弹窗：Closed 处理器里 state.Input 已为空，不会往路由补发一发。
        state.OpenFlyout?.Hide();
        state.OpenFlyout = null;
#else
        // 浮层是适配器加的，摘挂时连同 Tap 手势一起从宿主布局里移走，免得重复 attach 叠层。
        if (state.LinkMenuLayer is { } layer)
        {
            layer.IsVisible = false;
            if (layer.Parent is Layout layout) layout.Children.Remove(layer);
        }

        state.LinkMenuLayer = null;
        state.LinkMenuScrim = null;
        state.LinkMenuHost = null;
        state.LinkMenuItems = null;
        state.MenuScrimTapped = null;
#endif

        state.MenuLink = null;
    }

    // 条目自带 Command 就用它（绑定上下文是那条连线，弹出前设好）；没有就落到默认动作：删掉这条连线。
    private static void RunItem(MenuFlyoutItem item, ILinkComponent link)
    {
        if (item.Command is { } command)
        {
            var parameter = item.CommandParameter ?? link;
            if (command.CanExecute(parameter))
            {
                command.Execute(parameter);
            }

            return;
        }

        if (link.DeleteCommand.CanExecute(null))
        {
            link.DeleteCommand.Execute(null);
        }
    }

    // 资源先查宿主自己的字典，再沿父链往上，最后落到 Application（与视图池解析模板同一条路）。
    private static MenuFlyout? FindLinkMenuResource(Element host, string key)
    {
        for (Element? current = host; current is not null; current = current.Parent)
        {
            if (current is VisualElement visualElement
                && visualElement.Resources.TryGetValue(key, out var resource)
                && resource is MenuFlyout menu)
            {
                return menu;
            }
        }

        return Application.Current?.Resources.TryGetValue(key, out var appResource) == true
            && appResource is MenuFlyout appMenu
                ? appMenu
                : null;
    }

#if WINDOWS
    // 菜单条目在 LinkMenuKey 指向的资源里声明；这里只管定位与弹出。
    // 画布坐标 → 视口像素：px = Ruler + 锚点 + 内容偏移 − 滚动偏移（与链接层绘制/命中共用同一条换算）。
    private static void ShowLinkMenu(ContentView host, SurfaceState state, WfInput.PointerPressedEventArgs e)
    {
        // 只有右键、且落在连线上才弹：空白画布没有可操作的对象。
        if (!MauiInputMapper.IsRightButton(e)) return;
        if (e.Target is not ILinkComponent link) return;

        // 链上更靠前的一级（连线自己）可以否决这次按下 —— 它说不给菜单，这里就不给。
        if (e.Handle.PreventDefault) return;

        var menu = state.LinkMenu;
        var gridDecorator = state.GridDecorator;
        if (menu is null || gridDecorator is null) return;
        if (ResolveTreeViewModel(host, state) is null) return;
        if (gridDecorator is not IWorkflowGridDecorator decorator) return;
        if (gridDecorator.Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement hostElement) return;

        state.MenuLink = link;

        var flyout = BuildPlatformMenu(menu, link);
        state.OpenFlyout = flyout;

        // 挂起由表面自己记账：菜单开着时指针飞到菜单上，也不该清掉这次选中的连线。
        flyout.Closed += (_, _) =>
        {
            state.OpenFlyout = null;
            state.MenuLink = null;
            if (state.Input is { } input) input.IsSuspended = false;
        };
        if (state.Input is { } opening) opening.IsSuspended = true;

        var ruler = Math.Max(0d, decorator.RulerBand);
        var x = ruler + e.Position.Horizontal + decorator.ContentOffsetX - decorator.ScrollOffsetX;
        var y = ruler + e.Position.Vertical + decorator.ContentOffsetY - decorator.ScrollOffsetY;
        flyout.ShowAt(hostElement, new Windows.Foundation.Point(x, y));
    }

    // MAUI 没有能在指定点弹出的跨平台菜单；只有 Windows 的原生 MenuFlyout 能做到，所以把声明的条目翻成它。
    private static Microsoft.UI.Xaml.Controls.MenuFlyout BuildPlatformMenu(MenuFlyout declared, ILinkComponent link)
    {
        var flyout = new Microsoft.UI.Xaml.Controls.MenuFlyout();
        foreach (var element in declared)
        {
            switch (element)
            {
                // MenuFlyoutSeparator 派生自 MenuFlyoutItem，必须先匹配它。
                case MenuFlyoutSeparator:
                    flyout.Items.Add(new Microsoft.UI.Xaml.Controls.MenuFlyoutSeparator());
                    break;

                case MenuFlyoutItem item:
                    // 平台条目没有 DataContext，逐条把这条连线喂给它，条目里的绑定才解析得到。
                    item.BindingContext = link;
                    var native = new Microsoft.UI.Xaml.Controls.MenuFlyoutItem
                    {
                        Text = item.Text,
                        IsEnabled = item.IsEnabled,
                    };
                    native.Click += (_, _) => RunItem(item, link);
                    flyout.Items.Add(native);
                    break;
            }
        }

        return flyout;
    }
#else
    // 非 Windows 没有能在指定点弹出的跨平台菜单，所以把声明的条目物化进适配器自建的浮层，
    // 落在长按处。长按本身由链接层翻译成右键交给 hub；这里只负责呈现。
    private static void ShowLinkMenu(ContentView host, SurfaceState state, WfInput.PointerPressedEventArgs e)
    {
        // 只有右键、且落在连线上才弹：空白画布没有可操作的对象。
        if (!MauiInputMapper.IsRightButton(e)) return;
        if (e.Target is not ILinkComponent link) return;

        // 链上更靠前的一级（连线自己）可以否决这次按下 —— 它说不给菜单，这里就不给。
        if (e.Handle.PreventDefault) return;

        var menu = state.LinkMenu;
        var gridDecorator = state.GridDecorator;
        if (menu is null || gridDecorator is null) return;
        if (ResolveTreeViewModel(host, state) is null) return;
        if (gridDecorator is not IWorkflowGridDecorator decorator) return;

        EnsureLinkMenuLayer(state);
        var layer = state.LinkMenuLayer;
        var menuHost = state.LinkMenuHost;
        var items = state.LinkMenuItems;
        if (layer is null || menuHost is null || items is null) return;

        state.MenuLink = link;

        items.Children.Clear();
        foreach (var element in menu)
        {
            switch (element)
            {
                case MenuFlyoutSeparator:
                    items.Children.Add(new BoxView
                    {
                        HeightRequest = 1,
                        Color = Color.FromArgb("#40FFFFFF"),
                        Margin = new Thickness(6, 2),
                    });
                    break;

                case MenuFlyoutItem item:
                    item.BindingContext = link;
                    var button = new Button
                    {
                        Text = item.Text,
                        IsEnabled = item.IsEnabled,
                        BackgroundColor = Colors.Transparent,
                        TextColor = Colors.White,
                        HeightRequest = 36,
                        Padding = new Thickness(12, 0),
                        HorizontalOptions = LayoutOptions.Fill,
                    };
                    var captured = item;
                    button.Clicked += (_, _) => SelectMenuItem(state, captured);
                    items.Children.Add(button);
                    break;
            }
        }

        var ruler = Math.Max(0d, decorator.RulerBand);
        var x = ruler + e.Position.Horizontal + decorator.ContentOffsetX - decorator.ScrollOffsetX;
        var y = ruler + e.Position.Vertical + decorator.ContentOffsetY - decorator.ScrollOffsetY;

        menuHost.Margin = new Thickness(Math.Max(0d, x), Math.Max(0d, y), 0, 0);
        layer.IsVisible = true;
        state.MenuLink = link;
        if (state.Input is { } opening) opening.IsSuspended = true;
    }

    // 条目被点：先收起（收起会报 Closed），再执行条目自己的动作。
    private static void SelectMenuItem(SurfaceState state, MenuFlyoutItem item)
    {
        var link = state.MenuLink;
        DismissLinkMenu(state);
        if (link is not null)
        {
            RunItem(item, link);
        }
    }

    private static void DismissLinkMenu(SurfaceState state)
    {
        if (state.LinkMenuLayer is not { IsVisible: true } layer) return;

        layer.IsVisible = false;
        state.MenuLink = null;
        if (state.Input is { } input) input.IsSuspended = false;
    }

    // 浮层是呈现，归适配器：条目物化在这里，模板不再携带这层标记。挂到装饰器**外**最近的一层 Layout 上
    // （装饰器自己也是 Grid，从它起步会把浮层塞进装饰器、压在它 ZIndex=10 的标尺下面），
    // 与装饰器共用原点，菜单的 Margin 才和算出来的画布坐标对得上。
    private static void EnsureLinkMenuLayer(SurfaceState state)
    {
        if (state.LinkMenuLayer is not null) return;

        Layout? parent = null;
        for (Element? current = state.GridDecorator?.Parent; current is not null; current = current.Parent)
        {
            if (current is Layout layout)
            {
                parent = layout;
                break;
            }
        }

        if (parent is null) return;

        var items = new VerticalStackLayout { Spacing = 2 };
        var menuHost = new Border
        {
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Start,
            Padding = new Thickness(4),
            BackgroundColor = Color.FromArgb("#F22B2B2B"),
            Stroke = Color.FromArgb("#40FFFFFF"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(6) },
            Content = items,
        };

        var scrim = new Grid { BackgroundColor = Colors.Transparent };
        var tapped = (EventHandler<TappedEventArgs>)((_, _) => DismissLinkMenu(state));
        var tap = new TapGestureRecognizer();
        tap.Tapped += tapped;
        scrim.GestureRecognizers.Add(tap);

        var layer = new Grid { IsVisible = false };
        layer.Children.Add(scrim);
        layer.Children.Add(menuHost);
        parent.Children.Add(layer);

        state.LinkMenuLayer = layer;
        state.LinkMenuScrim = scrim;
        state.LinkMenuHost = menuHost;
        state.LinkMenuItems = items;
        state.MenuScrimTapped = tapped;
    }
#endif

    // 树刚被挂上来且不是上一棵：把它存档里的视口位置排进待恢复（世界 → 滚动）。
    // 必须在紧随其后的 UpdateVisibleRegion 之前调用 —— 那一步会拿控件当前（还没滚过去的）位置
    // 把 ViewportOffset 覆盖掉，存档位置就此消失。
    private static void CaptureViewportRestore(ContentView control, SurfaceState state)
    {
        if (ResolveTreeViewModel(control, state) is not { } viewModel) return;
        state.Restore?.Capture(viewModel);
    }

    // 布局稳定后再滚：DataContext 变化这一刻控件往往还没排版，Extent 还是 0，直接滚会被夹没。
    // 控件也还没解析出来时就保留待恢复标记 —— 下一次 Refresh 会再排一次。
    private static void ScheduleViewportRestore(ContentView control, SurfaceState state)
    {
        var restoreHost = new MauiViewportRestoreHost(control, state);
        state.RestoreProxy.Target = restoreHost;
        state.Restore?.Schedule(
            restoreHost,
            () => UpdateVisibleRegion(control, state));
    }

    /// <summary>Restores the surface to a saved canvas-local viewport position after the next layout pass.</summary>
    /// <param name="host">The surface root the behavior is attached to.</param>
    /// <param name="viewportX">The canvas-local horizontal viewport position to restore.</param>
    /// <param name="viewportY">The canvas-local vertical viewport position to restore.</param>
    public static void RequestViewportRestore(ContentView host, double viewportX, double viewportY)
    {
        ArgumentNullException.ThrowIfNull(host);

        if (!GetIsEnabled(host))
        {
            return;
        }

        var state = (SurfaceState?)host.GetValue(StateProperty);
        if (state is null || ResolveTreeViewModel(host, state) is not { } viewModel)
        {
            return;
        }

        // Core 的捕获源是树上的 ViewportOffset；写进去再换一台新的恢复状态机强制重捕一次。
        viewModel.Layout.ViewportOffset = new Offset(viewportX, viewportY);
        state.Restore = new SurfaceViewportRestoreCore();
        state.Restore.Capture(viewModel);
        Refresh(host);
    }

    internal static bool TryGetViewport(ContentView host, out double viewportX, out double viewportY)
    {
        viewportX = 0;
        viewportY = 0;

        if (!GetIsEnabled(host)
            || host.GetValue(StateProperty) is not SurfaceState state
            || state.ScrollViewer is null
            || ResolveTreeViewModel(host, state) is not { } viewModel)
        {
            return false;
        }

        viewportX = WorkflowSurfaceMath.ToCanvasLocal(state.ScrollViewer.ScrollX, viewModel.Layout.ActualOffset.Horizontal);
        viewportY = WorkflowSurfaceMath.ToCanvasLocal(state.ScrollViewer.ScrollY, viewModel.Layout.ActualOffset.Vertical);
        return true;
    }

    private static void OnIsEnabledChanged(BindableObject bindable, object? oldValue, object? newValue)
    {
        if (bindable is not ContentView control)
        {
            return;
        }

        if (newValue is true)
        {
            Attach(control);
            return;
        }

        Detach(control);
    }

    private static void Attach(ContentView control)
    {
        Detach(control);

        var state = new SurfaceState
        {
            Host = control,
            Restore = new SurfaceViewportRestoreCore(),
        };
        control.SetValue(StateProperty, state);
        control.Loaded += OnLoaded;
        control.Unloaded += OnUnloaded;
        control.BindingContextChanged += OnBindingContextChanged;
        control.SizeChanged += OnHostSizeChanged;
        ResolveNamedControls(control, state);
        UpdateLayoutSubscription(control, state);
        CaptureViewportRestore(control, state);
        Refresh(control);
    }

    private static void Detach(ContentView control)
    {
        control.Loaded -= OnLoaded;
        control.Unloaded -= OnUnloaded;
        control.BindingContextChanged -= OnBindingContextChanged;
        control.SizeChanged -= OnHostSizeChanged;

        if (control.GetValue(StateProperty) is SurfaceState state)
        {
            ReleaseParts(state);
            UnsubscribeLayout(state);
            UnwireLinkMenu(state);
            state.Host = null;
        }

        control.ClearValue(StateProperty);
    }

    private static void OnLoaded(object? sender, EventArgs e)
    {
        if (sender is ContentView control && control.GetValue(StateProperty) is SurfaceState state)
        {
            ResolveNamedControls(control, state);
            UpdateLayoutSubscription(control, state);
            CaptureViewportRestore(control, state);
            Refresh(control);
        }
    }

    private static void OnUnloaded(object? sender, EventArgs e)
    {
        if (sender is ContentView control && control.GetValue(StateProperty) is SurfaceState state)
        {
            UnsubscribeLayout(state);
        }
    }

    private static void OnBindingContextChanged(object? sender, EventArgs e)
    {
        if (sender is not ContentView control || control.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        UpdateLayoutSubscription(control, state);
        CaptureViewportRestore(control, state);
        Refresh(control);
    }

    private static void OnHostSizeChanged(object? sender, EventArgs e)
    {
        if (sender is ContentView control)
        {
            Refresh(control);
        }
    }

    private static void ResolveNamedControls(ContentView control, SurfaceState state)
    {
        // 状态可能由 Refresh 自己新建（先于 Attach）：绑定没建过就先补上，否则部件会被登记但没人订阅。
        if (state.PartBindings.Count == 0)
        {
            BindParts(control, state);
        }

        // 每次 Refresh 都重解析；注册表按引用比较，没换过的部件不会重订任何东西。
        state.Parts.Set(WorkflowSurfacePart.ScrollViewer, ResolveNamed<ScrollView>(control, GetScrollViewerName(control)));
        state.Parts.Set(WorkflowSurfacePart.Canvas, ResolveNamed<AbsoluteLayout>(control, GetCanvasName(control)));
        state.Parts.Set(WorkflowSurfacePart.GridDecorator, ResolveNamed<View>(control, GetGridDecoratorName(control)));
        state.Parts.Set(WorkflowSurfacePart.MinimapOverlay, ResolveNamed<View>(control, GetMinimapOverlayName(control)));
        state.Parts.Set(WorkflowSurfacePart.PointerPressSource, ResolveNamed<View>(control, GetPointerPressSourceName(control)));
    }

    private static T? ResolveNamed<T>(ContentView control, string? name) where T : Element
        => string.IsNullOrWhiteSpace(name) ? null : control.FindByName<T>(name!);

    // 订阅随部件走：绑定负责「先退旧、再进新」，并把每个部件持有的处理器收在一条订阅里。
    private static void BindParts(ContentView control, SurfaceState state)
    {
        var parts = state.Parts;

        state.PartBindings.Add(new SurfacePartBinding<ScrollView>(
            parts,
            WorkflowSurfacePart.ScrollViewer,
            viewer =>
            {
                viewer.Scrolled += OnScrolled;
                viewer.SizeChanged += OnScrollViewerSizeChanged;
                // 在平台视图出现后配置原生 ScrollViewer（handler 可能在本挂接之后才创建）；handler 重建时会再跑一次。
                viewer.HandlerChanged += OnScrollViewerHandlerChanged;
                OnScrollViewerHandlerChanged(viewer, EventArgs.Empty);
            },
            viewer =>
            {
                viewer.Scrolled -= OnScrolled;
                viewer.SizeChanged -= OnScrollViewerSizeChanged;
                viewer.HandlerChanged -= OnScrollViewerHandlerChanged;
            }));

        state.PartBindings.Add(new SurfacePartBinding<AbsoluteLayout>(
            parts,
            WorkflowSurfacePart.Canvas,
            canvas =>
            {
                canvas.ChildAdded += OnCanvasChildAdded;
                canvas.ChildRemoved += OnCanvasChildRemoved;
#if WINDOWS
                // 滚轮挂在画布上（见 HookWheel）；平台元素可能在本挂接之后才建好，所以也订 handler 的出生。
                canvas.HandlerChanged += OnCanvasHandlerChanged;
                HookWheel(state);
#endif
            },
            canvas =>
            {
                canvas.ChildAdded -= OnCanvasChildAdded;
                canvas.ChildRemoved -= OnCanvasChildRemoved;
#if WINDOWS
                canvas.HandlerChanged -= OnCanvasHandlerChanged;
                UnhookWheel(state);
#endif
            }));

        state.PartBindings.Add(new SurfacePartBinding<View>(
            parts,
            WorkflowSurfacePart.PointerPressSource,
            source =>
            {
#if WINDOWS
                // 平移走原生指针事件，不用 PanGestureRecognizer：只要还在用 manipulation，
                // 原生 ScrollViewer 就会在松手那一刻把它自己累积的偏移补上（实测 423→186，
                // 见 OnScrollViewerHandlerChanged）。指针事件不产生 manipulation，它便无从插手。
                PlatformPanHosts[source] = state;
                source.HandlerChanged += OnPointerPressSourceHandlerChanged;
                HookPlatformPan(source);
#else
                state.PanGesture = new PanGestureRecognizer();
                state.PanGesture.PanUpdated += OnPanUpdated;
                source.GestureRecognizers.Add(state.PanGesture);
#endif
                // 缩放的手势挂在这个源上（见 HookZoom）：换了源就重新挂一次。
                if (GetZoomEnabled(control))
                {
                    HookZoom(control, state);
                }
            },
            source =>
            {
#if WINDOWS
                source.HandlerChanged -= OnPointerPressSourceHandlerChanged;
                PlatformPanHosts.Remove(source);
                UnhookPlatformPan(state);
#else
                if (state.PanGesture is not null)
                {
                    state.PanGesture.PanUpdated -= OnPanUpdated;
                    source.GestureRecognizers.Remove(state.PanGesture);
                    state.PanGesture = null;
                }
#endif
                // 捏合手势属于旧源：从它身上摘掉，新源由 attach 重新挂。
                if (state.ZoomGesture is not null)
                {
                    state.ZoomGesture.PinchUpdated -= OnPinchUpdated;
                    source.GestureRecognizers.Remove(state.ZoomGesture);
                    state.ZoomGesture = null;
                }
            }));
    }

    private static void ReleaseParts(SurfaceState state)
    {
        DetachRulerOverlay(state);
        // 先释放绑定（各自退订当前部件），再清空注册表：Clear 时已经没人订阅，不会重复退订。
        foreach (var binding in state.PartBindings)
        {
            binding.Dispose();
        }

        state.PartBindings.Clear();
        state.Parts.Clear();

        UnhookZoom(state);
        EndPanCancellation(state);
        ClearPanPrefetch(state);
    }

    // 一次平移序列收尾：取消并释放这一个 CTS（不是每帧换一个），并让还在飞的帧失效。
    private static void EndPanCancellation(SurfaceState state)
    {
        state.PanFrameId++;
        var cts = state.PanCts;
        state.PanCts = null;
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已经释放过，没有可取消的东西了。
        }

        cts.Dispose();
    }

    private static void OnZoomEnabledChanged(BindableObject bindable, object? oldValue, object? newValue)
    {
        if (bindable is not ContentView control || control.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        if (Equals(newValue, true))
        {
            HookZoom(control, state);
        }
        else
        {
            UnhookZoom(state);
        }
    }

    // MAUI 跨平台：触摸用捏合手势缩放（到处可用）；Windows 上还接受 Ctrl+滚轮。两者都写 Layout.Scale（节点由 Core 折叠）。
    private static void HookZoom(ContentView control, SurfaceState state)
    {
        if (state.PointerPressSource is not null && state.ZoomGesture is null)
        {
            state.ZoomGesture = new PinchGestureRecognizer();
            state.ZoomGesture.PinchUpdated += OnPinchUpdated;
            state.PointerPressSource.GestureRecognizers.Add(state.ZoomGesture);
        }

#if WINDOWS
        if (state.ZoomWheelHandler is null)
        {
            // 闭包捕获 MAUI 宿主：平台元素没有 DataContext，而 MAUI ContentView 的 BindingContext 就是工作流树。
            var captured = control;
            state.ZoomWheelHandler = (s, ev) => OnZoomWheelChanged(s, ev, captured);
            if (control.Handler?.PlatformView is Microsoft.UI.Xaml.UIElement el)
            {
                el.AddHandler(Microsoft.UI.Xaml.UIElement.PointerWheelChangedEvent, state.ZoomWheelHandler, true);
            }
            else
            {
                control.HandlerChanged += OnZoomHandlerChanged;
            }
        }
#endif
    }

    private static void UnhookZoom(SurfaceState state)
    {
        if (state.PointerPressSource is not null && state.ZoomGesture is not null)
        {
            state.ZoomGesture.PinchUpdated -= OnPinchUpdated;
            state.PointerPressSource.GestureRecognizers.Remove(state.ZoomGesture);
        }

        state.ZoomGesture = null;

#if WINDOWS
        if (state.Host is not null && state.ZoomWheelHandler is not null)
        {
            state.Host.HandlerChanged -= OnZoomHandlerChanged;
            if (state.Host.Handler?.PlatformView is Microsoft.UI.Xaml.UIElement el)
            {
                el.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerWheelChangedEvent, state.ZoomWheelHandler);
            }
        }

        state.ZoomWheelHandler = null;
#endif
    }

#if WINDOWS
    private static void OnZoomHandlerChanged(object? sender, EventArgs e)
    {
        if (sender is not ContentView control || control.GetValue(StateProperty) is not SurfaceState state || state.ZoomWheelHandler is null)
        {
            return;
        }

        if (control.Handler?.PlatformView is Microsoft.UI.Xaml.UIElement el)
        {
            el.AddHandler(Microsoft.UI.Xaml.UIElement.PointerWheelChangedEvent, state.ZoomWheelHandler, true);
        }
    }

    private static void OnZoomWheelChanged(object? sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e, ContentView control)
    {
        if (control.GetValue(StateProperty) is not SurfaceState state
            || control.Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement source
            || ResolveTreeViewModel(control, state) is not { } viewModel
            || !e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control))
        {
            return;
        }

        var delta = e.GetCurrentPoint(source).Properties.MouseWheelDelta;

        // 缩放也要能被订阅者否决。这一处只做「读得到句柄」这一步：转发一笔滚轮、把句柄读出来。
        // 否决后要不要退回平台自己的滚动，全仓还没拉平，暂不在这里单独定。
        if (RouteSurfaceWheel(state, e, 0d, delta)?.PreventDefault == true)
        {
            return;
        }

        // 滚轮向上（增量为正）放大：Scale 是折叠因子，放大要除以 1/1.1。
        var factor = delta > 0 ? 1 / 1.1 : 1.1;
        var next = Math.Max(0.1, Math.Min(10, viewModel.Layout.Scale.Horizontal * factor));
        var layout = viewModel.Layout;

        if (layout.ZoomCenter == ZoomCenter.ViewportCenter && state.ScrollViewer is { } sv)
        {
            // 捕获视口中心下方的世界点，绕它折叠，再经延后异步路径重新居中滚动（MAUI 原生范围异步重测）。
            var (wx, wy) = WorkflowSurfaceMath.WorldAtViewportCenter(
                sv.ScrollX, sv.ScrollY, sv.Width, sv.Height, layout);
            layout.CollapsePivot = new Anchor(wx, wy, 0);
            layout.Scale = new Scale(next, next);
            RecenterOnWorldPointAsync(control, state, wx, wy);
        }
        else
        {
            layout.Scale = new Scale(next, next);
            // 世界原点缩放让内容对齐左上角，所以要让负象限内容保持可达就得在这里重应用已扩大的覆盖 —— 别处（没有 PivotCenterScroll）不会采纳新的 ActualOffset。
            if (WorkflowSurfaceMath.EnsureNegativeCover(viewModel))
            {
                ApplyLayout(control, state);
                UpdateVisibleRegion(control, state);
            }

            RefreshSlotLayouts(state);
        }
        e.Handled = true;
    }

    // 滚轮不能挂在 ScrollViewer 自己身上：本家没有隧道相，平台的 ScrollViewer 在冒泡路径上比这一层更晚
    // 处理这一笔、且已经滚过一段，等处理器跑到 ScrollViewer 再置 Handled 已经晚了（WinUI 同形，实测挂在
    // ScrollViewer 上照样漏一格）。挂在做滚动那一层**之前**的祖先上，置 Handled 才拦得住 ——
    // 「平台的滚动容器一次都不许滚画布」。用 handledEventsToo:true 挂接：节点卡片先处理了滚轮也仍要触发
    // （它们不处理这一笔）。
    // 挂点选**滚动视口的呈现器**，不是画布自己的平台元素：后者实测是个 0x0 的 LayoutPanel，空白处的命中落不到
    // 它身上（落到祖先/兄弟的 `ScrollContentPresenter` 上），处理器整段收不到 —— 空画布每一格 61.8 全由原生
    // ScrollViewer 自己滚出来，只有落在节点卡片上的点才进得来。呈现器覆盖整个滚动视口，又在做滚动的那层之前。
    private static void HookWheel(SurfaceState state)
    {
        if (state.Canvas is null)
        {
            return;
        }

        state.WheelHandler ??= (_, e) => OnSurfaceWheel(state, e);

        if (state.Canvas.Handler?.PlatformView is Microsoft.UI.Xaml.UIElement canvasElement
            && (FindWheelHost(canvasElement) ?? canvasElement) is { } element
            && !ReferenceEquals(state.WheelElement, element))
        {
            UnhookWheel(state);
            element.AddHandler(Microsoft.UI.Xaml.UIElement.PointerWheelChangedEvent, state.WheelHandler, true);
            state.WheelElement = element;
        }
    }

    // 画布平台元素往上最近的滚动呈现器；取不到就退回画布元素自己（至少不比现在差）。
    private static Microsoft.UI.Xaml.UIElement? FindWheelHost(Microsoft.UI.Xaml.UIElement element)
    {
        for (Microsoft.UI.Xaml.DependencyObject? current = element;
             current is not null;
             current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current))
        {
            if (current is Microsoft.UI.Xaml.Controls.ScrollContentPresenter presenter)
            {
                return presenter;
            }
        }

        return null;
    }

    private static void UnhookWheel(SurfaceState state)
    {
        if (state.WheelElement is { } element && state.WheelHandler is not null)
        {
            element.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerWheelChangedEvent, state.WheelHandler);
        }

        state.WheelElement = null;
    }

    private static void OnCanvasHandlerChanged(object? sender, EventArgs e)
    {
        if (sender is AbsoluteLayout canvas
            && FindAncestorContentView(canvas) is { } host
            && host.GetValue(StateProperty) is SurfaceState state)
        {
            HookWheel(state);
        }
    }

    // 内层闸门：指针底下最近的、画布**之内**的滚动容器，沿这一笔方向还有没有余量。
    // 这家与 WPF/Avalonia 的挂法不同、与 WinUI 同形：处理器挂在**内层之后**（带 handledEventsToo，内层
    // ScrollViewer 已经先跑过），所以问的不是「这一笔该不该归内层」，而是「它到底消化了没有」。
    // 实测（2026-10-11，本家）：内层**到边那一格照样置 `Handled`**（`VerticalOffset` 停在 `ScrollableHeight`
    // 不再动，入口读到的 `Handled` 仍是 true），所以「Handled == 被消费」不成立。唯一稳的判据是沿方向的
    // 绝对余量：向下滚（delta < 0）看 `VerticalOffset < ScrollableHeight`，向上滚看 `VerticalOffset > 0`，
    // 横轴同理。还有余量 ⇒ 这一笔归内层（它自己那一滚已经落地，这里既不路由也不默认滚，否则重复滚）；
    // 到边 ⇒ 归画布（本类自己滚，可被订阅者否决）。走到挂点就说明底下没有内层滚动容器，这一笔归画布。
    private static bool InnerScrollViewerHasRoom(
        Microsoft.UI.Xaml.DependencyObject? source, SurfaceState state, double deltaX, double deltaY)
    {
        if (source is null || (deltaX == 0d && deltaY == 0d))
        {
            return false;
        }

        var inner = NearestInnerScrollViewer(source, state);
        if (inner is null)
        {
            return false;
        }

        var verticalRoom = deltaY == 0d
            || (deltaY < 0d ? inner.VerticalOffset < inner.ScrollableHeight : inner.VerticalOffset > 0d);
        var horizontalRoom = deltaX == 0d
            || (deltaX < 0d ? inner.HorizontalOffset < inner.ScrollableWidth : inner.HorizontalOffset > 0d);

        // 这一笔里非零的那几轴都要有余量才算「归它」；单轴到边就该由画布接。
        return verticalRoom && horizontalRoom;
    }

    // 指针底下最近的、不属于本表面那一台的滚动容器。走到挂点就说明底下没有滚动容器（返回 null）。
    private static Microsoft.UI.Xaml.Controls.ScrollViewer? NearestInnerScrollViewer(
        Microsoft.UI.Xaml.DependencyObject? source, SurfaceState state)
    {
        var own = state.ScrollViewer?.Handler?.PlatformView;
        for (Microsoft.UI.Xaml.DependencyObject? current = source;
             current is not null;
             current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, state.WheelElement))
            {
                return null;
            }

            if (current is Microsoft.UI.Xaml.Controls.ScrollViewer inner && !ReferenceEquals(inner, own))
            {
                return inner;
            }
        }

        return null;
    }

    // 普通滚轮**整笔归适配器**：平台的滚动容器一次都不许滚画布，默认竖滚由这里在路由之后补上。
    // 订阅方置 PreventDefault 就是「这一笔不滚」，由他走 Scroller 决定往哪滚 —— 于是七家宿主是同一段代码。
    // Ctrl+滚轮那条缩放路走的是另一个处理器。
    private static void OnSurfaceWheel(SurfaceState state, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        var source = state.WheelElement ?? state.Host?.Handler?.PlatformView as Microsoft.UI.Xaml.UIElement;

        // 拦下平台那一手：置 Handled 之后 ScrollViewer 不再滚画布。取不到表面状态时也拦 ——
        // 滚轮归适配器这条不因为一次查找失败就把画布交回平台。
        e.Handled = true;

        if (state.Host is not { } host || source is null)
        {
            return;
        }

        // Ctrl+滚轮且开了缩放：这一笔是缩放的，转发与缩放都归 OnZoomWheelChanged（同样挂在这条冒泡路径上）。
        if (e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control) && GetZoomEnabled(host))
        {
            return;
        }

        // 这一家的 MouseWheelDelta 同时承载竖滚与横滚，方向由 IsHorizontalMouseWheel 分流
        // （横滚才写 DeltaX，否则零增量轴不许动 —— IWorkflowSurfaceScroller 的 remarks）。
        var properties = e.GetCurrentPoint(source).Properties;
        var horizontal = properties.IsHorizontalMouseWheel;
        var deltaX = horizontal ? properties.MouseWheelDelta : 0d;
        var deltaY = horizontal ? 0d : (double)properties.MouseWheelDelta;

        // 内层闸门：内层 ScrollViewer 挂在本层之下、已经先跑过。它沿这一笔方向还有余量 ⇒ 这一笔归它，
        // 别插手 —— 它自己那一滚已经落地，这里既不路由也不默认滚（到边时返回 false，于是由画布接）。
        if (InnerScrollViewerHasRoom(e.OriginalSource as Microsoft.UI.Xaml.DependencyObject, state, deltaX, deltaY))
        {
            return;
        }

        if (RouteSurfaceWheel(state, e, deltaX, deltaY)?.PreventDefault != true)
        {
            state.Scroller?.ScrollBy(deltaX, deltaY);
        }
    }
#endif

    // Slots are measured through the canvas translation; after a zoom commits, re-measure them so
    // link anchors follow the new ActualOffset/Scale instead of the pre-zoom visual.
    // Lives outside the WINDOWS block: SurfaceScroller.CenterOnAsync uses it on every target.
    private static void RefreshSlotLayouts(SurfaceState state)
    {
        if (state.Canvas is null)
        {
            return;
        }

        foreach (var child in state.Canvas.Children)
        {
            if (child is ContentView view && view.BindingContext is INodeComponent)
            {
                WorkflowSlotLayoutBehavior.Refresh(view);
            }
        }
    }

    // 画布滚动的宿主层：只报告当前读数、写偏移、让布局认下长大的范围。
    // 换算、夹取、居中都在 Core 的 SurfaceScrollerCore，本类不再保留第二份。
    // 最大滚动取画布模型（ActualSize − 视口）而非原生 ContentSize —— 后者滞后于异步 MAUI 布局；
    // Core 在 ExpandCanvas 后同步重读的因此不是陈旧范围。落点仍夹到实时原生范围，原生随后重测、内容跟上。
    private sealed class MauiSurfaceScrollHost : ISurfaceScrollHost
    {
        // 一格滚轮是 WHEEL_DELTA（120）；这家一格走 61.8 DIP（实测：一格 61.8、五格 309、十格 618）——
        // 复刻它，接管之后手感才不变（与 WPF 那边 48、Avalonia 那边 50、WinUI 那边 74 是同一件事）。
        private const double Notch = 120d;
        private const double PixelsPerNotch = 61.8d;

        private readonly SurfaceState state;

        public MauiSurfaceScrollHost(SurfaceState state) => this.state = state;

        public CanvasLayout? Layout
            => state.Host is { } host ? ResolveTreeViewModel(host, state)?.Layout : null;

        public double ViewportWidth => SafeViewport(state.ScrollViewer?.Width);

        public double ViewportHeight => SafeViewport(state.ScrollViewer?.Height);

        public double HorizontalOffset => ActualScroll(state).X;

        public double VerticalOffset => ActualScroll(state).Y;

        public double HorizontalMaximum => GetHorizontalScrollMaximum(state);

        public double VerticalMaximum => GetVerticalScrollMaximum(state);

        public SurfaceWheelProfile WheelProfile => SurfaceWheelProfile.FromPixels(Notch, PixelsPerNotch);

        public void ApplyOffset(double? horizontalOffset, double? verticalOffset)
        {
            if (state.ScrollViewer is not { } viewer) return;

            // 只写传进来的那几轴：零增量的另一轴不许被夹回范围。
            var x = horizontalOffset is { } hx
                ? WorkflowSurfaceMath.ClampValue(hx, 0d, GetNativeScrollMaximum(state, horizontal: true))
                : (double?)null;
            var y = verticalOffset is { } vy
                ? WorkflowSurfaceMath.ClampValue(vy, 0d, GetNativeScrollMaximum(state, horizontal: false))
                : (double?)null;
            WriteScroll(viewer, x, y);
        }

        public void ExpandCanvas()
        {
            // 画布元素（平移 + WidthRequest/HeightRequest）同步长大；最大滚动取自模型，Core 随后重读即是最新。
            if (state.Host is { } host)
            {
                ApplyLayout(host, state);
            }
        }
    }

    private static double SafeViewport(double? value)
        => value is { } dimension && double.IsFinite(dimension) && dimension > 0d ? dimension : 1d;

    // 落滚只写传入的那几轴：另一轴传 null，免得把它夹回范围里（零增量不许动那一轴）。
    private static void WriteScroll(ScrollView view, double? x, double? y)
    {
#if WINDOWS
        // 走原生 ChangeView，不用 MAUI 的 ScrollToAsync：后者会把滚动容器留在键盘焦点上，
        // 而焦点一旦离开工作流表面那棵子树，挂在交互源上的键盘钩子就整段收不到键（实测）。
        if (view.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.ScrollViewer native)
        {
            native.ChangeView(x, y, null, disableAnimation: true);
            return;
        }
#endif

        if (x is null && y is null) return;

        var scrollX = x ?? view.ScrollX;
        var scrollY = y ?? view.ScrollY;
        if (!double.IsFinite(scrollX) || !double.IsFinite(scrollY)) return;

        // 落滚会发 Scrolled → OnScrolled → Refresh，装饰块与虚拟化随之跟上（与平移同一条单写入者路径）。
        try
        {
            _ = view.ScrollToAsync(scrollX, scrollY, false);
        }
        catch (ObjectDisposedException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"[WorkflowSurfaceBehavior] Scroll error: {ex.Message}");
        }
    }

    /// <summary>
    /// Fire-and-forget recenter after a viewport-center zoom: sets the scroll so the world point
    /// <paramref name="worldX"/>/<paramref name="worldY"/> (the pivot the nodes just collapsed about)
    /// sits at the viewport center. Reads the native scroll and viewport AFTER yielding so MAUI's
    /// async layout has settled on the new scale/pivot.
    /// </summary>
    private static async void RecenterOnWorldPointAsync(ContentView host, SurfaceState state, double worldX, double worldY)
    {
        try
        {
            if (state.ScrollViewer is null)
            {
                return;
            }

            await Task.Yield();

            var viewModel = ResolveTreeViewModel(host, state);
            if (viewModel is null)
            {
                return;
            }

            // 深度放大把负向内容折叠到 w/Scale，固定的 NegativeOffset（== ActualOffset）在某个比例以下就盖不住它 —— 内容跑出左/上可滚动区、连线在那里被截断。
            // 先扩大覆盖（单调，只有正向内容时无事），下面的 PivotCenterScroll 才能读到新的 ActualOffset，重居中正好平移增长量。
            if (WorkflowSurfaceMath.EnsureNegativeCover(viewModel))
            {
                // 覆盖让模型 ActualOffset/ActualSize 长大了；要在读取下面的原生滚动最大值之前把画布元素（平移 + WidthRequest）推到新值 ——
                // 否则 GetHorizontalScrollMaximum 还是覆盖前的范围，夹取落短，长出来的负向内容够不着（左/上截断迟一格）。
                ApplyLayout(host, state);
                await Task.Yield(); // let MAUI's async native extent re-measure against the grown canvas
            }

            var svW = double.IsNaN(state.ScrollViewer.Width) ? 1 : state.ScrollViewer.Width;
            var svH = double.IsNaN(state.ScrollViewer.Height) ? 1 : state.ScrollViewer.Height;
            var (tx, ty) = WorkflowSurfaceMath.PivotCenterScroll(worldX, worldY, viewModel.Layout, svW, svH);
            // 越界扩展画布让枢轴总能到达；单纯夹取会把枢轴推离中心，下一次滚轮又把这个漂移当成抖动重捕。
            _ = WorkflowSurfaceMath.ClampScrollOffset(tx, GetHorizontalScrollMaximum(state), viewModel.Layout, horizontal: true);
            _ = WorkflowSurfaceMath.ClampScrollOffset(ty, GetVerticalScrollMaximum(state), viewModel.Layout, horizontal: false);
            tx = WorkflowSurfaceMath.ClampValue(tx, 0, GetHorizontalScrollMaximum(state));
            ty = WorkflowSurfaceMath.ClampValue(ty, 0, GetVerticalScrollMaximum(state));

            if (!double.IsFinite(tx)) tx = 0;
            if (!double.IsFinite(ty)) ty = 0;

            if (Math.Abs(state.ScrollViewer.ScrollX - tx) > 0.5
                || Math.Abs(state.ScrollViewer.ScrollY - ty) > 0.5)
            {
                await state.ScrollViewer.ScrollToAsync(tx, ty, false);
            }

            UpdateVisibleRegion(host, state);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WorkflowSurfaceBehavior] RecenterAfterZoom error: {ex.Message}");
        }
    }

    private static void OnPinchUpdated(object? sender, PinchGestureUpdatedEventArgs e)
    {
        if (sender is not BindableObject bindable)
        {
            return;
        }

        var host = FindAncestorContentView(bindable);
        if (host is null || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        var tree = ResolveTreeViewModel(host, state);
        if (tree is null)
        {
            return;
        }

        switch (e.Status)
        {
            case GestureStatus.Started:
                state.ZoomStartScale = tree.Layout.Scale.Horizontal;
                break;
            case GestureStatus.Running:
                var factor = Math.Max(0.1, Math.Min(10, state.ZoomStartScale * e.Scale));
                var layout = tree.Layout;
                if (layout.ZoomCenter == ZoomCenter.ViewportCenter && state.ScrollViewer is { } sv)
                {
                    var (wx, wy) = WorkflowSurfaceMath.WorldAtViewportCenter(
                        sv.ScrollX, sv.ScrollY, sv.Width, sv.Height, layout);
                    layout.CollapsePivot = new Anchor(wx, wy, 0);
                    layout.Scale = new Scale(factor, factor);
                    RecenterOnWorldPointAsync(host, state, wx, wy);
                }
                else
                {
                    layout.Scale = new Scale(factor, factor);
                    // 与滚轮路径同样的世界原点重应用：深度放大把内容折叠越过固定 NegativeOffset 时扩大覆盖，再把新范围推出去。
                    if (WorkflowSurfaceMath.EnsureNegativeCover(tree))
                    {
                        ApplyLayout(host, state);
                        UpdateVisibleRegion(host, state);
                    }
                }
                break;
        }
    }

    private static void UpdateLayoutSubscription(ContentView control, SurfaceState state)
    {
        UnsubscribeLayout(state);

        var tree = ResolveTreeViewModel(control, state);
        if (tree is null || tree.Layout is not INotifyPropertyChanged notifier)
        {
            return;
        }

        state.LayoutNotifier = notifier;
        state.LayoutChangedHandler = (_, e) =>
        {
            // 只对 OriginSize 变化反应（它可能在滚动/平移之外发生，如 AdaptTo、程序化改尺寸）。平移期间 PositiveOffset/NegativeOffset 每帧都变，
            // 但 ApplyPanAsync 已直接调 ApplyLayout + UpdateVisibleRegion 处理；在这里再反应会让每帧平移的工作量翻三倍
            // （LayoutChangedHandler 先发，ScrollToAsync 又触发 OnScrolled），造成级联减速。ViewportOffset 也过滤掉，
            // 避免 ApplyVisibleRegion 写 ViewportOffset 又触发一次 Refresh 的循环。
            if (e.PropertyName is nameof(CanvasLayout.OriginSize))
            {
                Refresh(control);
            }
        };
        notifier.PropertyChanged += state.LayoutChangedHandler;
    }

    private static void UnsubscribeLayout(SurfaceState state)
    {
        if (state.LayoutNotifier is not null && state.LayoutChangedHandler is not null)
        {
            state.LayoutNotifier.PropertyChanged -= state.LayoutChangedHandler;
            state.LayoutNotifier = null;
            state.LayoutChangedHandler = null;
        }
    }

    private static void OnCanvasChildAdded(object? sender, ElementEventArgs e)
    {
        if (sender is not AbsoluteLayout canvas)
        {
            return;
        }

        if (e.Element is ContentView child)
        {
            WorkflowSlotLayoutBehavior.Refresh(child);
        }

        var host = FindAncestorContentView(canvas);
        if (host is not null)
        {
            MainThread.BeginInvokeOnMainThread(() => Refresh(host));
        }
    }

    private static void OnCanvasChildRemoved(object? sender, ElementEventArgs e)
    {
        if (sender is AbsoluteLayout canvas && FindAncestorContentView(canvas) is { } host)
        {
            MainThread.BeginInvokeOnMainThread(() => Refresh(host));
        }
    }

    private static ContentView? FindAncestorContentView(BindableObject bindable)
    {
        Element? current = bindable as Element;
        while (current is not null)
        {
            if (current is ContentView contentView && GetIsEnabled(contentView))
            {
                return contentView;
            }

            current = current.Parent;
        }

        return null;
    }

    private static void OnScrolled(object? sender, ScrolledEventArgs e)
    {
        if (sender is not ScrollView viewer)
        {
            return;
        }

        var host = FindAncestorContentView(viewer);
        if (host is null)
        {
            return;
        }

        var state = (SurfaceState?)host.GetValue(StateProperty);
        if (state is null)
        {
            return;
        }

        // 关键：平移期间不要压制 Scrolled。MAUI 每次原生 ViewChanged（中间 + 最终）都会发它，ScrollX/ScrollY 就是那一刻的原生偏移 —— 唯一可信的位置。
        // ScrollToAsync 是即发即忘的 ChangeView，可能没落到请求目标（从不保证命中），Windows 上原生 ScrollViewer 的 manipulation 还会自己移动内容。
        // 压制 Scrolled 曾让装饰块在拖拽中冻在请求目标上，释放后原生落到别处、装饰块就猛地一跳 —— 释放跳变。
        //
        // 但也不能逐次 Refresh：MAUI 的 ViewChanged 先写 VerticalOffset、再写 HorizontalOffset，各发一次 Scrolled，
        // 两次之间 ScrollX/Y 只更新了一轴。逐次 Refresh 会让装饰块/缩略图先只动 Y、再只动 X（实测 X/Y 分帧到达）。
        // 合并到下一轮 UI 派发，读到的两轴都已是最终原生值；事件本身一个都不丢。
        if (state.IsScrollRefreshQueued) return;
        state.IsScrollRefreshQueued = true;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            state.IsScrollRefreshQueued = false;
            if (!GetIsEnabled(host)
                || host.GetValue(StateProperty) is not SurfaceState currentState
                || !ReferenceEquals(currentState, state))
            {
                return;
            }

            Refresh(host);
        });
    }

    private static void OnScrollViewerSizeChanged(object? sender, EventArgs e)
    {
        if (sender is ScrollView viewer)
        {
            var host = FindAncestorContentView(viewer);
            if (host is not null)
            {
                Refresh(host);
            }
        }
    }

    /// <summary>
    /// On Windows the native ScrollViewer must be a PASSIVE receiver of ChangeView only. MAUI's
    /// pan recognizer drives the surface through native manipulation events (ManipulationMode 35
    /// on the pointer-press source), and the nested ScrollViewer — a manipulation-capable control
    /// with the default <c>ManipulationMode.System</c> — would otherwise claim the manipulation
    /// as its container and scroll the content itself, with inertia. It then fights our
    /// programmatic ChangeView calls, and on pointer release its manipulation completes and
    /// applies its OWN accumulated offset — the post-release content jump we chased during
    /// the release-pan investigation.
    ///
    /// We demote it to a passive MANUAL container instead: <c>ManipulationMode</c> to the same
    /// TranslateX|TranslateY|Scale value MAUI uses on gesture containers. A non-<c>System</c>
    /// mode stops the ScrollViewer from claiming the gesture for its own scrolling, so ChangeView
    /// is the sole scroll driver (the same model the WinUI adapter uses). The manipulation still
    /// initiates on this control (it is the nearest non-<c>None</c> ancestor of the canvas) and
    /// bubbles to the parent's handlers, which is how the pan keeps working.
    ///
    /// IMPORTANT: do NOT use <c>ManipulationModes.None</c> here. None disables manipulation for
    /// the element AND its entire subtree, so no manipulation ever initiates inside the canvas —
    /// the pan stops working entirely (observed regression).
    /// </summary>
    private static void OnScrollViewerHandlerChanged(object? sender, EventArgs e)
    {
        if (sender is not ScrollView viewer)
        {
            return;
        }
#if WINDOWS
        if (viewer.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.ScrollViewer sv)
        {
            sv.IsScrollInertiaEnabled = false;
            // None，而不是「去掉 System 再给三个轴」：TranslateX/TranslateY 正是 ScrollViewer
            // 用来做操纵滚动的那两个轴，留着它们它就还是第二个滚动驱动者，并在松手时把累积量补上
            // （实测 423→186，60ms 后）。平移已经改走指针事件、不再需要任何 manipulation，
            // 所以这里可以彻底关掉 —— 早先「None 会让平移失灵」的结论只对「平移仍靠 manipulation」
            // 那套成立。ChangeView 是程序化的，不受 ManipulationMode 影响。
            sv.ManipulationMode = Microsoft.UI.Xaml.Input.ManipulationModes.None;
        }
#endif
    }

    private const string RulerOverlayPartName = "PART_RulerOverlay";

    // 刻度层由适配器在装饰器视觉树里按约定 ClassId 找出，挂进 ScrollViewer 内容层：
    // MAUI 各平台的原生滚动条都画在滚动内容之上，内容里的一块视口大小、按滚动偏移反向平移的图层
    // 因此位于画布内容之上、滚动条之下。不依赖平台原生滚动条节点（Android/iOS 的滚动条不是可视树节点）。
    private static void EnsureRulerOverlayHosted(SurfaceState state)
    {
        var viewer = state.ScrollViewer;
        var decorator = state.GridDecorator;
        var overlay = state.RulerOverlay;

        if (state.RulerOverlayHost is { } activeHost
            && (overlay is null
                || !ReferenceEquals(state.RulerOverlayViewer, viewer)
                || !ReferenceEquals(state.RulerOverlayDecorator, decorator)
                || !ReferenceEquals(viewer?.Content, activeHost)))
        {
            DetachRulerOverlay(state);
            overlay = null;
        }

        if (overlay is null && viewer is not null && decorator is not null)
        {
            overlay = FindRulerOverlay(state, decorator);
        }

        if (viewer is null || overlay is null)
        {
            return;
        }

        if (state.RulerOverlayHost is not null)
        {
            PinRulerOverlay(state, viewer, overlay);
            return;
        }

        if (viewer.Content is not View content || ReferenceEquals(content, overlay))
        {
            return;
        }

        if (!TryDetachViewFromParent(overlay))
        {
            return;
        }

        var host = new Grid();
        viewer.Content = null;
        host.Children.Add(content);
        host.Children.Add(overlay);
        viewer.Content = host;

        state.RulerOverlay = overlay;
        state.RulerOverlayHost = host;
        state.RulerOverlayContent = content;
        state.RulerOverlayViewer = viewer;
        state.RulerOverlayDecorator = decorator;
        state.RulerOverlaySavedWidth = overlay.WidthRequest;
        state.RulerOverlaySavedHeight = overlay.HeightRequest;
        state.RulerOverlaySavedTranslationX = overlay.TranslationX;
        state.RulerOverlaySavedTranslationY = overlay.TranslationY;
        state.RulerOverlaySavedHorizontal = overlay.HorizontalOptions;
        state.RulerOverlaySavedVertical = overlay.VerticalOptions;
        state.RulerOverlaySavedZIndex = overlay.ZIndex;
        state.RulerOverlaySavedInputTransparent = overlay.InputTransparent;
        overlay.InputTransparent = true;
        overlay.HorizontalOptions = LayoutOptions.Start;
        overlay.VerticalOptions = LayoutOptions.Start;
        overlay.ZIndex = 1;
        PinRulerOverlay(state, viewer, overlay);
    }

    private static View? FindRulerOverlay(SurfaceState state, View decorator)
        => FindRulerOverlayIn(state, decorator);

    private static View? FindRulerOverlayIn(SurfaceState state, IVisualTreeElement node)
    {
        foreach (var child in node.GetVisualChildren())
        {
            if (child is Element element && ReferenceEquals(element, state.Canvas))
            {
                continue;
            }

            if (child is Element marked
                && string.Equals(marked.ClassId, RulerOverlayPartName, StringComparison.Ordinal)
                && marked is View view)
            {
                return view;
            }

            if (child is IVisualTreeElement visual && FindRulerOverlayIn(state, visual) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    // 视口尺寸取 ScrollView 自身（不取画布），位置按滚动偏移在内容坐标系里反向平移。
    private static void PinRulerOverlay(SurfaceState state, ScrollView viewer, View ruler)
    {
        var width = viewer.Width;
        var height = viewer.Height;
        if (!double.IsFinite(width) || width <= 0d || !double.IsFinite(height) || height <= 0d)
        {
            return;
        }

        if (Math.Abs(ruler.WidthRequest - width) > 0.5d)
        {
            ruler.WidthRequest = width;
        }

        if (Math.Abs(ruler.HeightRequest - height) > 0.5d)
        {
            ruler.HeightRequest = height;
        }

        var (scrollX, scrollY) = ActualScroll(state);
        if (Math.Abs(ruler.TranslationX - scrollX) > 0.25d)
        {
            ruler.TranslationX = scrollX;
        }

        if (Math.Abs(ruler.TranslationY - scrollY) > 0.25d)
        {
            ruler.TranslationY = scrollY;
        }
    }

    private static void DetachRulerOverlay(SurfaceState state)
    {
        var host = state.RulerOverlayHost;
        if (host is null)
        {
            return;
        }

        var viewer = state.RulerOverlayViewer;
        var content = state.RulerOverlayContent;
        var ruler = state.RulerOverlay;
        var decorator = state.RulerOverlayDecorator;

        if (viewer is not null && ReferenceEquals(viewer.Content, host))
        {
            if (content is not null)
            {
                host.Children.Remove(content);
                viewer.Content = content;
            }
            else
            {
                viewer.Content = null;
            }
        }
        else if (viewer is not null && viewer.Content is null
                 && content is not null && ReferenceEquals(content.Parent, host))
        {
            // 宿主布局被外部替换后内容仍扣在包装 Grid 里：至少把原内容还回 ScrollView。
            host.Children.Remove(content);
            viewer.Content = content;
        }

        if (ruler is not null)
        {
            if (ReferenceEquals(ruler.Parent, host))
            {
                host.Children.Remove(ruler);
            }

            ruler.WidthRequest = state.RulerOverlaySavedWidth;
            ruler.HeightRequest = state.RulerOverlaySavedHeight;
            ruler.TranslationX = state.RulerOverlaySavedTranslationX;
            ruler.TranslationY = state.RulerOverlaySavedTranslationY;
            ruler.HorizontalOptions = state.RulerOverlaySavedHorizontal;
            ruler.VerticalOptions = state.RulerOverlaySavedVertical;
            ruler.ZIndex = state.RulerOverlaySavedZIndex;
            ruler.InputTransparent = state.RulerOverlaySavedInputTransparent;

            if (decorator is Layout layout)
            {
                if (!ReferenceEquals(ruler.Parent, layout))
                {
                    TryDetachViewFromParent(ruler);
                    layout.Children.Add(ruler);
                }
            }
            else if (decorator is ContentView contentView && contentView.Content is null)
            {
                TryDetachViewFromParent(ruler);
                contentView.Content = ruler;
            }
        }

        state.RulerOverlayHost = null;
        state.RulerOverlayContent = null;
        state.RulerOverlayViewer = null;
        state.RulerOverlayDecorator = null;
        state.RulerOverlay = null;
    }

    private static bool TryDetachViewFromParent(View view)
    {
        switch (view.Parent)
        {
            case null:
                return true;
            case Layout layout:
                return layout.Children.Remove(view);
            case ContentView contentView when ReferenceEquals(contentView.Content, view):
                contentView.Content = null;
                return true;
            case ContentPage page when ReferenceEquals(page.Content, view):
                page.Content = null;
                return true;
            default:
                return false;
        }
    }

    private static void ApplyLayout(ContentView host, SurfaceState state)
    {
        var viewModel = ResolveTreeViewModel(host, state);
        if (viewModel is null || state.Canvas is null)
        {
            return;
        }

        var actualOffset = viewModel.Layout.ActualOffset;
        var actualSize = viewModel.Layout.ActualSize;

        state.Canvas.Margin = new Thickness(0);
        // 画布级 TranslationX 同时移动所有子元素，节点、连线、网格每帧完全同步；逐子元素 TranslationX（以前试过）会让装饰更新与子元素变换帧级不同步。
        // WidthRequest 在同一次调用里由模型数据直接设（不用会引入异步延迟的 XAML 绑定），避免当初推动逐子元素实验的裁剪问题。
        state.Canvas.TranslationX = actualOffset.Horizontal;
        state.Canvas.TranslationY = actualOffset.Vertical;

        if (state.Canvas.WidthRequest < actualSize.Width ||
            double.IsNaN(state.Canvas.WidthRequest))
            state.Canvas.WidthRequest = Math.Max(1, actualSize.Width);
        if (state.Canvas.HeightRequest < actualSize.Height ||
            double.IsNaN(state.Canvas.HeightRequest))
            state.Canvas.HeightRequest = Math.Max(1, actualSize.Height);

        // 装饰块/缩略图偏移是视口数据，每次 Refresh 都从 ScrollX（最近一次 ViewChanged 的原生偏移）写，平移期间也写，网格与内容因此不会分家。
        // 装饰块会合并重绘（ScheduleInvalidate），本 Refresh 稍后 ApplyVisibleRegion 的第二次写是免费的。
        if (state.ScrollViewer is not null)
        {
            PushDecorators(state, viewModel);
        }
    }

    private static async void OnPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        try
        {
            if (sender is not BindableObject bindable)
            {
                return;
            }

            var host = FindAncestorContentView(bindable);
            if (host is null || host.GetValue(StateProperty) is not SurfaceState state || state.ScrollViewer is null)
            {
                return;
            }

            switch (e.StatusType)
            {
                case GestureStatus.Started:
                    // 把平移锚在当前滚动 + 指针位置；每次 Running 从这个锚绝对地算目标（WPF/缩略图风格），而不是累加逐增量差 —— 夹取过的 ScrollToAsync 一旦没落到请求偏移就会漂移。
                    state.PanAccumulatedX = state.ScrollViewer.ScrollX;
                    state.PanAccumulatedY = state.ScrollViewer.ScrollY;
                    state.PanAnchorTotalX = e.TotalX;
                    state.PanAnchorTotalY = e.TotalY;
                    state.PanGestureActive = true;
                    // 这一笔的否决由别人转发时给出：本家没有隧道路由相，链接层挂在交互源上的按下转发
                    // 在平台手势之前跑完，句柄现成（见 RouteComponentPress）。手势这里没有可转发的东西
                    // —— PanUpdated 不给指针位置，转发一笔没有位置的按下只会让宿主听见一笔假的。
                    state.PanPrevented = ResolveTreeViewModel(host, state) is { } startedTree
                        && PeekRoutedPress(startedTree)?.PreventDefault == true;
                    break;
                case GestureStatus.Running:
                    if (state.PanPrevented)
                    {
                        break;
                    }

                    if (WorkflowNodeDragBehavior.IsDraggingNode || WorkflowSlotConnectionBehavior.IsDraggingConnection)
                    {
                        // 节点/连线拖拽压制画布平移期间，把锚点贴在当前滚动 + 指针上；这样拖拽在手势中途结束、平移恢复时是从当前位置继续，而不是跳过一段节点拖拽的指针距离。
                        state.PanAccumulatedX = state.ScrollViewer.ScrollX;
                        state.PanAccumulatedY = state.ScrollViewer.ScrollY;
                        state.PanAnchorTotalX = e.TotalX;
                        state.PanAnchorTotalY = e.TotalY;
                        break;
                    }

                    await ApplyPanAsync(host, state, e);
                    break;
                case GestureStatus.Canceled:
                case GestureStatus.Completed:
                    {
                        EndPanCancellation(state);
                        ClearPanPrefetch(state);
                        state.PanGestureActive = false;
                        state.PanPrevented = false;
                        state.PanAccumulatedX = state.ScrollViewer.ScrollX;
                        state.PanAccumulatedY = state.ScrollViewer.ScrollY;
                        // 不强制收尾：最后一次 ChangeView 落地会发 Scrolled → OnScrolled → Refresh，从稳定的原生偏移写装饰块。OnScrolled 现在是唯一的装饰写入者、直接读 ScrollX（原生真相），丢掉标记是安全的。
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WorkflowSurfaceBehavior] Pan error: {ex.Message}");
        }
    }

    private static async Task ApplyPanAsync(ContentView host, SurfaceState state, PanUpdatedEventArgs e)
    {
        // 从平移锚得到绝对目标 —— 与 WPF 同一套算法（起始偏移 + 锚点以来的指针位移）。每帧读实际 ScrollX 曾导致回闪；累加逐增量偏移曾导致抖动（被夹取的 ScrollToAsync 让记账偏离真实位置，内容先粘住再跳）。
        // 锚只在 Started、节点拖拽压制、以及下面的边缘重锚时移动，所以永不累积误差。
        await ApplyPanTargetAsync(
            host, state,
            state.PanAccumulatedX - (e.TotalX - state.PanAnchorTotalX),
            state.PanAccumulatedY - (e.TotalY - state.PanAnchorTotalY),
            e.TotalX, e.TotalY);
    }

    /// <summary>
    /// Applies an absolute pan target. Shared by the gesture path (non-Windows) and the native
    /// pointer path (Windows) — both end up with "where should the offset be" and "how far has the
    /// pointer travelled from the anchor", which is all this needs.
    /// </summary>
#if WINDOWS
    private static readonly Dictionary<Microsoft.UI.Xaml.UIElement, SurfaceState> PlatformPanStates = [];
    private static readonly Microsoft.UI.Xaml.Input.PointerEventHandler PanPressedHandler = OnPlatformPanPressed;
    private static readonly Microsoft.UI.Xaml.Input.PointerEventHandler PanMovedHandler = OnPlatformPanMoved;
    private static readonly Microsoft.UI.Xaml.Input.PointerEventHandler PanReleasedHandler = OnPlatformPanReleased;
    private static readonly Microsoft.UI.Xaml.Input.PointerEventHandler PanCaptureLostHandler = OnPlatformPanCaptureLost;

    /// <summary>Press-source views that belong to a surface, so the handler can find its state.
    /// The state lives on the host <c>ContentView</c>, NOT on the press source — reading
    /// <c>StateProperty</c> off the press source always yields null.</summary>
    private static readonly Dictionary<View, SurfaceState> PlatformPanHosts = [];

    private static void OnPointerPressSourceHandlerChanged(object? sender, EventArgs e)
    {
        if (sender is View view)
        {
            HookPlatformPan(view);
        }
    }

    private static void HookPlatformPan(View view)
    {
        if (!PlatformPanHosts.TryGetValue(view, out var state))
        {
            return;
        }

        UnhookPlatformPan(state);

        if (view.Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement element)
        {
            return;
        }

        // handledEventsToo: the scroll presenter handles the press first when the pointer is over the
        // canvas, and a CLR `+=` handler would then never run — the whole viewport looked unpannable.
        element.AddHandler(Microsoft.UI.Xaml.UIElement.PointerPressedEvent, PanPressedHandler, true);
        element.AddHandler(Microsoft.UI.Xaml.UIElement.PointerMovedEvent, PanMovedHandler, true);
        element.AddHandler(Microsoft.UI.Xaml.UIElement.PointerReleasedEvent, PanReleasedHandler, true);
        element.AddHandler(Microsoft.UI.Xaml.UIElement.PointerCaptureLostEvent, PanCaptureLostHandler, true);
        PlatformPanStates[element] = state;
        state.PlatformPressSource = element;
    }

    private static void UnhookPlatformPan(SurfaceState state)
    {
        if (state.PlatformPressSource is null)
        {
            return;
        }

        state.PlatformPressSource.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerPressedEvent, PanPressedHandler);
        state.PlatformPressSource.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerMovedEvent, PanMovedHandler);
        state.PlatformPressSource.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerReleasedEvent, PanReleasedHandler);
        state.PlatformPressSource.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerCaptureLostEvent, PanCaptureLostHandler);
        PlatformPanStates.Remove(state.PlatformPressSource);
        state.PlatformPressSource = null;
    }

    private static void OnPlatformPanPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is not Microsoft.UI.Xaml.UIElement element
            || !PlatformPanStates.TryGetValue(element, out var state)
            || state.ScrollViewer is null)
        {
            return;
        }

        var point = e.GetCurrentPoint(null);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        // 拖动原生滚动条：句柄用 handledEventsToo 挂上，滚动条按下也会冒泡到这里；捕获指针会把它从拇指上抢走。
        if (IsScrollBarPress(e.OriginalSource as Microsoft.UI.Xaml.DependencyObject))
        {
            state.PointerPanActive = false;
            return;
        }

        // 按钮、输入框、下拉框自己处理按下；再捕获指针会把 Picker/ComboBox 的弹层抢没了。
        if (IsInteractiveSource(e.OriginalSource as Microsoft.UI.Xaml.DependencyObject))
        {
            state.PointerPanActive = false;
            return;
        }

        // 节点/插槽拖拽优先：按下落在它们身上时画布不动
        if (WorkflowNodeDragBehavior.IsDraggingNode || WorkflowSlotConnectionBehavior.IsDraggingConnection)
        {
            state.PointerPanActive = false;
            return;
        }

        // 这一笔由表面自己转发（与别家的表面同一手）：本家没有隧道路由相，链接层挂在交互源上的按下
        // 转发比这里晚，句柄只能在这里现做。订阅者置 PreventDefault 就是「这一次别平移」—— 连指针
        // 捕获都不做，那一笔要走的定制（宿主自己的拖拽）才拿得到指针。
        if (RouteSurfacePress(state, e)?.PreventDefault == true)
        {
            state.PointerPanActive = false;
            return;
        }

        state.PanAccumulatedX = state.ScrollViewer.ScrollX;
        state.PanAccumulatedY = state.ScrollViewer.ScrollY;
        // 锚与手势路径同形：PanAnchorTotal* 是锚点处的累计指针位移，这里为零，因为指针锚就是这一点。
        state.PanAnchorTotalX = 0;
        state.PanAnchorTotalY = 0;
        state.PointerAnchorX = point.Position.X;
        state.PointerAnchorY = point.Position.Y;
        state.PointerPanActive = true;
        state.PanGestureActive = true;
        element.CapturePointer(e.Pointer);
    }

    private static async void OnPlatformPanMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        try
        {
            if (sender is not Microsoft.UI.Xaml.UIElement element
                || !PlatformPanStates.TryGetValue(element, out var state)
                || !state.PointerPanActive
                || state.ScrollViewer is null
                || state.Host is null)
            {
                return;
            }

            var point = e.GetCurrentPoint(null);
            if (!point.Properties.IsLeftButtonPressed)
            {
                EndPlatformPan(state, element, e);
                return;
            }

            if (WorkflowNodeDragBehavior.IsDraggingNode || WorkflowSlotConnectionBehavior.IsDraggingConnection)
            {
                // 拖节点那一段画布不跟着走；把锚点贴到当前位置，手势结束时才不会补跳一段
                state.PanAccumulatedX = state.ScrollViewer.ScrollX;
                state.PanAccumulatedY = state.ScrollViewer.ScrollY;
                state.PanAnchorTotalX = 0;
                state.PanAnchorTotalY = 0;
                state.PointerAnchorX = point.Position.X;
                state.PointerAnchorY = point.Position.Y;
                return;
            }

            var totalX = point.Position.X - state.PointerAnchorX;
            var totalY = point.Position.Y - state.PointerAnchorY;

            // 与手势路径同形：Core 在越界时重锚 PanAnchorTotal*，若目标写成 anchor - total 就会在之后每一帧重复加上位移。
            await ApplyPanTargetAsync(
                state.Host, state,
                state.PanAccumulatedX - (totalX - state.PanAnchorTotalX),
                state.PanAccumulatedY - (totalY - state.PanAnchorTotalY),
                totalX, totalY);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WorkflowSurfaceBehavior] Pointer pan error: {ex.Message}");
        }
    }

    private static void OnPlatformPanReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is Microsoft.UI.Xaml.UIElement element
            && PlatformPanStates.TryGetValue(element, out var state))
        {
            EndPlatformPan(state, element, e);
        }
    }

    private static void OnPlatformPanCaptureLost(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is Microsoft.UI.Xaml.UIElement element
            && PlatformPanStates.TryGetValue(element, out var state))
        {
            Settle(state);
        }
    }

    private static void EndPlatformPan(
        SurfaceState state, Microsoft.UI.Xaml.UIElement element, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!state.PointerPanActive)
        {
            return;
        }

        Settle(state);
        element.ReleasePointerCapture(e.Pointer);
    }

    private static void Settle(SurfaceState state)
    {
        state.PointerPanActive = false;
        state.PanGestureActive = false;
        EndPanCancellation(state);
        ClearPanPrefetch(state);

        if (state.ScrollViewer is not null)
        {
            state.PanAccumulatedX = state.ScrollViewer.ScrollX;
            state.PanAccumulatedY = state.ScrollViewer.ScrollY;
        }
    }

    // 表面自己那一笔输入的落点：指针在画布元素里的坐标 —— 画布就摆在 Ruler + ContentOffset −
    // ScrollOffset 处（见链接层的类文档），所以这就是链接层那个 canvas-local 帧，两条路的句柄才指着
    // 同一处。量不到画布元素或树时返回 null：把这一笔让给链接层（它挂得更外，照样会转发）。
    private static (ITreeComponent Tree, VisualElement Canvas, Point Point)? ResolveSurfaceInput(
        SurfaceState state, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (state.Host is not { } host
            || state.Canvas is not { } canvas
            || canvas.Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement canvasElement
            || ResolveTreeViewModel(host, state) is not { } tree)
        {
            return null;
        }

        var point = e.GetCurrentPoint(canvasElement).Position;
        return (tree, canvas, new Point(point.X, point.Y));
    }

    private static bool IsInteractiveSource(Microsoft.UI.Xaml.DependencyObject? source)
    {
        for (var current = source; current is not null;)
        {
            if (current is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase
                or Microsoft.UI.Xaml.Controls.TextBox
                or Microsoft.UI.Xaml.Controls.RichEditBox
                or Microsoft.UI.Xaml.Controls.PasswordBox
                or Microsoft.UI.Xaml.Controls.ComboBox
                or Microsoft.UI.Xaml.Controls.ToggleSwitch
                or Microsoft.UI.Xaml.Controls.Primitives.RangeBase
                or Microsoft.UI.Xaml.Controls.DatePicker
                or Microsoft.UI.Xaml.Controls.TimePicker)
            {
                return true;
            }

            current = current is Microsoft.UI.Xaml.UIElement
                ? Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current)
                : null;
        }

        return false;
    }

    private static bool IsScrollBarPress(Microsoft.UI.Xaml.DependencyObject? source)
    {
        for (var current = source; current is not null;)
        {
            if (current is Microsoft.UI.Xaml.Controls.Primitives.ScrollBar)
            {
                return true;
            }

            current = current is Microsoft.UI.Xaml.UIElement
                ? Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current)
                : null;
        }

        return false;
    }

    // 表面自己那一笔按下的转发。订阅者在画布或它命中的连线上置 PreventDefault 就是「这一次别平移」。
    private static WorkflowEventHandle? RouteSurfacePress(
        SurfaceState state, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (ResolveSurfaceInput(state, e) is not { } input)
        {
            return null;
        }

        return RoutePressOnce(input.Tree, () =>
        {
            var routed = WorkflowInput.For(input.Tree);
            var clickCount = state.ClickTracker.Next(input.Point.X, input.Point.Y, 0);
            return MauiInputMapper.Pressed(
                routed, input.Point.X, input.Point.Y, 0, input.Canvas,
                ResolveTarget(null, input.Tree, input.Point, routed.HitRadius),
                PlatformInput.ButtonsMask.Primary, e.KeyModifiers, clickCount);
        });
    }

    // 表面自己那一笔滚轮的转发。滚轮的两条路（链接层与 Ctrl+滚轮的缩放）共用它，见 RouteWheelOnce。
    private static WorkflowEventHandle? RouteSurfaceWheel(
        SurfaceState state, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e, double deltaX, double deltaY)
    {
        if (ResolveSurfaceInput(state, e) is not { } input)
        {
            return null;
        }

        return RouteWheelOnce(e, () =>
        {
            var routed = WorkflowInput.For(input.Tree);
            return MauiInputMapper.Wheel(
                routed, input.Point.X, input.Point.Y, 0, input.Canvas,
                ResolveTarget(null, input.Tree, input.Point, routed.HitRadius),
                e.KeyModifiers, deltaX, deltaY);
        });
    }
#endif

    private static async Task ApplyPanTargetAsync(
        ContentView host, SurfaceState state, double desiredX, double desiredY, double totalX, double totalY)
    {
        var viewModel = ResolveTreeViewModel(host, state);
        if (viewModel is null || state.ScrollViewer is null)
        {
            return;
        }

        // 一次平移序列只有一个 CTS：取消并重建会让每帧都分配一个（且从不释放）。
        // 旧帧的作废改由帧序号判定，CTS 只在序列收尾时取消/释放。
        state.PanCts ??= new CancellationTokenSource();
        var ct = state.PanCts.Token;
        var frameId = ++state.PanFrameId;

        // 绝对目标传来时已解析好（非 Windows 是手势增量，Windows 是原始指针位移）；下面全是共用的夹取/扩展/应用。
        var maxH = GetHorizontalScrollMaximum(state);
        var maxV = GetVerticalScrollMaximum(state);
        // layoutChanged = 目标偏移在任一轴越过 [0, max]，正好是 ClampScrollOffset（下面）扩展画布的时候；保留为适配器专属，下面的最大重算流程不变。
        var layoutChanged = desiredX < 0 || desiredX > maxH || desiredY < 0 || desiredY > maxV;

        // 平移到达边缘时扩展画布，扩展本就是正确行为（与 WPF 一致）。当初的崩溃源于级联：扩展 → Refresh → 再扩展；Refresh() 里的 IsRefreshing 防护打断这个循环。

        // ClampScrollOffset 把越界量写进 NegativeOffset（原点前）或 PositiveOffset（内容边缘外），并返回要应用的夹取偏移；阈值 0 = 总是扩展，与之前的内联分支一致。
        var newOffsetX = WorkflowSurfaceMath.ClampScrollOffset(
            desiredX, maxH, viewModel.Layout, horizontal: true, threshold: 0, extendRatio: WorkflowSurfaceMath.DefaultPanExtendRatio);
        var newOffsetY = WorkflowSurfaceMath.ClampScrollOffset(
            desiredY, maxV, viewModel.Layout, horizontal: false, threshold: 0, extendRatio: WorkflowSurfaceMath.DefaultPanExtendRatio);

        if (layoutChanged)
        {
            ApplyLayout(host, state);
            // 从模型重算最大值 —— 画布尺寸刚经 ApplyLayout 更新，但 MAUI 布局是异步的，ScrollViewer.ContentSize 还是旧的。
            maxH = GetHorizontalScrollMaximum(state);
            maxV = GetVerticalScrollMaximum(state);
        }

        // 防住异步布局期 ScrollViewer.Width/Height 的 NaN：Math.Max(0, NaN) = NaN，会让 ScrollToAsync 崩。
        if (!double.IsFinite(maxH)) maxH = 0;
        if (!double.IsFinite(maxV)) maxV = 0;

        // 用原生 ScrollViewer 范围而不是只凭模型来限制应用目标。越界时模型的 ActualSize（和画布 WidthRequest）同步长大，但原生内容异步重测，快速拖拽中原生范围可落后模型数千像素；
        // ChangeView 会夹到原生范围，基于模型的目标因此落不到原生边缘。若在模型边缘重锚，记账就跑到原生前面：内容钉在陈旧的原生边缘，等原生终于重测时一帧内前跳去追锚点。
        // 把应用目标夹到实时原生范围，每次 ChangeView 都精确落地，内容随重测平顺跟上（释放时也不会过冲）。
        var appliedOffsetX = WorkflowSurfaceMath.ClampValue(newOffsetX, 0, GetNativeScrollMaximum(state, horizontal: true));
        var appliedOffsetY = WorkflowSurfaceMath.ClampValue(newOffsetY, 0, GetNativeScrollMaximum(state, horizontal: false));

        if (layoutChanged)
        {
            // 在应用的（原生限定的）偏移处重锚 —— 绝不按模型边缘 —— 记账才正好落在内容本帧真正落地的位置。
            state.PanAccumulatedX = appliedOffsetX;
            state.PanAccumulatedY = appliedOffsetY;
            state.PanAnchorTotalX = totalX;
            state.PanAnchorTotalY = totalY;
        }

        // 装饰块不按请求目标写：ChangeView 即发即忘、可能落短（Windows 上原生 manipulation 还跟它抢），按请求目标写会让网格与内容脱节。
        // 原生 ViewChanged → Scrolled → OnScrolled → Refresh 路径每次移动都从实际落地位置写装饰块 —— 与平滑缩略图同一条单写入者路径。
        try
        {
            await state.ScrollViewer.ScrollToAsync(appliedOffsetX, appliedOffsetY, false);
        }
        catch (OperationCanceledException)
        {
            // 上一次滚动被更新的平移增量取代 —— 预期内。
            return;
        }

        if (frameId == state.PanFrameId && !ct.IsCancellationRequested)
        {
            var (scrollX, scrollY) = ActualScroll(state);
            var viewportWidth = state.ScrollViewer.Width;
            var viewportHeight = state.ScrollViewer.Height;
            if (IsUsableViewport(scrollX, scrollY, viewportWidth, viewportHeight))
            {
                viewModel.PrepareVirtualizePanPrefetch(scrollX, scrollY, viewportWidth, viewportHeight);
            }
            UpdateVisibleRegion(host, state);
        }
    }

    private static void ClearPanPrefetch(SurfaceState state)
    {
        if (state.Host is not { } host || ResolveTreeViewModel(host, state) is not { } tree)
        {
            return;
        }

        var viewport = tree.GetHelper().Viewport;
        if (!viewport.IsEmpty)
        {
            tree.ClearVirtualizePrefetch(viewport);
        }
    }



    private static double GetHorizontalScrollMaximum(SurfaceState state)
    {
        // 从布局模型算最大滚动：画布尺寸由 ViewModel 绑定（Layout.ActualSize）驱动，ScrollView 内容就是跟随该绑定的 AbsoluteLayout，所以 ActualSize − 视口宽就是正确的滚动范围。
        if (state.Host is null || state.ScrollViewer is null) return 0;
        var viewModel = ResolveTreeViewModel(state.Host, state);
        if (viewModel is null) return 0;
        var w = viewModel.Layout.ActualSize.Width - state.ScrollViewer.Width;
        return double.IsNaN(w) || w < 0 ? 0 : w;
    }

    private static double GetVerticalScrollMaximum(SurfaceState state)
    {
        if (state.Host is null || state.ScrollViewer is null) return 0;
        var viewModel = ResolveTreeViewModel(state.Host, state);
        if (viewModel is null) return 0;
        var h = viewModel.Layout.ActualSize.Height - state.ScrollViewer.Height;
        return double.IsNaN(h) || h < 0 ? 0 : h;
    }

    /// <summary>
    /// The scroll extent the native ScrollViewer will actually accept RIGHT NOW:
    /// <c>min(model extent, native Extent − viewport)</c>. On overscroll the model's
    /// <see cref="CanvasLayout.ActualSize"/> (and the canvas WidthRequest/HeightRequest set by
    /// <see cref="ApplyLayout"/>) grows synchronously while the native content re-measures
    /// asynchronously, so the native extent can lag the model by a lot during a fast drag.
    /// ChangeView clamps to the native extent, so this is the true ceiling for any applied
    /// target — a model-based ceiling lets the content pin at the stale native edge and then
    /// jump forward when the native catches up. Falls back to the model extent on non-Windows
    /// platforms (no ChangeView clamp desync there).
    /// </summary>
    private static double GetNativeScrollMaximum(SurfaceState state, bool horizontal)
    {
        var modelMax = horizontal ? GetHorizontalScrollMaximum(state) : GetVerticalScrollMaximum(state);
#if WINDOWS
        if (state.ScrollViewer?.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.ScrollViewer sv)
        {
            var extent = horizontal ? sv.ExtentWidth : sv.ExtentHeight;
            var viewport = horizontal ? sv.ViewportWidth : sv.ViewportHeight;
            if (double.IsFinite(extent) && double.IsFinite(viewport) && extent > 0 && viewport > 0)
            {
                var nativeMax = extent - viewport;
                if (double.IsFinite(nativeMax) && nativeMax >= 0)
                {
                    return Math.Min(modelMax, nativeMax);
                }
            }
        }
#endif
        return modelMax;
    }

    private static ITreeComponent? ResolveTreeViewModel(ContentView host, SurfaceState state)
        => host.BindingContext as ITreeComponent
            ?? state.Canvas?.BindingContext as ITreeComponent
            ?? state.ScrollViewer?.BindingContext as ITreeComponent
            ?? state.GridDecorator?.BindingContext as ITreeComponent
            ?? state.PointerPressSource?.BindingContext as ITreeComponent;

    private static void UpdateVisibleRegion(ContentView host, SurfaceState state)
    {
        if (state.IsVisibleRegionUpdateQueued)
        {
            return;
        }

        state.IsVisibleRegionUpdateQueued = true;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!GetIsEnabled(host)
                || host.GetValue(StateProperty) is not SurfaceState currentState
                || !ReferenceEquals(currentState, state))
            {
                return;
            }

            state.IsVisibleRegionUpdateQueued = false;
            ApplyVisibleRegion(host, state);
        });
    }

    private static void ApplyVisibleRegion(ContentView host, SurfaceState state)
    {
        var viewModel = ResolveTreeViewModel(host, state);
        if (viewModel is null || state.ScrollViewer is null)
        {
            return;
        }

        // 关键：ScrollToAsync 完成后，MAUI 异步布局趟中 ScrollViewer 尺寸与滚动位置仍可能是 NaN/零。NaN 会经 Viewport → Virtualize → 空间索引传播，清空所有 VisibleItems（连线永久消失）；C# 里 NaN <= 0 为假，Virtualize 的防护挡不住。
        // 关键：一律从 ScrollX 写 —— 最近一次 ViewChanged 的原生偏移，即内容真正所在处；ChangeView 落短时请求目标会与 ScrollX 不同，按请求目标写正是释放后网格猛跳回真实位置的原因。
        // 两轴必须来自同一帧的同一处真相；MAUI 的 ScrollX/Y 镜像会先写 Y、再写 X。
        var (scrollX, scrollY) = ActualScroll(state);
        var svW = state.ScrollViewer.Width;
        var svH = state.ScrollViewer.Height;

        if (!IsUsableViewport(scrollX, scrollY, svW, svH)
            || !double.IsFinite(viewModel.Layout.ActualOffset.Horizontal)
            || !double.IsFinite(viewModel.Layout.ActualOffset.Vertical))
        {
            return;
        }

        var metrics = ReadMetrics(state, viewModel, scrollX, scrollY, svW, svH);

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

    private static bool IsUsableViewport(double scrollX, double scrollY, double svW, double svH)
        => double.IsFinite(scrollX) && double.IsFinite(scrollY)
            && double.IsFinite(svW) && double.IsFinite(svH)
            && svW > 0 && svH > 0;

    // 装饰块/缩略图只吃视口读数，不含 Viewport 写入 —— ApplyLayout 在布局落定前也会调它。
    private static void PushDecorators(SurfaceState state, ITreeComponent viewModel)
    {
        if (state.ScrollViewer is null)
        {
            return;
        }

        var (scrollX, scrollY) = ActualScroll(state);
        var svW = SafeDimension(state.ScrollViewer.Width, 1d);
        var svH = SafeDimension(state.ScrollViewer.Height, 1d);
        var metrics = ReadMetrics(state, viewModel, scrollX, scrollY, svW, svH);

        if (state.GridDecorator is IWorkflowGridDecorator decorator)
        {
            SurfaceMetricsPush.PushGrid(metrics, decorator, viewModel);
        }

        if (state.MinimapOverlay is IWorkflowMinimapOverlay minimap)
        {
            SurfaceMetricsPush.PushMinimap(metrics, minimap, viewModel);
        }
    }

    // 平台读数 → Core 的快照。可用右/上/下边缘的减法在 SurfaceMetrics.Create 里，本类只报事实：
    // MAUI 的滚动条是覆盖式的，横竖都不占宽高，所以可用区就是浮层（或滚动视口）的整幅宽高。
    private static SurfaceMetrics ReadMetrics(
        SurfaceState state,
        ITreeComponent viewModel,
        double scrollX,
        double scrollY,
        double viewportWidth,
        double viewportHeight)
    {
        // 可用区取内容视口的整幅宽高：MAUI 的滚动条覆盖式，不占宽高。
        // 不能读 MinimapOverlay.Width/Height —— 同一趟布局里浮层排在 ScrollView 之后 arrange，
        // 表面在 ScrollView.SizeChanged 里刷新时读到的是上一次的尺寸，小地图会永远慢一次 resize。
        var surfaceWidth = SafeDimension(viewportWidth, 1d);
        var surfaceHeight = SafeDimension(viewportHeight, 1d);
        var rulerBand = state.GridDecorator is IWorkflowGridDecorator decorator
            ? Math.Max(0d, decorator.RulerBand)
            : 0d;
        var margin = state.MinimapOverlay is IWorkflowMinimapOverlay minimap
            ? Math.Max(0d, minimap.MinimapMargin)
            : 0d;

        return SurfaceMetrics.Create(
            scrollX,
            scrollY,
            viewModel.Layout.ActualOffset.Horizontal,
            viewModel.Layout.ActualOffset.Vertical,
            viewportWidth,
            viewportHeight,
            surfaceWidth,
            surfaceHeight,
            rulerBand,
            verticalScrollBarThickness: 0d,
            horizontalScrollBarThickness: 0d,
            margin);
    }

    private static double SafeDimension(double value, double fallback)
        => double.IsFinite(value) && value > 0d ? value : fallback;

    /// <summary>
    /// The scroll offsets both axes are actually at, read from the native viewer on Windows.
    /// MAUI's <c>ScrollViewHandler.ViewChanged</c> copies the viewer into <c>ScrollX</c> and
    /// <c>ScrollY</c> with two separate assignments (Vertical then Horizontal), so the managed
    /// mirror briefly holds one old axis and one new one. Reading the native offsets gives both
    /// axes of the same frame; otherwise the overlays visibly move X and Y on different frames.
    /// </summary>
    private static (double X, double Y) ActualScroll(SurfaceState state)
    {
        var x = state.ScrollViewer?.ScrollX ?? 0;
        var y = state.ScrollViewer?.ScrollY ?? 0;
#if WINDOWS
        if (state.ScrollViewer?.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.ScrollViewer native)
        {
            if (double.IsFinite(native.HorizontalOffset)) x = native.HorizontalOffset;
            if (double.IsFinite(native.VerticalOffset)) y = native.VerticalOffset;
        }
#endif
        return (double.IsNaN(x) ? 0 : x, double.IsNaN(y) ? 0 : y);
    }

    // 视口恢复的宿主层：延迟到布局落定后、检查仍然挂着、把恢复结果写进 ScrollView。
    private sealed class MauiViewportRestoreHost : ISurfaceViewportRestoreHost
    {
        private readonly ContentView host;
        private readonly SurfaceState state;

        public MauiViewportRestoreHost(ContentView host, SurfaceState state)
        {
            this.host = host;
            this.state = state;
        }

        // 视口尺寸还没落定时最大值是 0，恢复会被夹没；保留待恢复，下一趟 Refresh 再排。
        public bool IsRestoreEnabled
            => GetIsEnabled(host)
                && state.ScrollViewer is { } viewer
                && double.IsFinite(viewer.Width) && viewer.Width > 0d
                && double.IsFinite(viewer.Height) && viewer.Height > 0d;

        public double HorizontalMaximum => GetHorizontalScrollMaximum(state);

        public double VerticalMaximum => GetVerticalScrollMaximum(state);

        public void ApplyOffset(double horizontalOffset, double verticalOffset)
        {
            if (state.ScrollViewer is not { } viewer) return;

            WriteScroll(
                viewer,
                WorkflowSurfaceMath.ClampValue(horizontalOffset, 0d, GetNativeScrollMaximum(state, horizontal: true)),
                WorkflowSurfaceMath.ClampValue(verticalOffset, 0d, GetNativeScrollMaximum(state, horizontal: false)));
        }

        // 让出一拍等 ApplyLayout 引发的那趟 MAUI 布局落定，ActualOffset 与视口尺寸才是最终值。
        public void DeferRestore(Action restore)
        {
            host.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), () =>
            {
                try
                {
                    restore();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[WorkflowSurfaceBehavior] ScrollRestore error: {ex.Message}");
                }
            });
        }
    }

    // ── 组件自己转发输入（本家没有隧道路由相）────────────────────────────────────

    // 「这一笔输入已经路由过」的标记：本家没有隧道路由相，组件（节点/插槽）自己的处理器比链接层挂在
    // 交互源上的钩子更早跑（平台事件从命中元素往上冒泡，越深越早），所以句柄只能由先到者那次路由产出。
    // 同一笔再让后到者转发一次，宿主就会一笔听见两次，还会多收一对 Entered/Exited。
    // 按下的登记留到转发松手时才作废（平移在 Started 与第一帧读的是同一条），滚轮的由后到者读走。
    private static ITreeComponent? RoutedPressTree;
    private static bool RoutedPressRegistered;
    // 句柄不留在池里：租来的实例在下一次同类租借时会被改写。登记的是否决位的副本，
    // 因此 PeekRoutedPress 与后到的转发者读到的仍是这一笔按下当时的裁决。
    private static readonly WorkflowEventHandle RoutedPressMirror = new();
    // 滚轮的登记按**事件对象**认，不按树：一次物理滚轮必然是新实例，所以没有谁需要负责收尾，也漏不到
    // 下一笔。按树登记时，普通滚轮只有链接层一条来者，登记没人消费就留到下一笔上，那笔会被判成「已经
    // 路由过」而静默丢掉（实测：三格滚轮到得了订阅者的行数与格数对不上）。
    private static object? RoutedWheelEvent;
    private static bool RoutedWheelRegistered;
    private static readonly WorkflowEventHandle RoutedWheelMirror = new();

    // 组件把落在自己身上的一笔按下转发出去：目标就是它自己（沿视图的 BindingContext 链认，含自身）。
    // 于是 WorkflowInput.Chain 里 slot → node → tree 那条链走得到 —— 只认连线的路由永远只答「连线或
    // 空白」，那两级是死代码。订阅者在组件自己的 WfInput.InputRelay 上置 PreventDefault，就是「这一次别拖 / 别连」。
    // pointerInCanvas 是画布坐标系里的指针位置；量不到（非 Windows 的 Pan 手势不给位置）就退回组件
    // 自己的锚点。返回 null 表示找不到表面或树，调用方按「没人否决」继续。
    internal static WorkflowEventHandle? RouteComponentPress(View source, Point? pointerInCanvas)
    {
        if (FindAncestorContentView(source) is not { } host
            || host.GetValue(StateProperty) is not SurfaceState state
            || ResolveTreeViewModel(host, state) is not { } tree)
        {
            return null;
        }

        var input = WorkflowInput.For(tree);
        var target = ResolveTarget(source, tree, pointerInCanvas, input.HitRadius);
        var (horizontal, vertical, layer) = AnchorFor(target, pointerInCanvas);

        var clickCount = state.ClickTracker.Next(horizontal, vertical, 0);
        var handle = MauiInputMapper.Pressed(
            input, horizontal, vertical, layer, source, target, PlatformInput.ButtonsMask.Primary, clickCount);

        RoutedPressTree = tree;
        RoutedPressRegistered = true;
        CopyHandle(handle, RoutedPressMirror);
        return RoutedPressMirror;
    }

    // 一笔按下只转发一次：已经转发过（登记在案）就读现成的，否则自己转发并登记。链接层与平移都用它 ——
    // 两者谁先跑到由平台的钩子顺序决定，先到的那条转发，后到的那条只是读。
    internal static WorkflowEventHandle RoutePressOnce(ITreeComponent tree, Func<WorkflowEventHandle> route)
    {
        if (RoutedPressRegistered && ReferenceEquals(RoutedPressTree, tree))
        {
            return RoutedPressMirror;
        }

        var handle = route();
        RoutedPressTree = tree;
        RoutedPressRegistered = true;
        CopyHandle(handle, RoutedPressMirror);
        return RoutedPressMirror;
    }

    // 只读这一笔按下的句柄（不转发、不登记）：非 Windows 的平移手势读的就是它 —— 那一笔由链接层
    // 转发过（PanUpdated 不给位置，手势自己转发不出来）。
    internal static WorkflowEventHandle? PeekRoutedPress(ITreeComponent tree)
        => RoutedPressRegistered && ReferenceEquals(RoutedPressTree, tree) ? RoutedPressMirror : null;

    // 松手：这一笔按下的登记作废，下一次按下重新开始记。
    internal static void ClearRoutedPress(ITreeComponent tree)
    {
        if (!ReferenceEquals(RoutedPressTree, tree))
        {
            return;
        }

        RoutedPressTree = null;
        RoutedPressRegistered = false;
    }

    // 登记句柄的否决位：租来的句柄马上要回池，留着引用只会读到下一笔的裁决。
    private static void CopyHandle(WorkflowEventHandle from, WorkflowEventHandle to)
    {
        to.PreventDefault = from.PreventDefault;
        to.StopPropagation = from.StopPropagation;
    }

    // 滚轮：链接层与缩放两条路可能都跑在同一笔滚轮上，谁先到谁转发、后到的读现成的 —— 两份都要拿到同一个
    // 句柄。滚轮没有松手可挂，所以登记按**事件对象**认、由后到的那一条读走并清掉；只有一条来者时
    // （普通滚轮）它就自己留着，而下一笔是新实例，不会被它挡住。
    internal static WorkflowEventHandle RouteWheelOnce(object? eventKey, Func<WorkflowEventHandle> route)
    {
        if (RoutedWheelRegistered && ReferenceEquals(RoutedWheelEvent, eventKey))
        {
            RoutedWheelEvent = null;
            RoutedWheelRegistered = false;
            return RoutedWheelMirror;
        }

        var handle = route();
        RoutedWheelEvent = eventKey;
        RoutedWheelRegistered = true;
        CopyHandle(handle, RoutedWheelMirror);
        return RoutedWheelMirror;
    }

    // 指针底下是什么：沿命中视图及其可视祖先找 BindingContext 是节点/插槽的那个（含自身），找不到
    // 再回退到共享的曲线判定。只认连线的话，路由的 Target 就永远只是「连线或空白」。
    internal static IWorkflowComponent? ResolveTarget(
        Element? hit, ITreeComponent tree, Point? pointerInCanvas, double radius)
    {
        for (var current = hit; current is not null; current = current.Parent)
        {
            switch (current.BindingContext)
            {
                case INodeComponent node:
                    return node;
                case ISlotComponent slot:
                    return slot;
            }
        }

        return pointerInCanvas is { } point
            ? tree.HitTestVisibleLinks(point.X, point.Y, radius)
            : null;
    }

    // 转发用的锚点：量到指针就用指针（画布坐标系，与插槽布局、平移同一条），量不到就用组件自己的。
    private static (double Horizontal, double Vertical, int Layer) AnchorFor(
        IWorkflowComponent? target, Point? pointerInCanvas)
    {
        if (pointerInCanvas is { } point)
        {
            return (point.X, point.Y, 0);
        }

        return target switch
        {
            INodeComponent node => (node.Anchor.Horizontal, node.Anchor.Vertical, node.Anchor.Layer),
            ISlotComponent slot => (slot.Anchor.Horizontal, slot.Anchor.Vertical, slot.Anchor.Layer),
            _ => (0d, 0d, 0),
        };
    }

    // 组件量指针位置用：指针要换算到画布元素自己的坐标系，组件才有和内部各处一致的那个点。
    internal static VisualElement? ResolveCanvasForRouting(View source)
        => FindAncestorContentView(source) is { } host && host.GetValue(StateProperty) is SurfaceState state
            ? state.Canvas
            : null;
}
