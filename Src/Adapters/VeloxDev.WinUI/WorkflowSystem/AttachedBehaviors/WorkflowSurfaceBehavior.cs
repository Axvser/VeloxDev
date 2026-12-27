using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Linq;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;
using Windows.System;
using Windows.UI.Core;
using Wf = VeloxDev.WorkflowSystem;
using WfInput = VeloxDev.WorkflowSystem.Input;
using PlatformInput = Windows.UI.Core;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

public sealed class WorkflowSurfaceBehavior : DependencyObject
{
    private sealed class SurfaceState
    {
        public bool IsPanning { get; set; }
        public Windows.Foundation.Point PanStart { get; set; }
        public Windows.Foundation.Point PanStartOffset { get; set; }
        public bool IsVisibleRegionUpdateQueued { get; set; }
        public UserControl? Host { get; set; }

        // 部件解析与订阅配对都在 Core 的注册表里：同引用不重订，换件先退旧再进新，Detach 时逐条释放。
        public SurfacePartRegistry Parts { get; } = new();

        public List<IDisposable> PartBindings { get; } = [];

        public ScrollViewer? ScrollViewer => Parts.Get<ScrollViewer>(WorkflowSurfacePart.ScrollViewer);
        public Canvas? Canvas => Parts.Get<Canvas>(WorkflowSurfacePart.Canvas);
        public FrameworkElement? GridDecorator => Parts.Get<FrameworkElement>(WorkflowSurfacePart.GridDecorator);
        public FrameworkElement? MinimapOverlay => Parts.Get<FrameworkElement>(WorkflowSurfacePart.MinimapOverlay);
        public FrameworkElement? PointerPressSource => Parts.Get<FrameworkElement>(WorkflowSurfacePart.PointerPressSource);

        public PointerEventHandler? WheelHandler { get; set; }

        /// <summary>The element the wheel handler is attached to: the scroll content presenter when
        /// available (it spans the whole viewport, including the blank area left/top of a translated
        /// canvas), otherwise the canvas.</summary>
        public UIElement? WheelHost { get; set; }

        // 刻度层由适配器在装饰器视觉树里按约定名找出来托管；找不到模板槽位时退回裁剪兜底。
        public FrameworkElement? RulerOverlay { get; set; }
        public FrameworkElement? ClippedRulerFallback { get; set; }
        public RectangleGeometry? SavedRulerClip { get; set; }

        // 这一笔按下已被路由过（组件自己路由的，或表面在平移那一处路由的）。
        // 不能用 e.Handled 代替：表面的按下处理器是 handledEventsToo:true 挂的，它无视 Handled 照跑，
        // 于是同一笔会被路由第二遍。这个标记是那一笔「已经路由」的唯一凭据。
        public bool PressRouted { get; set; }

        // WinUI 的指针事件不带点击次数；由 Canvas 本地坐标与按钮合成双击计数。
        public WorkflowClickTracker ClickTracker { get; } = new();

        // 连线右键菜单：菜单由模板声明（条目归用户，见 LinkMenuKeyProperty），订阅、定位、弹出、挂起都在这里。
        public MenuFlyout? LinkMenu { get; set; }
        public ILinkComponent? MenuLink { get; set; }

        // 这棵树的输入路由：菜单开着时由它挂起指针跟踪，接线的那两个订阅也从它来。
        public WorkflowInput? Input { get; set; }

        // 挂在输入路由上的画布滚动口。本类拥有它、宿主拿它去滚；换树时连同 Input 一起换新。
        public IWorkflowSurfaceScroller? Scroller { get; set; }

        public EventHandler<WfInput.PointerPressedEventArgs>? MenuPressed { get; set; }
        public EventHandler<ILinkComponent>? MenuLinkRemoved { get; set; }
        public EventHandler<INodeComponent>? NodeRemoved { get; set; }
        public EventHandler<object>? MenuOpened { get; set; }
        public EventHandler<object>? MenuClosed { get; set; }

        // 视口恢复状态机：捕获、排队、只恢复一次都在 Core，本类只提供延迟与落点。
        public SurfaceViewportRestoreCore? Restore { get; set; }

        // 已经请求、但 ChangeView 还没落地的滚动目标（NaN = 该轴没有在途请求）。WinUI 的 ChangeView 是异步的，
        // 而负向扩画布会同时把 ActualOffset 写进 Canvas.Translation（合成变换当帧生效）；两边不同步就会出现
        // 「内容先被平移、再被滚动拉回」的闪动。挂起期间 Translate = ActualOffset − (目标 − 实际滚动)，
        // 内容当帧就落在目标位置；ViewChanged 落地后清掉目标，Translate 回到 ActualOffset，画面不二次跳。
        public double PendingScrollX { get; set; } = double.NaN;
        public double PendingScrollY { get; set; } = double.NaN;

        // 在途目标的最长寿命：ChangeView 落地会立即清；若它被夹取/忽略、或用户在途中自己拖了滚动条，
        // 这个 150ms 的定时器兜底清掉补偿，避免画面永远挂在到不了的目标上。每次请求都重新计时。
        public Microsoft.UI.Dispatching.DispatcherQueueTimer? PendingScrollTimer { get; set; }
        public Windows.Foundation.TypedEventHandler<Microsoft.UI.Dispatching.DispatcherQueueTimer, object>? PendingScrollTick { get; set; }

        // 滚动热路径的复用对象：翻译变换与视口恢复宿主只建一次。LastTranslate 记上一次写进画布的值，
        // 偏移没变时跳过 DP 写入 —— 它会传播到所有绑定到画布变换的视图。
        public TranslateTransform? CanvasTransform { get; set; }
        public double LastTranslateX { get; set; }
        public double LastTranslateY { get; set; }
        public bool HasTranslation { get; set; }
        public WinUiViewportRestoreHost? RestoreHost { get; set; }
        public SurfaceViewportRestoreHostProxy RestoreProxy { get; } = new();
        public WorkflowSurfaceComposition? Surface { get; set; }
        public Action? AfterRestore { get; set; }

        // 五个命名部件的解析缓存：名字都没变时不重复 FindName（滚动落地那一帧的 Refresh 走这条）。
        public string?[] LastPartNames { get; } = new string?[5];
        public bool NamesResolved { get; set; }

        // 已经接线过的菜单资源键：键没变且菜单已解析时不再走 FindResource 的可视树查找。
        public string? LinkMenuKey { get; set; }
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
    /// <see cref="MenuFlyout"/> resource under that key, put its items in it, and name the key here; the surface
    /// resolves the menu by key, feeds the pressed link to each item, positions it, opens it, and suspends the
    /// tree's <see cref="WorkflowInput"/> while it is open.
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

    public static bool GetZoomEnabled(DependencyObject element) => (bool)element.GetValue(ZoomEnabledProperty);

    public static void SetZoomEnabled(DependencyObject element, bool value) => element.SetValue(ZoomEnabledProperty, value);

    public static string? GetScrollViewerName(DependencyObject element) => element.GetValue(ScrollViewerNameProperty) as string;

    public static void SetScrollViewerName(DependencyObject element, string? value) => element.SetValue(ScrollViewerNameProperty, value);

    public static string? GetCanvasName(DependencyObject element) => element.GetValue(CanvasNameProperty) as string;

    public static void SetCanvasName(DependencyObject element, string? value) => element.SetValue(CanvasNameProperty, value);

    public static string? GetGridDecoratorName(DependencyObject element) => element.GetValue(GridDecoratorNameProperty) as string;

    public static void SetGridDecoratorName(DependencyObject element, string? value) => element.SetValue(GridDecoratorNameProperty, value);

    public static string? GetPointerPressSourceName(DependencyObject element) => element.GetValue(PointerPressSourceNameProperty) as string;

    public static void SetPointerPressSourceName(DependencyObject element, string? value) => element.SetValue(PointerPressSourceNameProperty, value);

    public static string? GetMinimapOverlayName(DependencyObject element) => element.GetValue(MinimapOverlayNameProperty) as string;

    public static void SetMinimapOverlayName(DependencyObject element, string? value) => element.SetValue(MinimapOverlayNameProperty, value);

    public static string? GetLinkMenuKey(DependencyObject element) => element.GetValue(LinkMenuKeyProperty) as string;

    public static void SetLinkMenuKey(DependencyObject element, string? value) => element.SetValue(LinkMenuKeyProperty, value);

    /// <summary>Re-resolves the surface's named parts and re-drives layout, visible region and viewport restore.</summary>
    /// <param name="host">The <see cref="UserControl"/> that carries the attached properties.</param>
    public static void Refresh(UserControl host) => RefreshCore(host, resolveParts: true);

    // resolveParts=false 是滚动落地那一路：名称域不会因为滚动而改变，跳过五次 FindName。
    private static void RefreshCore(UserControl host, bool resolveParts)
    {
        if (!GetIsEnabled(host))
        {
            return;
        }

        var state = host.GetValue(StateProperty) as SurfaceState;
        if (state is null)
        {
            state = new SurfaceState();
            host.SetValue(StateProperty, state);
        }

        state.Restore ??= new SurfaceViewportRestoreCore();
        state.Host = host;
        ResolveNamedControls(host, state, force: resolveParts);
        EnsureRulerOverlayHosted(state);
        WireLinkMenu(host, state);
        CaptureViewportRestore(host, state);
        ApplyLayout(host, state);
        UpdateVisibleRegion(host, state);
        QueueViewportRestore(host, state);
        // Loaded / 数据树切换时模板可能已经建好；没建好时这里是无操作，由 SizeChanged 的延迟重估兜底。
        RefreshWheelBinding(state);
    }

    // 连线右键菜单：**条目由模板声明**（挂在 LinkMenuKey 上），**接线在这里** —— 订输入面、定位、弹出、
    // 挂起指针跟踪，模板因此没有一行交互代码。菜单指着的那条线离树时树会报 LinkRemoved，这里收自己那份。
    private static void WireLinkMenu(UserControl host, SurfaceState state)
    {
        // 资源在 attach 之后才一定就绪（第一次 Refresh 可能早于 Resources 解析完），所以没解析到时每次 Refresh 都重查一次；
        // 解析到之后同一个键不再重查。
        var key = GetLinkMenuKey(host);
        MenuFlyout? menu;
        if (string.Equals(state.LinkMenuKey, key) && (state.LinkMenu is not null || string.IsNullOrEmpty(key)))
        {
            menu = state.LinkMenu;
        }
        else
        {
            state.LinkMenuKey = key;
            menu = key is { Length: > 0 } ? FindResource(host, key) as MenuFlyout : null;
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

        var input = host.DataContext is ITreeComponent tree ? WorkflowInput.For(tree) : null;
        if (ReferenceEquals(input, state.Input))
        {
            return;
        }

        if (state.Input is not null)
        {
            UnsubscribeMenu(state);
        }

        state.Input = input;
        if (input is null || host.DataContext is not ITreeComponent bound)
        {
            return;
        }

        // 画布滚动归适配器（见 OnSurfaceWheel）：订阅方被拦下之后从这里滚，不必知道这家用的是 ScrollViewer。
        // 换算、夹取、越界撑大与居中都在 Core，本类只把 ScrollViewer 的读数与写入包成宿主。
        var scroller = new SurfaceScrollerCore(new WinUiSurfaceScrollHost(state));
        state.Scroller = scroller;
        state.Surface = new WorkflowSurfaceComposition(
            scroller,
            scroller,
            new DelegateSurfaceMetricsSource(() => ReadMetrics(bound, state)),
            state.RestoreProxy);
        input.Scroller = state.Surface;
        input.Navigator = state.Surface;
        input.ScrollHost = scroller.Host;
        input.EnableEscapePreset();

        state.MenuPressed = (_, e) => ShowLinkMenu(host, state, e);
        state.MenuLinkRemoved = (_, link) =>
        {
            // 「菜单不能比它指着的那条线活得久」：Delete、Undo、Agent 改树都走这条路。
            if (ReferenceEquals(state.MenuLink, link)) state.LinkMenu?.Hide();
            RestoreFocusAfterRemoval(state, host, link);
        };
        state.NodeRemoved = (_, node) => RestoreFocusAfterRemoval(state, host, node);
        ((WfInput.IInputEvents)bound.GetHelper()).Input.PointerPressed += state.MenuPressed;
        bound.GetHelper().LinkRemoved += state.MenuLinkRemoved;
        bound.GetHelper().NodeRemoved += state.NodeRemoved;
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
        state.LinkMenuKey = null;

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
        state.MenuPressed = null;
        state.MenuLinkRemoved = null;
        state.NodeRemoved = null;
        state.MenuLink = null;
    }

    // 右键落在表面上，而弹出要相对某个元素；表面同时知道画布与自己的位置，所以菜单由表面弹。
    private static void ShowLinkMenu(UserControl host, SurfaceState state, WfInput.PointerPressedEventArgs e)
    {
        // 只有右键、且落在连线上才弹：空白画布没有可操作的对象。
        if (!WinUiInputMapper.IsRightButton(e)) return;
        if (e.Target is not ILinkComponent link) return;
        if (state.LinkMenu is null || state.Canvas is null) return;
        if (host.DataContext is not ITreeComponent) return;

        // 链上更靠前的一级（连线自己）可以否决这次按下 —— 它说不给菜单，这里就不给。
        if (e.Handle.PreventDefault) return;

        var anchor = state.PointerPressSource ?? (FrameworkElement)host;

        // 画布坐标 → 锚点坐标：画布自带渲染平移（刻度带）与合成平移，TransformToVisual 一并算进去。
        var point = state.Canvas.TransformToVisual(anchor)
            .TransformPoint(new Windows.Foundation.Point(e.Position.Horizontal, e.Position.Vertical));

        state.MenuLink = link;

        state.LinkMenu.XamlRoot = host.XamlRoot;

        // MenuFlyout 继承 FlyoutBase → DependencyObject，不在可视树上也没有 DataContext，逐条把这条连线喂给条目。
        foreach (var item in state.LinkMenu.Items)
        {
            if (item is FrameworkElement element)
            {
                element.DataContext = link;
            }
        }

        state.LinkMenu.ShowAt(anchor, new FlyoutShowOptions { Position = point });
    }

    // WinUI 没有 TryFindResource：从宿主沿父链逐级查 Resources，最后落到 Application 资源。
    // 模板把菜单资源声明在自己的 <UserControl.Resources> 里，所以第一站就是宿主本身。
    private static object? FindResource(DependencyObject host, string key)
    {
        for (var current = host; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement element && element.Resources.TryGetValue(key, out var found))
            {
                return found;
            }
        }

        return Application.Current?.Resources.TryGetValue(key, out var appFound) == true ? appFound : null;
    }

    // 树刚挂上来且不是上一棵：把它存档里的视口位置排进待恢复（世界 → 滚动）。
    // 必须在 UpdateVisibleRegion 之前 —— 那一步会用控件当前（还没滚过去的）位置覆盖 ViewportOffset。
    private static void CaptureViewportRestore(UserControl host, SurfaceState state)
    {
        if (host.DataContext is ITreeComponent viewModel)
        {
            state.Restore?.Capture(viewModel);
        }
    }

    // 布局稳定后再滚：DataContext 变化这一刻控件往往还没排版，Extent 还是 0，直接滚会被夹没。
    // 控件也还没解析出来时 Core 保留待恢复标记 —— 下一次 Refresh 会再排一次。
    // 宿主与 afterRestore 委托随 SurfaceState 缓存：没有待恢复时连对象都不建。
    private static void QueueViewportRestore(UserControl host, SurfaceState state)
    {
        if (state.Restore is not { HasPendingRestore: true } restore)
        {
            return;
        }

        state.RestoreHost ??= new WinUiViewportRestoreHost(host, state);
        state.RestoreProxy.Target = state.RestoreHost;
        state.AfterRestore ??= () => ApplyVisibleRegion(host, state);
        restore.Schedule(state.RestoreHost, state.AfterRestore);
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UserControl control)
        {
            return;
        }

        if (e.NewValue is true)
        {
            Attach(control);
            return;
        }

        Detach(control);
    }

    private static void Attach(UserControl control)
    {
        Detach(control);

        var state = new SurfaceState { Restore = new SurfaceViewportRestoreCore() };
        control.SetValue(StateProperty, state);

        // 这一家没有可设的 `Focusable`（WinUI 是 `IsTabStop` + `Focus(FocusState)`）。焦点要落在**滚动容器**上，
        // 不是宿主：宿主里第一个可聚焦的后代常常是节点卡里的 TextBox，`host.Focus()` 会把焦点交给它，
        // 而滚动容器随后会把它 BringIntoView —— 平移或 Locate 之后点一下画布，视口就被拽回那个输入框。
        // 滚动容器本身在视口里、不会因此滚动，键仍从它冒泡到宿主的 KeyDown。悬停到连线时收焦点同理。

        control.Loaded += OnLoaded;
        control.Unloaded += OnUnloaded;
        control.DataContextChanged += OnDataContextChanged;
        control.PointerMoved += OnPointerMoved;
        control.PointerEntered += OnPointerEntered;
        control.PointerExited += OnPointerExited;
        // 普通滚轮：这家没有预览/捕获相，`ScrollViewer` 在冒泡相上先吃掉滚轮并标记 handled，普通订阅
        // 在能滚的时候一次都不会执行（实测：两格滚轮零到达）。用 handledEventsToo 挂，代价是位置与目标
        // 取自**滚动之后** —— 与 Ctrl+滚轮那条已经接受的取舍相同。
        control.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnPointerReleased), true);
        // 连线交互要看到整个 surface 上的按下与按键，包括被其它处理器标记为 Handled 的那些
        control.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnLinkPointerPressed), true);
        control.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnLinkKeyDown), false);
        control.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler(OnLinkKeyUp), false);
        ResolveNamedControls(control, state, force: true);
        Refresh(control);
    }

    private static void Detach(UserControl control)
    {
        control.Loaded -= OnLoaded;
        control.Unloaded -= OnUnloaded;
        control.DataContextChanged -= OnDataContextChanged;
        control.PointerMoved -= OnPointerMoved;
        control.PointerEntered -= OnPointerEntered;
        control.PointerExited -= OnPointerExited;
        control.RemoveHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnPointerReleased));
        control.RemoveHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnLinkPointerPressed));
        control.RemoveHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnLinkKeyDown));
        control.RemoveHandler(UIElement.KeyUpEvent, new KeyEventHandler(OnLinkKeyUp));

        if (control.GetValue(StateProperty) is SurfaceState state)
        {
            if (state.PendingScrollTimer is { } timer && state.PendingScrollTick is { } tick)
            {
                timer.Stop();
                timer.Tick -= tick;
            }

            state.PendingScrollTimer = null;
            ReleaseParts(state);
            UnwireLinkMenu(state);
        }

        control.ClearValue(StateProperty);
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is UserControl control)
        {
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
        }
    }

    private static void OnDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (sender is UserControl control)
        {
            // 换了树：上一棵树排的滚动目标不再有意义，别让补偿带到新树上。
            if (control.GetValue(StateProperty) is SurfaceState state)
            {
                state.PendingScrollX = double.NaN;
                state.PendingScrollY = double.NaN;
                state.PendingScrollTimer?.Stop();
            }

            Refresh(control);
        }
    }

    private static void ResolveNamedControls(UserControl control, SurfaceState state, bool force)
    {
        // 状态可能由 Refresh 自己新建（先于 Attach）：绑定没建过就先补上，否则部件会被登记但没人订阅。
        if (state.PartBindings.Count == 0)
        {
            BindParts(state);
        }

        var viewerName = GetScrollViewerName(control);
        var canvasName = GetCanvasName(control);
        var gridName = GetGridDecoratorName(control);
        var minimapName = GetMinimapOverlayName(control);
        var pressName = GetPointerPressSourceName(control);

        // 名字都没变且已解析过就不再 FindName：滚动落地那一路（force=false）名称域不会换实例。
        // 换模板由 Loaded / DataContextChanged / 公开 Refresh 的 force 路径重新解析。
        if (!force
            && state.NamesResolved
            && string.Equals(state.LastPartNames[0], viewerName)
            && string.Equals(state.LastPartNames[1], canvasName)
            && string.Equals(state.LastPartNames[2], gridName)
            && string.Equals(state.LastPartNames[3], minimapName)
            && string.Equals(state.LastPartNames[4], pressName))
        {
            return;
        }

        state.LastPartNames[0] = viewerName;
        state.LastPartNames[1] = canvasName;
        state.LastPartNames[2] = gridName;
        state.LastPartNames[3] = minimapName;
        state.LastPartNames[4] = pressName;
        state.NamesResolved = true;

        // 每次解析；注册表按引用比较，没换过的部件不会重订任何东西。
        state.Parts.Set(WorkflowSurfacePart.ScrollViewer, ResolveNamed<ScrollViewer>(control, viewerName));
        state.Parts.Set(WorkflowSurfacePart.Canvas, ResolveNamed<Canvas>(control, canvasName));
        state.Parts.Set(WorkflowSurfacePart.GridDecorator, ResolveNamed<FrameworkElement>(control, gridName));
        state.Parts.Set(WorkflowSurfacePart.MinimapOverlay, ResolveNamed<FrameworkElement>(control, minimapName));
        state.Parts.Set(WorkflowSurfacePart.PointerPressSource, ResolveNamed<FrameworkElement>(control, pressName));
    }

    private static T? ResolveNamed<T>(UserControl control, string? name) where T : FrameworkElement
        => string.IsNullOrWhiteSpace(name) ? null : control.FindName(name!) as T;

    // 订阅随部件走：绑定负责「先退旧、再进新」，并把每个部件持有的处理器收在一条订阅里。
    private static void BindParts(SurfaceState state)
    {
        var parts = state.Parts;

        state.PartBindings.Add(new SurfacePartBinding<ScrollViewer>(
            parts,
            WorkflowSurfacePart.ScrollViewer,
            viewer =>
            {
                // 换了滚动容器：旧容器上的在途目标不能带过来。
                state.PendingScrollTimer?.Stop();
                state.PendingScrollTimer = null;
                state.PendingScrollX = double.NaN;
                state.PendingScrollY = double.NaN;

                // 焦点要能落在滚动容器本身上（见 Attach 的注释）。模板里的 ScrollViewer 默认不可 Tab 停留，
                // 不置这一位的话 `Focus()` 会失败，平台转而把焦点交给画布里第一个可聚焦的后代（节点卡的 TextBox），
                // 随后 BringIntoView 就把视口拽回那个输入框。
                viewer.IsTabStop = true;
                viewer.ViewChanged += OnViewChanged;
                // 视口尺寸变化不一定触发 ViewChanged；小地图的可用右上角依赖滚动条厚度，必须跟着窗口一起改。
                viewer.SizeChanged += OnScrollViewerSizeChanged;
                // 滚轮挂在滚动内容呈现器或画布上，两者都由部件决定，所以换了哪一个都重挂一次。
                RehookWheel(state);
            },
            viewer =>
            {
                state.PendingScrollTimer?.Stop();
                state.PendingScrollTimer = null;
                state.PendingScrollX = double.NaN;
                state.PendingScrollY = double.NaN;
                viewer.ViewChanged -= OnViewChanged;
                viewer.SizeChanged -= OnScrollViewerSizeChanged;
                RehookWheel(state);
            }));

        state.PartBindings.Add(new SurfacePartBinding<Canvas>(
            parts,
            WorkflowSurfacePart.Canvas,
            _ =>
            {
                // 换了画布：上一份翻译值不属于新元素，必须重写一次。
                state.HasTranslation = false;
                RehookWheel(state);
            },
            _ => RehookWheel(state)));

        state.PartBindings.Add(new SurfacePartBinding<FrameworkElement>(
            parts,
            WorkflowSurfacePart.PointerPressSource,
            source => source.PointerPressed += OnPointerPressed,
            source => source.PointerPressed -= OnPointerPressed));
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

        // 滚轮的宿主由两个部件共同决定：绑定退订时还看得见另一个部件，会顺手再挂一次。
        // 收尾必须显式摘掉，否则下一次挂接时 HookWheel 见 handler 非空直接返回，旧宿主一直留着。
        UnhookWheel(state);
    }

    private static void RehookWheel(SurfaceState state)
    {
        UnhookWheel(state);
        HookWheel(state);
    }

    // 首次 HookWheel 可能发生在 ScrollViewer 模板应用之前：此时找不到 ScrollContentPresenter，
    // 会退回 Canvas。模板/布局稳定后要再估一次；只在宿主引用真的变了时才退订重挂，
    // 避免每次 SizeChanged 都把处理器摘掉再挂上。
    private static void RefreshWheelBinding(SurfaceState state)
    {
        var desired = (UIElement?)FindScrollContentPresenter(state.ScrollViewer) ?? state.Canvas;
        if (state.WheelHandler is not null && ReferenceEquals(desired, state.WheelHost))
        {
            return;
        }

        if (state.WheelHandler is null && desired is null)
        {
            return;
        }

        RehookWheel(state);
    }

    private static void OnZoomEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UserControl control || control.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        // 滚轮的挂接与这个开关无关（汇报永远要发，缩放与否在处理器里判），这里只保证它还在：
        // 换滚动容器时解析路径会重新挂，而只改开关时补一次是幂等的。
        _ = e;
        RefreshWheelBinding(state);
    }

    // 挂在下代（画布）而不是 SCROLLVIEWER 自己：这家没有隧道相，`ScrollPresenter` 在**冒泡路径上比
    // ScrollViewer 更早**处理这一笔并已经滚过一段，等处理器跑到 ScrollViewer 时再置 Handled 已经晚了
    // （实测：挂在 ScrollViewer 上即使置 Handled，普通滚轮照样滚 74）。画布是 ScrollViewer 的内容、
    // 位于 `ScrollPresenter` 之前，在这里置 Handled 才真的拦得住 —— 「平台的滚动容器一次都不许滚画布」。
    // 用 handledEventsToo:true 挂接，节点卡片先处理了滚轮也仍触发（它们不处理这一笔）。
    // 挂接**不跟缩放开关走**：普通滚轮的汇报与缩放是两件事，关掉缩放的宿主一样要收得到。
    private static void HookWheel(SurfaceState state)
    {
        if (state.WheelHandler is not null)
        {
            return;
        }

        state.WheelHost = FindScrollContentPresenter(state.ScrollViewer) ?? (UIElement?)state.Canvas;
        if (state.WheelHost is not null)
        {
            // A ContentPresenter without a Background is not hit-testable: blank areas left/top of the
            // translated canvas would fall through to the surface border, and the wheel handler would
            // never see them (the "zoom only works in the positive quadrant" symptom). A transparent
            // brush makes the presenter the hit target without painting anything.
            if (state.WheelHost is ScrollContentPresenter presenter && presenter.Background is null)
            {
                presenter.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }

            state.WheelHandler = new PointerEventHandler(OnSurfaceWheel);
            state.WheelHost.AddHandler(UIElement.PointerWheelChangedEvent, state.WheelHandler, true);
        }
    }

    private static void UnhookWheel(SurfaceState state)
    {
        if (state.WheelHost is not null && state.WheelHandler is not null)
        {
            state.WheelHost.RemoveHandler(UIElement.PointerWheelChangedEvent, state.WheelHandler);
        }

        state.WheelHost = null;
        state.WheelHandler = null;
    }

    // The canvas is translated by ActualOffset; blank areas left/top of it (negative world) hit the
    // scroll content presenter instead, so the wheel must be hooked there. The presenter is inside the
    // ScrollPresenter, so it still sees the event before the platform scrolls.
    private static ScrollContentPresenter? FindScrollContentPresenter(DependencyObject? root)
    {
        if (root is null)
        {
            return null;
        }

        if (root is ScrollContentPresenter presenter)
        {
            return presenter;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (FindScrollContentPresenter(VisualTreeHelper.GetChild(root, i)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // 内层闸门：指针底下最近的、画布**之内**的滚动容器，沿这一笔方向还有没有余量。
    // 这家与 WPF/Avalonia 的判据同形，但问题不同：那两家挂在内层**之前**，问的是「这一笔该不该归内层」（前瞻）；
    // 这家挂在画布上、带 handledEventsToo，内层 ScrollViewer 已经先跑过，问的是「它到底消化了没有」。
    // 实测（2026-10-11 探针）：内层能滚时置 Handled（它滚了），**不能滚时也置 Handled**（内层到边后再滚两格，
    // `VerticalOffset` 停在 `ScrollableHeight` 一动不动，入口 `Handled` 仍是 true）。所以「Handled == 被消费」
    // 不成立；唯一的判据是沿方向的绝对余量：向下滚（delta < 0）看 `VerticalOffset < ScrollableHeight`，
    // 向上滚看 `VerticalOffset > 0`，横轴同理。还有余量 ⇒ 这一笔归内层（不路由、不默认滚，它自己那一滚已经落地）；
    // 到边 ⇒ 归画布（本类自己滚，可被订阅者否决）。画布自己那台是**祖先**、卡片里那些是**后代** ——
    // 向上走、先碰到画布就说明底下没有滚动容器，这一笔归画布。
    private static bool InnerScrollViewerHasRoom(DependencyObject? source, SurfaceState state, double deltaX, double deltaY)
    {
        if (source is null || (deltaX == 0d && deltaY == 0d))
        {
            return false;
        }

        foreach (var candidate in SelfThenAncestors(source))
        {
            if (ReferenceEquals(candidate, state.Canvas))
            {
                return false;
            }

            if (candidate is not ScrollViewer inner || ReferenceEquals(inner, state.ScrollViewer))
            {
                continue;
            }

            var verticalRoom = deltaY == 0d
                || (deltaY < 0d ? inner.VerticalOffset < inner.ScrollableHeight : inner.VerticalOffset > 0d);
            var horizontalRoom = deltaX == 0d
                || (deltaX < 0d ? inner.HorizontalOffset < inner.ScrollableWidth : inner.HorizontalOffset > 0d);

            // 这一笔里非零的那几轴都要有余量才算「归它」；单轴到边就该由画布接。
            return verticalRoom && horizontalRoom;
        }

        return false;
    }

    // 自身在前，再沿可视祖先往外走。不用 Enumerable.Prepend：本工程多档 TFM，它不都在。
    private static IEnumerable<DependencyObject> SelfThenAncestors(DependencyObject element)
    {
        yield return element;

        foreach (DependencyObject ancestor in EnumerateVisualAncestors(element))
        {
            yield return ancestor;
        }
    }

    private static void OnSurfaceWheel(object sender, PointerRoutedEventArgs e)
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

        // 这一家的 MouseWheelDelta 同时承载竖滚与横滚，方向由 IsHorizontalMouseWheel 分流
        // （横滚才写 DeltaX，否则零增量轴不许动 —— IWorkflowSurfaceScroller 的 remarks）。
        var properties = e.GetCurrentPoint(source as UIElement ?? host).Properties;
        var horizontal = properties.IsHorizontalMouseWheel;
        var deltaX = horizontal ? properties.MouseWheelDelta : 0d;
        var deltaY = horizontal ? 0d : (double)properties.MouseWheelDelta;
        var delta = properties.MouseWheelDelta;

        // 普通滚轮（含横向）**整笔归适配器**：平台的滚动容器一次都不许滚画布，默认滚由这里在路由之后补上。
        // 订阅方置 PreventDefault 就是「这一笔不滚」，由他走 Scroller 决定往哪滚 —— 于是七家宿主是同一段代码。
        // Ctrl+竖滚走缩放（横滚不参与缩放），所以这里多一个「不是缩放那一笔」的条件。
        var isZoom = !horizontal && e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control) && GetZoomEnabled(host);
        if (!isZoom)
        {
            // 取不到表面状态也拦：滚轮归适配器这条不因为一次查找失败就把画布交回平台。
            if (host.GetValue(StateProperty) is not SurfaceState reportState)
            {
                e.Handled = true;
                return;
            }

            // 内层闸门：内层 ScrollViewer 已经先跑过。它沿这一笔方向还有余量 ⇒ 这一笔归它，别插手 ——
            // 它自己那一滚已经落地，这里既不路由也不默认滚（到边时返回 false，于是照旧由画布接）。
            if (InnerScrollViewerHasRoom(e.OriginalSource as DependencyObject, reportState, deltaX, deltaY))
            {
                return;
            }

            // 拦下平台那一手：置 Handled 之后 ScrollPresenter 不再滚画布。
            e.Handled = true;

            var handle = RoutePointer(reportState, viewModel, e, host, e.OriginalSource as DependencyObject,
                PointerRouteKind.Wheel, deltaX: deltaX, deltaY: deltaY);

            if (!handle.PreventDefault)
            {
                reportState.Scroller?.ScrollBy(deltaX, deltaY);
            }

            return;
        }

        // Ctrl+滚轮也进路由，订阅者才有机会说「这一次别缩放」。
        if (host.GetValue(StateProperty) is SurfaceState zoomState)
        {
            var zoomHandle = RoutePointer(zoomState, viewModel, e, host, e.OriginalSource as DependencyObject,
                PointerRouteKind.Wheel, deltaX: 0d, deltaY: delta);

            if (zoomHandle.PreventDefault)
            {
                return;
            }
        }

        // 滚轮向上（增量为正）放大：Scale 是折叠因子，放大要除以 1/1.1。
        var factor = delta > 0 ? 1 / 1.1 : 1.1;
        var next = Math.Max(0.1, Math.Min(10, viewModel.Layout.Scale.Horizontal * factor));
        var layout = viewModel.Layout;

        if (layout.ZoomCenter == ZoomCenter.ViewportCenter
            && host.GetValue(StateProperty) is SurfaceState state
            && state.ScrollViewer is { } sv)
        {
            var (wx, wy) = WorkflowSurfaceMath.WorldAtViewportCenter(
                EffectiveScrollX(state), EffectiveScrollY(state), sv.ViewportWidth, sv.ViewportHeight, layout);
            layout.CollapsePivot = new Anchor(wx, wy, 0);
            layout.Scale = new Scale(next, next);
            // 深度放大把负向内容折叠越过固定画布平移（ActualOffset == NegativeOffset）；必须在 ApplyLayout 采纳新偏移前扩大覆盖。
            // 下面的 PivotCenterScroll 会读到长大的偏移，多出的覆盖被滚动目标吸收、枢轴保持居中 —— 无需手动增量。见 WorkflowSurfaceMath.EnsureNegativeCover。
            WorkflowSurfaceMath.EnsureNegativeCover(viewModel);

            // 强制一次布局趟，让 ScrollViewer 在我们落滚动之前采纳新范围；否则 ChangeView 按陈旧范围夹取、枢轴偏离中心，下一次滚轮又从这个误差重捕 —— 累积漂移表现为缩放抖动。
            ApplyLayout(host, state);
            state.Canvas?.UpdateLayout();
            sv.UpdateLayout();
            host.UpdateLayout();

            var (tx, ty) = WorkflowSurfaceMath.PivotCenterScroll(wx, wy, layout, sv.ViewportWidth, sv.ViewportHeight);
            var maxH = GetHorizontalScrollMaximum(sv);
            var maxV = GetVerticalScrollMaximum(sv);

            // 越界扩展画布让枢轴总能到达；单纯夹取会把枢轴推离中心并逐格漂移。缩放不动画布几何（ActualOffset == NegativeOffset，固定）——只动滚动。
            var newX = WorkflowSurfaceMath.ClampScrollOffset(tx, maxH, layout, horizontal: true);
            var newY = WorkflowSurfaceMath.ClampScrollOffset(ty, maxV, layout, horizontal: false);
            if (Math.Abs(newX - tx) > double.Epsilon || Math.Abs(newY - ty) > double.Epsilon)
            {
                ApplyLayout(host, state);
                state.Canvas?.UpdateLayout();
                sv.UpdateLayout();
                host.UpdateLayout();
                maxH = GetHorizontalScrollMaximum(sv);
                maxV = GetVerticalScrollMaximum(sv);
            }

            var committedX = WorkflowSurfaceMath.ClampValue(tx, 0, maxH);
            var committedY = WorkflowSurfaceMath.ClampValue(ty, 0, maxV);
            RequestScroll(state, committedX, committedY);

            // 在提交的滚动目标处同步重新虚拟化（与 Jalium TreeView.NotifyZoomCommitted 一致）。否则 helper 在约 10fps 的脏 tick / 低优先级视口队列上重新虚拟化，
            // 缩放连发期间池化的节点/连线视图比刚折叠的锚点慢约 100ms —— 那个窗口里连线消失/弹出。用提交的偏移，而不是 sv.HorizontalOffset（ChangeView 可能还没应用）。
            VirtualizeAtScroll(viewModel, committedX, committedY, sv.ViewportWidth, sv.ViewportHeight);
        }
        else
        {
            layout.Scale = new Scale(next, next);
            // 世界原点缩放：只有重应用布局时画布平移才变，所以覆盖长大后把新偏移走视口居中分支同样的布局趟推出去（trim 示例是视口居中，此路径通常休眠）。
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

            // 覆盖没长大也要重新虚拟化：折叠可能把一个跨越窗口边缘的盒子缩小到窗口外，而池化视图否则只能在约 10fps 的脏 tick / 低优先级队列上追上。这里滚动不变，当前偏移有效。
            if (host.GetValue(StateProperty) is SurfaceState elseState
                && elseState.ScrollViewer is { } elseViewer)
            {
                VirtualizeAtScroll(viewModel, EffectiveScrollX(elseState), EffectiveScrollY(elseState),
                    elseViewer.ViewportWidth, elseViewer.ViewportHeight);
            }
        }
        e.Handled = true;
    }

    // ScrollViewer 的宿主层：只报告当前读数、写偏移、让布局认下长大的范围。
    // 换算/夹取/居中都在 SurfaceScrollerCore；读数只认逻辑目标（EffectiveScroll），因为 ChangeView 是异步的。
    private sealed class WinUiSurfaceScrollHost : ISurfaceScrollHost
    {
        private readonly SurfaceState state;

        public WinUiSurfaceScrollHost(SurfaceState state) => this.state = state;

        public CanvasLayout? Layout => (state.Host?.DataContext as ITreeComponent)?.Layout;

        public double ViewportWidth => state.ScrollViewer?.ViewportWidth ?? 0d;

        public double ViewportHeight => state.ScrollViewer?.ViewportHeight ?? 0d;

        public double HorizontalOffset => EffectiveScrollX(state);

        public double VerticalOffset => EffectiveScrollY(state);

        public double HorizontalMaximum
            => state.ScrollViewer is { } viewer ? GetHorizontalScrollMaximum(viewer) : 0d;

        public double VerticalMaximum
            => state.ScrollViewer is { } viewer ? GetVerticalScrollMaximum(viewer) : 0d;

        // 一格滚轮是 WHEEL_DELTA（120）；这家 ScrollViewer 自己一格滚 74（实测：一格 74、四格 296）——
        // 复刻它，接管之后手感才不变（与 WPF 那边 48、Avalonia 那边 50 是同一件事）。
        public SurfaceWheelProfile WheelProfile
            => SurfaceWheelProfile.FromPixels(SurfaceScrollerCore.DefaultWheelDelta, 74d);

        public void ApplyOffset(double? horizontalOffset, double? verticalOffset)
        {
            if (state.ScrollViewer is not { } viewer) return;

            // 只写传进来的那几轴：零增量的另一轴不许被夹回范围。
            RequestScroll(state, horizontalOffset, verticalOffset);

            // 用提交的偏移同步重新虚拟化：ChangeView 是异步的，此刻读到的还是旧偏移。
            if (state.Host?.DataContext is ITreeComponent tree)
            {
                VirtualizeAtScroll(
                    tree,
                    horizontalOffset ?? EffectiveScrollX(state),
                    verticalOffset ?? EffectiveScrollY(state),
                    viewer.ViewportWidth,
                    viewer.ViewportHeight);
            }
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

    // 视口恢复的宿主层：延迟到 Low 相、检查仍然挂着、把恢复结果交给表面唯一的滚动写入口。
    private sealed class WinUiViewportRestoreHost : ISurfaceViewportRestoreHost
    {
        private readonly UserControl host;
        private readonly SurfaceState state;

        public WinUiViewportRestoreHost(UserControl host, SurfaceState state)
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
            => RequestScroll(state, horizontalOffset, verticalOffset);

        public void DeferRestore(Action restore)
            => host.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => restore());
    }

    private static bool IsMinimapSourceWhileIdle(SurfaceState state, object? source)
        => IsMinimapSource(state, source)
           && (state.Host?.DataContext is not ITreeComponent tree
               || !WorkflowInput.For(tree).IsPointerGestureActive);

    private static bool IsMinimapSource(SurfaceState state, object? source)
    {
        if (source is not DependencyObject current || state.MinimapOverlay is not { } minimap) return false;
        while (current is not null)
        {
            if (ReferenceEquals(current, minimap)) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private static void OnPointerPressed(object sender, PointerRoutedEventArgs e)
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

        if (IsMinimapSource(state, e.OriginalSource))
        {
            return;
        }

        // 节点卡片或插槽（比表面先跑）已经为这一笔路由过：这次不归表面 —— 不平移，也不再路由。
        // 标记留在这里不清，由最后跑的连线处理器消费；清了那一处就会把同一笔再路由一遍。
        if (state.PressRouted)
        {
            return;
        }

        if (host.DataContext is not ITreeComponent viewModel)
        {
            return;
        }

        // 平台说不出是哪个键就不路由（与连线那一处同一判据），否则会造出一笔无键的按下。
        if (!WinUiInputMapper.IsSupportedButton(e.GetCurrentPoint(host).Properties))
        {
            return;
        }

        // 表面是自己的身体，这一笔只能自己路由：句柄在手才能让订阅者否决这一次平移。若留给更外层
        // （连线那一处）去路由，本处理器先跑，读到的只会是上一次按下的句柄。
        var handle = RoutePointer(state, viewModel, e, host, e.OriginalSource as DependencyObject,
            PointerRouteKind.Pressed);
        state.PressRouted = true;

        if (handle.PreventDefault || !ShouldStartPan(e, state))
        {
            return;
        }

        var point = e.GetCurrentPoint(host);
        state.IsPanning = true;
        state.PanStart = point.Position;
        // 起点取逻辑位置：上一笔 Locate/滚轮的 ChangeView 可能还没落地。
        state.PanStartOffset = new Windows.Foundation.Point(EffectiveScrollX(state), EffectiveScrollY(state));
        source.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private static void OnPointerMoved(object sender, PointerRoutedEventArgs e)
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

        if (IsMinimapSourceWhileIdle(state, e.OriginalSource))
        {
            return;
        }

        if (host.DataContext is not ITreeComponent viewModel || state.ScrollViewer is null)
        {
            return;
        }

        var (canvasX, canvasY) = ToCanvasLocalCoordinates(state, e, viewModel.Layout);
        if (viewModel.GetHelper() is WfInput.ITreePointerTarget pointerTarget)
        {
            pointerTarget.SetPointerPosition(canvasX, canvasY);
        }
        else
        {
            viewModel.SetPointerCommand.Execute(new Anchor(canvasX, canvasY, 0));
        }

        // 拉线期间把指针下的候选接收口报给树：槽的 preview 位和虚拟连线的阶段都靠它；
        // 这一笔输入路由本来就没被压掉，所以不额外改写它。
        if (viewModel.VirtualLink.IsVisible)
        {
            viewModel.StandardSetPreviewReceiver(SlotHitTestEx.HitTest(viewModel, canvasX, canvasY));
        }

        // 把同一份 canvas-local 坐标交给输入面：被指到的对象由适配器从来源视觉的 DataContext 判出来。
        // 位置已经算过一次（上面给 SetPointer），这里传进去复用，不再重复换算。
        RoutePointer(state, viewModel, e, host, e.OriginalSource as DependencyObject,
            PointerRouteKind.Moved, canvasX: canvasX, canvasY: canvasY);
    }

    // 指针进入宿主边界。
    private static void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        if (IsMinimapSource(state, e.OriginalSource)
            || host.DataContext is not ITreeComponent viewModel
            || state.ScrollViewer is null)
        {
            return;
        }

        RoutePointer(state, viewModel, e, host, e.OriginalSource as DependencyObject,
            PointerRouteKind.Entered);
    }

    // 指针 → canvas-local（槽锚点所在的坐标系）。画布自带 RenderTransform（WinUI demo 里的刻度带）
    // 与 ActualOffset 平移，所以鼠标进入连线所在的坐标系要逐段减回去；曲线也是以这个坐标系发布的，
    // 少减一段不会报错，只会在平移/缩放后命中另一条线。
    private static (double X, double Y) ToCanvasLocalCoordinates(
        SurfaceState state, PointerRoutedEventArgs e, CanvasLayout layout)
    {
        var point = e.GetCurrentPoint(state.ScrollViewer!).Position;
        var canvasTranslateX = 0d;
        var canvasTranslateY = 0d;
        if (state.Canvas?.RenderTransform is TranslateTransform transform)
        {
            canvasTranslateX = transform.X;
            canvasTranslateY = transform.Y;
        }

        return (
            EffectiveScrollX(state) + point.X - canvasTranslateX - layout.ActualOffset.Horizontal,
            EffectiveScrollY(state) + point.Y - canvasTranslateY - layout.ActualOffset.Vertical);
    }

    // 指针真的离开宿主边界（而不是在子元素之间移动 —— 那条 PointerExited 也会冒泡到这里）。
    private static void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not UserControl host || host.DataContext is not ITreeComponent viewModel)
        {
            return;
        }

        var input = WorkflowInput.For(viewModel);

        var position = e.GetCurrentPoint(host).Position;
        if (position.X >= 0 && position.Y >= 0
            && position.X <= host.ActualWidth && position.Y <= host.ActualHeight)
        {
            return;
        }

        // 位置取 (0,0,0)：离开表面时它没有意义；池化实例避免每搬一次鼠标出一趟边界就多两个对象。
        WinUiInputMapper.Exited(input, host, e.KeyModifiers);
    }

    // 按下：转发给输入面裁决（是否落在某条连线上、哪个键）。不置 Handled —— 画布手势照旧。
    private static void OnLinkPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        // 宿主常把侧栏与画布装在同一个 UserControl 里（完整 Demo 的元素列表就是）：这一处挂在整个宿主上，
        // 只该处理**画布自己那块区域**里的按下。否则侧栏按钮一按就被收走焦点，慢速点击时按钮的 Click
        // 不再落地 —— 表现为「点 Locate 只让输入栏获得焦点，什么都不发生」。滚轮那处用的是同一道门。
        if (state.ScrollViewer is not { } surfaceViewer
            || !IsWithinScrollViewer(e.OriginalSource as DependencyObject, surfaceViewer))
        {
            return;
        }

        // 键要有人接：任何一次按下都先把焦点收到表面，Ctrl+Z 才有路由（原先只在悬停到连线时收，点空白收不到）。
        // 可编辑控件与按钮除外 —— 前者要输入，后者要靠这一串指针完成 Click；焦点被收走，按钮的点击就不落地。
        // 本处理器挂 handledEventsToo，冒泡链上每一下都经过它，所以这一处就是那道门。
        if (!OwnsItsFocus(e.OriginalSource as DependencyObject))
        {
            surfaceViewer.Focus(FocusState.Pointer);
        }

        // 这一笔已经有人路由过（节点卡片/插槽自己，或表面在平移那一处）：不再路由第二遍，只把标记
        // 消费掉 —— 本处理器是冒泡链上最后一个，把它清了就不会泄漏到下一次按下。
        if (state.PressRouted)
        {
            state.PressRouted = false;
            return;
        }

        if (host.DataContext is not ITreeComponent viewModel || state.ScrollViewer is null)
        {
            return;
        }

        if (!WinUiInputMapper.IsSupportedButton(e.GetCurrentPoint(host).Properties))
        {
            return;
        }

        RoutePointer(state, viewModel, e, host, e.OriginalSource as DependencyObject,
            PointerRouteKind.Pressed);
    }

    // 落在可编辑控件或按钮里的按下，焦点归那个控件 —— 表面不该把它抢走。
    private static bool OwnsItsFocus(DependencyObject? source)
    {
        for (var current = source; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is TextBox or RichEditBox or PasswordBox
                or ButtonBase or ComboBox or ToggleSwitch or RangeBase) return true;
        }

        return false;
    }

    // Delete 归 Core：本层只把按键翻译过去，由它决定「现在指针停着的哪条线」要删。
    private static void OnLinkKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not UserControl host || host.DataContext is not ITreeComponent viewModel)
        {
            return;
        }

        var input = WorkflowInput.For(viewModel);

        // target 用路由**已经在维护**的那个指针目标，不再要求「指针停在一条线上」：Ctrl+Z 是树级的键，
        // 指针在空白画布上时链的尽头仍是树（占位/拖拽预览那类旧 sender 也不参与判定）。
        WinUiInputMapper.KeyDown(input, e.Key, (int)e.Key, false, host, input.PointerTarget);

        // 只吞本层自己那一手管的键。先前无条件吞，于是指针停在一条线上时方向键、翻页键、空格全被吃掉，
        // 画布那段时间对键盘整段无响应；Avalonia 只有 Delete 走得到这里、Jalium 也只吞 Delete，与它们同形。
        if (e.Key == Windows.System.VirtualKey.Delete)
        {
            e.Handled = true;
        }
    }

    private static void OnLinkKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not UserControl host || host.DataContext is not ITreeComponent viewModel)
        {
            return;
        }

        var input = WorkflowInput.For(viewModel);
        WinUiInputMapper.KeyUp(input, e.Key, (int)e.Key, false, host, input.PointerTarget);
    }

    // 一个物理指针动作对应哪种路由参数。这里取代原先每个调用点各传一个捕获闭包的做法（每次路由省 88 B）。
    private enum PointerRouteKind
    {
        Moved,
        Entered,
        Exited,
        Pressed,
        Released,
        Wheel,
    }

    // 指针进来时统一在这里翻译：位置的 Z 取来源视图所在图层，被指到的对象由 ResolveTarget 回答。
    // 返回这一笔输入的句柄 —— 订阅者说「这一次不要框架那一手」的地方，而框架那一手就在调用方手上；
    // 丢掉句柄，订阅者的否决就没有任何人会读（Ctrl+滚轮缩放现在读它）。
    // 参数对象的租借、翻译与归还都在 WinUiInputMapper。
    private static WorkflowEventHandle RoutePointer(
        SurfaceState state, ITreeComponent tree, PointerRoutedEventArgs e, UserControl host,
        DependencyObject? hit, PointerRouteKind kind,
        double? canvasX = null, double? canvasY = null,
        int clickCount = 1, double deltaX = 0d, double deltaY = 0d)
    {
        var x = 0d;
        var y = 0d;
        if (canvasX is { } knownX && canvasY is { } knownY)
        {
            x = knownX;
            y = knownY;
        }
        else
        {
            (x, y) = ToCanvasLocalCoordinates(state, e, tree.Layout);
        }

        var input = WorkflowInput.For(tree);
        var target = ResolveTarget(hit, tree, x, y, input.HitRadius);
        var keys = e.KeyModifiers;
        var properties = e.GetCurrentPoint(host).Properties;
        if (kind == PointerRouteKind.Pressed)
            clickCount = state.ClickTracker.Next(x, y, properties.IsLeftButtonPressed ? 0 : properties.IsRightButtonPressed ? 1 : 2);

        var handle = kind switch
        {
            PointerRouteKind.Moved => WinUiInputMapper.Moved(input, x, y, 0, host, target, keys),
            PointerRouteKind.Entered => WinUiInputMapper.Entered(input, x, y, 0, host, target, keys),
            PointerRouteKind.Exited => WinUiInputMapper.Exited(input, host, keys),
            PointerRouteKind.Pressed => WinUiInputMapper.Pressed(
                input, x, y, 0, host, target, keys, properties, clickCount),
            PointerRouteKind.Released => WinUiInputMapper.Released(
                input, x, y, 0, host, target, keys, properties, clickCount),
            PointerRouteKind.Wheel => WinUiInputMapper.Wheel(
                input, x, y, 0, host, target, keys, deltaX, deltaY),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        // 悬停到连线上就把焦点收到表面：Delete 要的按键事件经过它，而「悬停（不点）就能删」是契约。
        // 焦点放在滚动容器上，不放在宿主（理由见 Attach 上方的注释）。
        if (input.HoveredLink is not null)
        {
            state.ScrollViewer?.Focus(FocusState.Pointer);
        }

        return handle;
    }

    // 被删对象持有焦点时把焦点收回滚动容器，避免键事件沿已脱离的焦点子树消失。
    private static void RestoreFocusAfterRemoval(SurfaceState state, UserControl host, IWorkflowComponent removed)
    {
        if (host.XamlRoot is null
            || Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(host.XamlRoot) is not DependencyObject focused)
        {
            return;
        }
        for (var current = focused; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement { DataContext: var data } && ReferenceEquals(data, removed))
            {
                state.ScrollViewer?.Focus(FocusState.Pointer);
                return;
            }
        }
    }

    // 组件（节点卡片 / 插槽）把落在自己身上的按下交回来路由：这家没有隧道相，组件在表面的冒泡处理器
    // 之前跑，所以句柄只能由组件自己取。target 就是组件本身，`WorkflowInput.Chain` 里
    // slot → node → tree 那条链才走得通。解析不出宿主/树时返回 null，调用方按「没否决」处理。
    internal static WorkflowEventHandle? RouteComponentPress(
        DependencyObject? control, IWorkflowComponent component, PointerRoutedEventArgs e)
    {
        var host = ResolveSurfaceHost(control);
        if (host?.GetValue(StateProperty) is not SurfaceState state
            || host.DataContext is not ITreeComponent tree
            || state.ScrollViewer is null)
        {
            return null;
        }

        var (x, y) = ToCanvasLocalCoordinates(state, e, tree.Layout);
        var properties = e.GetCurrentPoint(host).Properties;
        var clickCount = state.ClickTracker.Next(x, y,
            properties.IsLeftButtonPressed ? 0 : properties.IsRightButtonPressed ? 1 : 2);
        var handle = WinUiInputMapper.Pressed(
            WorkflowInput.For(tree), x, y, 0, host, component,
            e.KeyModifiers, properties, clickCount);

        // 标记这一笔已路由：表面那两处（平移、连线）到此为止，不重复路由同一个物理按下。
        state.PressRouted = true;
        return handle;
    }

    // 沿父链找启用着本行为的表面宿主 —— 组件把自己那一笔交回表面时用它定位。
    private static UserControl? ResolveSurfaceHost(DependencyObject? control)
    {
        if (control is null)
        {
            return null;
        }

        return EnumerateVisualAncestors(control).OfType<UserControl>().FirstOrDefault(GetIsEnabled);
    }

    // 指针底下是什么，由适配器回答 —— 节点和插槽也是答案的一部分。只认连线的话，路由的 Target 就永远
    // 只是「连线或空白」，`WorkflowInput.Chain` 里 slot → node → tree 那条链于是永远走不到。
    private static IWorkflowComponent? ResolveTarget(
        DependencyObject? hit, ITreeComponent tree, double x, double y, double radius)
    {
        for (var current = hit; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            switch (current)
            {
                case FrameworkElement { DataContext: INodeComponent node }:
                    return node;
                case FrameworkElement { DataContext: ISlotComponent slot }:
                    return slot;
            }
        }

        return tree.HitTestVisibleLinks(x, y, radius);
    }

    private static void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        if (IsMinimapSourceWhileIdle(state, e.OriginalSource))
        {
            return;
        }

        if (state.IsPanning)
        {
            state.IsPanning = false;
            ClearPanPrefetch(host.DataContext as ITreeComponent);
            e.Handled = true;
            return;
        }

        if (host.DataContext is not ITreeComponent viewModel)
        {
            return;
        }

        viewModel.VirtualLink.Sender.State &= ~SlotState.PreviewSender;
        viewModel.ResetVirtualLinkCommand.Execute(null);

        // 松手也进输入面：谁要收「这次手势结束了」就订它，输入面自己不做任何事。
        RoutePointer(state, viewModel, e, host, e.OriginalSource as DependencyObject,
            PointerRouteKind.Released);
    }

    private static void OnScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not ScrollViewer viewer)
        {
            return;
        }

        var host = EnumerateVisualAncestors(viewer).OfType<UserControl>().FirstOrDefault(GetIsEnabled);
        if (host is null || host.GetValue(StateProperty) is not SurfaceState state)
        {
            return;
        }

        // 布局趟之后视口尺寸才落定（ScrollViewer.ViewportWidth 中途会滞后）；延到 Low 优先级再量滚动条厚度。
        host.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!GetIsEnabled(host)
                || host.GetValue(StateProperty) is not SurfaceState currentState
                || !ReferenceEquals(currentState, state))
            {
                return;
            }

            // 模板与内容呈现器在布局趟之后才稳定；此时再估一次宿主，只在引用变化时重挂。
            RefreshWheelBinding(currentState);
            if (host.DataContext is ITreeComponent viewModel)
            {
                UpdateMinimapOverlay(viewModel, currentState);
            }
        });
    }

    private static void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (sender is not ScrollViewer viewer)
        {
            return;
        }

        var host = EnumerateVisualAncestors(viewer).OfType<UserControl>().FirstOrDefault(GetIsEnabled);
        if (host is null)
        {
            return;
        }

        // 滚动落地后才清目标；Refresh 里的 ApplyLayout 于是回到 ActualOffset，与已落地的滚动对齐。
        if (host.GetValue(StateProperty) is SurfaceState state)
        {
            TryClearPendingScroll(state);
        }

        if (e.IsIntermediate)
        {
            // 中间帧只更新滚动反馈：名称域、菜单资源、视口恢复都不会在滚动途中变化，全量 Refresh 放到落地那一帧。
            if (host.GetValue(StateProperty) is SurfaceState scrollState)
            {
                RefreshScrollFeedback(host, scrollState);
            }

            return;
        }

        RefreshCore(host, resolveParts: false);
    }

    // 滚动中间帧的轻量路径：翻译与可见区跟着滚，但不重解析部件、不接线、不排恢复。
    private static void RefreshScrollFeedback(UserControl host, SurfaceState state)
    {
        if (host.DataContext is not ITreeComponent)
        {
            return;
        }

        ApplyLayout(host, state, pushParts: false);
        UpdateVisibleRegion(host, state);
    }

    private static void OnCanvasPanMoved(UserControl host, SurfaceState state, PointerRoutedEventArgs e)
    {
        if (!state.IsPanning || state.ScrollViewer is null || host.DataContext is not ITreeComponent viewModel)
        {
            return;
        }

        if (!IsPanStillActive(host, e))
        {
            state.IsPanning = false;
            ClearPanPrefetch(viewModel);
            state.PointerPressSource?.ReleasePointerCaptures();
            return;
        }

        var current = e.GetCurrentPoint(host).Position;
        var desiredX = state.PanStartOffset.X + (state.PanStart.X - current.X);
        var desiredY = state.PanStartOffset.Y + (state.PanStart.Y - current.Y);
        var maxH = GetHorizontalScrollMaximum(state.ScrollViewer);
        var maxV = GetVerticalScrollMaximum(state.ScrollViewer);

        var newOffsetX = WorkflowSurfaceMath.ClampScrollOffset(
            desiredX, maxH, viewModel.Layout, horizontal: true, extendRatio: WorkflowSurfaceMath.DefaultPanExtendRatio);
        var newOffsetY = WorkflowSurfaceMath.ClampScrollOffset(
            desiredY, maxV, viewModel.Layout, horizontal: false, extendRatio: WorkflowSurfaceMath.DefaultPanExtendRatio);
        var layoutChanged = newOffsetX != desiredX || newOffsetY != desiredY;

        if (layoutChanged)
        {
            ApplyLayout(host, state);
            // 画布的长大要先落进布局，ScrollViewer 的 Extent 才会跟着变 —— 否则这里读到的仍是旧范围，
            // 下面那次 ChangeView 会按旧 max 落短，拖到边缘再松手时画面就被扯回旧边界。
            state.Canvas?.UpdateLayout();
            state.ScrollViewer.UpdateLayout();
            host.UpdateLayout();
            maxH = GetHorizontalScrollMaximum(state.ScrollViewer);
            maxV = GetVerticalScrollMaximum(state.ScrollViewer);
            newOffsetX = Math.Min(newOffsetX, maxH);
            newOffsetY = Math.Min(newOffsetY, maxV);
            state.PanStart = current;
            state.PanStartOffset = new Windows.Foundation.Point(
                WorkflowSurfaceMath.ClampValue(newOffsetX, 0, maxH),
                WorkflowSurfaceMath.ClampValue(newOffsetY, 0, maxV));
        }

        var appliedOffsetX = WorkflowSurfaceMath.ClampValue(newOffsetX, 0, maxH);
        var appliedOffsetY = WorkflowSurfaceMath.ClampValue(newOffsetY, 0, maxV);

        RequestScroll(state, appliedOffsetX, appliedOffsetY);
        state.PanStart = current;
        state.PanStartOffset = new Windows.Foundation.Point(appliedOffsetX, appliedOffsetY);
        var viewportWidth = state.ScrollViewer.ViewportWidth;
        var viewportHeight = state.ScrollViewer.ViewportHeight;
        viewModel.PrepareVirtualizePanPrefetch(appliedOffsetX, appliedOffsetY, viewportWidth, viewportHeight);
        VirtualizeAtScroll(viewModel, appliedOffsetX, appliedOffsetY, viewportWidth, viewportHeight);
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

    // 当前逻辑上的滚动位置：有在途请求时取目标，否则取 ScrollViewer 实际值。
    // 所有「读当前位置」的地方都经它，避免在 ChangeView 落地前读到旧值（平移起点、指针换算、可见区、装饰器）。
    private static double EffectiveScrollX(SurfaceState state)
        => state.ScrollViewer is { } viewer
            ? (double.IsNaN(state.PendingScrollX) ? viewer.HorizontalOffset : state.PendingScrollX)
            : 0d;

    private static double EffectiveScrollY(SurfaceState state)
        => state.ScrollViewer is { } viewer
            ? (double.IsNaN(state.PendingScrollY) ? viewer.VerticalOffset : state.PendingScrollY)
            : 0d;

    // ChangeView 落地后清掉目标；两轴独立，按 0.5 的容差判断。
    private static void TryClearPendingScroll(SurfaceState state)
    {
        if (state.ScrollViewer is not { } viewer)
        {
            state.PendingScrollX = double.NaN;
            state.PendingScrollY = double.NaN;
            return;
        }

        var maxH = GetHorizontalScrollMaximum(viewer);
        var maxV = GetVerticalScrollMaximum(viewer);

        // 到达目标，或目标已经落在当前可滚范围外（ScrollViewer 会夹取，永远到不了）——两种情况都要清掉，
        // 否则补偿会一直挂在一个到不了的位置上，画面与实际滚动永久错开。
        if (!double.IsNaN(state.PendingScrollX)
            && (Math.Abs(viewer.HorizontalOffset - state.PendingScrollX) <= 0.5
                || state.PendingScrollX < -0.5
                || state.PendingScrollX > maxH + 0.5))
        {
            state.PendingScrollX = double.NaN;
        }

        if (!double.IsNaN(state.PendingScrollY)
            && (Math.Abs(viewer.VerticalOffset - state.PendingScrollY) <= 0.5
                || state.PendingScrollY < -0.5
                || state.PendingScrollY > maxV + 0.5))
        {
            state.PendingScrollY = double.NaN;
        }

        if (double.IsNaN(state.PendingScrollX) && double.IsNaN(state.PendingScrollY))
        {
            state.PendingScrollTimer?.Stop();
        }
    }

    // 所有滚动写入的唯一入口。先记目标、让 ApplyLayout 把内容按「目标位置」摆好，再交 ChangeView；
    // 这样 ChangeView 异步落地的那一两帧里画面已经停在目标处，落地只是把补偿收回，不会再跳一次。
    // 别的控件（小地图）也要走同一个写入口：否则它的 ChangeView 会绕过在途补偿，留在途目标把画面钉在旧位置。
    internal static bool TryRequestScroll(DependencyObject source, double x, double y)
    {
        var host = EnumerateVisualAncestors(source).OfType<UserControl>().FirstOrDefault(GetIsEnabled);
        if (host?.GetValue(StateProperty) is not SurfaceState state)
        {
            return false;
        }

        RequestScroll(state, x, y);
        return true;
    }

    // 在途目标的兜底寿命：ChangeView 正常落地时由 TryClearPendingScroll 立即清；这里只处理
    // 「被夹取/被忽略/用户途中拖动滚动条」这几种不会自己到达目标的情况。
    private static void ArmPendingScrollTimer(SurfaceState state)
    {
        if (state.ScrollViewer is not { } viewer)
        {
            return;
        }

        if (state.PendingScrollTimer is null)
        {
            var timer = viewer.DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(150);
            timer.IsRepeating = false;
            state.PendingScrollTick ??= (_, _) =>
            {
                if (state.Host is not { } host
                    || (double.IsNaN(state.PendingScrollX) && double.IsNaN(state.PendingScrollY)))
                {
                    return;
                }

                state.PendingScrollX = double.NaN;
                state.PendingScrollY = double.NaN;
                Refresh(host);
            };
            timer.Tick += state.PendingScrollTick;
            state.PendingScrollTimer = timer;
        }

        state.PendingScrollTimer.Stop();
        state.PendingScrollTimer.Start();
    }

    private static void RequestScroll(SurfaceState state, double? x, double? y)
    {
        if (state.ScrollViewer is not { } viewer)
        {
            return;
        }

        if (x is { } targetX) state.PendingScrollX = targetX;
        if (y is { } targetY) state.PendingScrollY = targetY;

        if (state.Host is { } host && host.DataContext is ITreeComponent)
        {
            ApplyLayout(host, state);
        }

        viewer.ChangeView(x, y, null, disableAnimation: true);
        ArmPendingScrollTimer(state);
    }

    private static void ApplyLayout(UserControl host, SurfaceState state, bool pushParts = true)
    {
        if (host.DataContext is not ITreeComponent viewModel || state.Canvas is null)
        {
            return;
        }

        var translateX = viewModel.Layout.ActualOffset.Horizontal;
        var translateY = viewModel.Layout.ActualOffset.Vertical;

        // 在途滚动：内容当帧就按目标位置摆放，抵消 ChangeView 落地前的时差（负向扩画布时 ActualOffset 也变了）。
        if (state.ScrollViewer is { } pendingViewer)
        {
            if (!double.IsNaN(state.PendingScrollX))
            {
                translateX -= state.PendingScrollX - pendingViewer.HorizontalOffset;
            }

            if (!double.IsNaN(state.PendingScrollY))
            {
                translateY -= state.PendingScrollY - pendingViewer.VerticalOffset;
            }
        }

        // 翻译没变时跳过三处写入（复用变换、DP 写入会传播到所有绑定视图）：纯滚动不改变 ActualOffset。
        if (!state.HasTranslation || translateX != state.LastTranslateX || translateY != state.LastTranslateY)
        {
            var transform = state.CanvasTransform ??= new TranslateTransform();
            transform.X = translateX;
            transform.Y = translateY;

            // WinUI 子元素（不同于 WPF）不把 RenderTransform 绑到 CanvasTransformBehavior.Transform；直接经合成变换把偏移应用到画布（布局感知的做法）。
            state.Canvas.Translation = new System.Numerics.Vector3(
                (float)translateX,
                (float)translateY,
                0f);

            WorkflowCanvasTransformBehavior.Apply(host, transform);

            state.LastTranslateX = translateX;
            state.LastTranslateY = translateY;
            state.HasTranslation = true;
        }

        if (!pushParts)
        {
            return;
        }

        UpdateGridDecorator(viewModel, state);
        UpdateMinimapOverlay(viewModel, state);
    }

    private static void UpdateVisibleRegion(UserControl host, SurfaceState state)
    {
        if (state.IsVisibleRegionUpdateQueued)
        {
            return;
        }

        state.IsVisibleRegionUpdateQueued = true;

        var accepted = host.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            state.IsVisibleRegionUpdateQueued = false;

            if (!GetIsEnabled(host)
                || host.GetValue(StateProperty) is not SurfaceState currentState
                || !ReferenceEquals(currentState, state))
            {
                return;
            }

            // 恢复未落地前不要用当前（还没滚过去的）位置覆盖 ViewportOffset；
            // 恢复成功后 afterRestore 会再推一次真正的视口。
            if (state.Restore?.HasPendingRestore == true)
            {
                return;
            }

            ApplyVisibleRegion(host, state);
        });

        // 入队被拒时旗标要立刻放回 —— 它是在回调里清的，而回调只有被接受才会跑。否则这次拒绝会变成永久：
        // 可见区域从此再也不重算，画布停在旧的一批视图上（或干脆空着）。
        if (!accepted)
        {
            state.IsVisibleRegionUpdateQueued = false;
            System.Diagnostics.Debug.WriteLine(
                "WorkflowSurfaceBehavior: the dispatcher refused the visible-region update; the canvas keeps the views it has.");
        }
    }

    private static void ApplyVisibleRegion(UserControl host, SurfaceState state)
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
            SurfaceMetricsPush.PushMinimap(ReadMinimapMetrics(metrics, state.ScrollViewer), minimap, viewModel);
        }

        // 有在途滚动时按目标位置算可见区：内容当帧已经在目标处（见 ApplyLayout 的补偿）。
        SurfaceMetricsPush.PushViewport(metrics, viewModel);
    }

    /// <summary>Re-run viewport virtualization against a committed scroll offset after a zoom. The
    /// helper otherwise virtualizes on its ~10fps dirty timer / the Low-priority viewport queue, so
    /// pooled node/link views lag the freshly collapsed anchors; <see cref="Virtualize"/> has no
    /// equality short-circuit (always rebuilds; the spatial extension re-entrancy-guards itself), so
    /// this keeps VisibleItems in lock-step with the committed zoom even when the window is unchanged.</summary>
    private static void VirtualizeAtScroll(ITreeComponent viewModel,
        double scrollX, double scrollY, double viewportW, double viewportH)
    {
        var layout = viewModel.Layout;
        var helper = viewModel.GetHelper();
        var next = new Viewport(
            WorkflowSurfaceMath.ToCanvasLocal(scrollX, layout.ActualOffset.Horizontal),
            WorkflowSurfaceMath.ToCanvasLocal(scrollY, layout.ActualOffset.Vertical),
            viewportW, viewportH);
        if (helper.Viewport.Equals(next))
        {
            helper.Virtualize(next);
        }
        else
        {
            helper.Viewport = next;
        }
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

        if (TryHostRulerOverlay(viewer, ruler, decorator))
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

        var width = Math.Max(0, viewer.ActualWidth - MeasureScrollBarThickness(viewer, Orientation.Vertical));
        var height = Math.Max(0, viewer.ActualHeight - MeasureScrollBarThickness(viewer, Orientation.Horizontal));
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var rect = viewer.TransformToVisual(target).TransformBounds(new Windows.Foundation.Rect(0, 0, viewer.ActualWidth, viewer.ActualHeight));
        target.Clip = new RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(rect.X, rect.Y, Math.Min(rect.Width, width), Math.Min(rect.Height, height))
        };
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

    private static bool TryHostRulerOverlay(ScrollViewer viewer, FrameworkElement ruler, FrameworkElement? decorator)
    {
        var presenter = FindTemplatePresenter(viewer);
        if (presenter is null || VisualTreeHelper.GetParent(presenter) is not Grid panel)
        {
            return false;
        }

        var verticalBar = FindTemplateScrollBar(viewer, viewer, "VerticalScrollBar");
        var horizontalBar = FindTemplateScrollBar(viewer, viewer, "HorizontalScrollBar");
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

        var existingIndex = panel.Children.IndexOf(ruler);
        if (existingIndex > presenterIndex && existingIndex < firstBarIndex)
        {
            return true;
        }

        if (VisualTreeHelper.GetParent(ruler) is Panel oldParent)
        {
            oldParent.Children.Remove(ruler);
        }
        else if (ruler.Parent is Panel logicalParent)
        {
            logicalParent.Children.Remove(ruler);
        }
        else if (decorator is Panel decoratorPanel && decoratorPanel.Children.Contains(ruler))
        {
            decoratorPanel.Children.Remove(ruler);
        }

        firstBarIndex = Math.Min(panel.Children.IndexOf(verticalChild), panel.Children.IndexOf(horizontalChild));
        Grid.SetRow(ruler, 0);
        Grid.SetColumn(ruler, 0);
        Grid.SetRowSpan(ruler, Math.Max(1, panel.RowDefinitions.Count));
        Grid.SetColumnSpan(ruler, Math.Max(1, panel.ColumnDefinitions.Count));
        ruler.HorizontalAlignment = HorizontalAlignment.Stretch;
        ruler.VerticalAlignment = VerticalAlignment.Stretch;
        ruler.IsHitTestVisible = false;
        Canvas.SetZIndex(ruler, 0);
        panel.Children.Insert(Math.Clamp(firstBarIndex, 0, panel.Children.Count), ruler);
        return true;
    }

    private static void RestoreRulerOverlay(FrameworkElement? decorator, FrameworkElement ruler)
    {
        if (decorator is not Panel panel || panel.Children.Contains(ruler))
        {
            return;
        }

        if (VisualTreeHelper.GetParent(ruler) is Panel oldParent)
        {
            oldParent.Children.Remove(ruler);
        }
        else if (ruler.Parent is Panel logicalParent)
        {
            logicalParent.Children.Remove(ruler);
        }

        Canvas.SetZIndex(ruler, 100);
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

    private static ScrollBar? FindTemplateScrollBar(DependencyObject root, ScrollViewer owner, string name)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollContentPresenter)
            {
                continue;
            }

            if (child is ScrollBar bar && string.Equals(bar.Name, name, StringComparison.Ordinal))
            {
                return bar;
            }

            if (FindTemplateScrollBar(child, owner, name) is { } nested)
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
        if (state.MinimapOverlay is not IWorkflowMinimapOverlay minimap || state.ScrollViewer is not { } viewer)
        {
            return;
        }

        SurfaceMetricsPush.PushMinimap(ReadMinimapMetrics(ReadMetrics(viewModel, state), viewer), minimap, viewModel);
    }

    // 平台读数 → Core 的快照。可用右/上/下边缘的减法在 SurfaceMetrics.Create 里，本类只报事实；
    // 滚动偏移取逻辑目标（EffectiveScroll）—— ChangeView 未落地时 HorizontalOffset 还是旧值。
    private static SurfaceMetrics ReadMetrics(ITreeComponent viewModel, SurfaceState state)
    {
        if (state.ScrollViewer is not { } viewer)
        {
            return default;
        }

        var overlayWidth = state.MinimapOverlay?.ActualWidth ?? viewer.ActualWidth;
        var overlayHeight = state.MinimapOverlay?.ActualHeight ?? viewer.ActualHeight;
        var rulerBand = state.GridDecorator is IWorkflowGridDecorator decorator ? decorator.RulerBand : 0d;
        var margin = state.MinimapOverlay is IWorkflowMinimapOverlay minimap ? minimap.MinimapMargin : 0d;

        return SurfaceMetrics.Create(
            EffectiveScrollX(state),
            EffectiveScrollY(state),
            viewModel.Layout.ActualOffset.Horizontal,
            viewModel.Layout.ActualOffset.Vertical,
            viewer.ViewportWidth,
            viewer.ViewportHeight,
            overlayWidth,
            overlayHeight,
            rulerBand,
            VerticalScrollBarThickness(viewer),
            HorizontalScrollBarThickness(viewer),
            margin);
    }

    // 小地图自己是铺满表面的画布元素，视口块要跟真实渲染尺寸走：窗口缩小时 ScrollViewer.ViewportWidth
    // 可能报有效/更大的值，ActualWidth/Height 才是落定的可见区（与缩略图自己的 OnScrollViewerResized 一致）。
    private static SurfaceMetrics ReadMinimapMetrics(SurfaceMetrics metrics, ScrollViewer viewer)
        => metrics with
        {
            ViewportWidth = Math.Max(0, viewer.ActualWidth),
            ViewportHeight = Math.Max(0, viewer.ActualHeight),
        };

    // 优先量模板里那条 ScrollBar 的实际渲染厚度：WinUI 的 conscious 滚动条可能叠在内容上，
    // 此时 ViewportWidth 不会变小、视口差额为 0，但“让开滚动条”仍要求把这段宽度扣掉。
    // 找不到模板里的 ScrollBar（自定义模板）时退回 Actual − Viewport 的差额，两者取大。
    private static double VerticalScrollBarThickness(ScrollViewer viewer)
        => MeasureScrollBarThickness(viewer, Orientation.Vertical);

    private static double HorizontalScrollBarThickness(ScrollViewer viewer)
        => MeasureScrollBarThickness(viewer, Orientation.Horizontal);

    private static double MeasureScrollBarThickness(ScrollViewer viewer, Orientation orientation)
    {
        var vertical = orientation == Orientation.Vertical;
        if (vertical
            ? viewer.ComputedVerticalScrollBarVisibility != Visibility.Visible
            : viewer.ComputedHorizontalScrollBarVisibility != Visibility.Visible)
        {
            return 0d;
        }

        var bar = FindTemplateScrollBar(viewer, orientation);
        var barThickness = bar is null ? 0d : vertical ? bar.ActualWidth : bar.ActualHeight;
        var layoutThickness = vertical
            ? (viewer.ViewportWidth > 0 ? viewer.ActualWidth - viewer.ViewportWidth : 0d)
            : (viewer.ViewportHeight > 0 ? viewer.ActualHeight - viewer.ViewportHeight : 0d);
        return Math.Max(0, Math.Max(barThickness, layoutThickness));
    }

    // 只在 ScrollViewer 自己的模板里找：内容区（ScrollContentPresenter）里的列表自带滚动条，不能算成表面这台。
    private static ScrollBar? FindTemplateScrollBar(DependencyObject root, Orientation orientation)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollContentPresenter)
            {
                continue;
            }

            if (child is ScrollBar bar && bar.Orientation == orientation)
            {
                return bar;
            }

            if (FindTemplateScrollBar(child, orientation) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static double GetHorizontalScrollMaximum(ScrollViewer scrollViewer)
        => WorkflowSurfaceMath.ScrollMax(scrollViewer.ExtentWidth, scrollViewer.ViewportWidth);

    private static double GetVerticalScrollMaximum(ScrollViewer scrollViewer)
        => WorkflowSurfaceMath.ScrollMax(scrollViewer.ExtentHeight, scrollViewer.ViewportHeight);

    private static bool ShouldStartPan(PointerRoutedEventArgs e, SurfaceState state)
    {
        var properties = e.GetCurrentPoint(state.ScrollViewer!).Properties;
        return (properties.IsLeftButtonPressed || properties.IsMiddleButtonPressed)
            && IsSurfaceBlankInteraction(e.OriginalSource as DependencyObject, state);
    }

    private static bool IsPanStillActive(UserControl host, PointerRoutedEventArgs e)
    {
        var properties = e.GetCurrentPoint(host).Properties;
        return properties.IsLeftButtonPressed || properties.IsMiddleButtonPressed;
    }

    private static bool IsSurfaceBlankInteraction(DependencyObject? source, SurfaceState state)
    {
        if (source is null)
        {
            return false;
        }

        if (IsWorkflowNodeOrSlotVisual(source))
        {
            return false;
        }

        var ancestors = EnumerateVisualAncestors(source).ToArray();
        if (ancestors.Any(IsWorkflowNodeOrSlotVisual))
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
                || string.Equals(x.GetType().Name, "ScrollContentPresenter", StringComparison.Ordinal));
    }

    private static bool IsWorkflowNodeOrSlotVisual(DependencyObject source)
        => source is FrameworkElement { DataContext: INodeComponent or ISlotComponent };

    // 只为「空白处平移」判定做连线识别：指针下是哪条连线由共享命中判定（LinkHitTestEx）决定。这里 DataContext 就够 —— 连线视图的内容会继承它；原先把类名当兜底是多余的，还让这条路径变成字符串类型化。
    private static bool IsWorkflowLinkVisual(DependencyObject source)
        => source is FrameworkElement { DataContext: ILinkComponent };

    // Whether a press actually happened over the canvas's own scroll container — the side bar's buttons
    // and lists are siblings of it, not descendants, and must keep their own clicks and focus.
    private static bool IsWithinScrollViewer(DependencyObject? source, ScrollViewer viewer)
    {
        if (source is null) return false;
        if (ReferenceEquals(source, viewer)) return true;

        foreach (var ancestor in EnumerateVisualAncestors(source))
        {
            if (ReferenceEquals(ancestor, viewer)) return true;
        }

        return false;
    }

    private static IEnumerable<DependencyObject> EnumerateVisualAncestors(DependencyObject source)
    {
        var current = VisualTreeHelper.GetParent(source);
        while (current is not null)
        {
            yield return current;
            current = VisualTreeHelper.GetParent(current);
        }
    }

    }
