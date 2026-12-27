using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using PlatformInput = Avalonia.Input;
using Wf = VeloxDev.WorkflowSystem;
using WfInput = VeloxDev.WorkflowSystem.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

public sealed class WorkflowSurfaceBehavior : AvaloniaObject
{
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
        public Control? GridDecorator => Parts.Get<Control>(WorkflowSurfacePart.GridDecorator);
        public Control? MinimapOverlay => Parts.Get<Control>(WorkflowSurfacePart.MinimapOverlay);
        public Control? PointerPressSource => Parts.Get<Control>(WorkflowSurfacePart.PointerPressSource);

        // 刚刚那一次按下建出来的句柄。路由在隧道相、比节点与插槽的处理器更早，所以句柄现成 ——
        // 组件行为读它就知道订阅者有没有否决这一笔。每次按下都会重写，不会拿到上一笔的。
        public WorkflowEventHandle? PressHandle { get; set; }
        public EventHandler<PlatformInput.PointerWheelEventArgs>? ZoomHandler { get; set; }

        // 刻度层由适配器在装饰器视觉树里按约定名找出来托管；找不到模板槽位时退回裁剪兜底。
        public Control? RulerOverlay { get; set; }
        public Control? ClippedRulerFallback { get; set; }
        public Geometry? SavedRulerClip { get; set; }

        // 视口恢复状态机：捕获、排队、只恢复一次都在 Core，本类只提供延迟与落点。
        public SurfaceViewportRestoreCore? Restore { get; set; }

        // 上一次刷新采到的定位输入。ScrollChanged 会在同一偏移上重复触发，五项都没变就整趟跳过。
        public bool LayoutValid { get; set; }
        public bool ForceRefresh { get; set; } = true;
        public ITreeComponent? LastTree { get; set; }
        public Vector LastScrollOffset { get; set; }
        public Avalonia.Size LastViewport { get; set; }
        public Avalonia.Size LastExtent { get; set; }
        public double LastActualOffsetX { get; set; }
        public double LastActualOffsetY { get; set; }

        // 部件解析结果按名字缓存：名字没变就不必每次滚动都沿名字域重找五个控件。
        public bool PartsResolved { get; set; }
        public string? ResolvedScrollViewerName { get; set; }
        public string? ResolvedCanvasName { get; set; }
        public string? ResolvedGridDecoratorName { get; set; }
        public string? ResolvedMinimapOverlayName { get; set; }
        public string? ResolvedPointerPressSourceName { get; set; }

        // 复用同一件变换：每次换成新对象会让每个节点/连线视图重推自己的 RenderTransform。
        public TransformGroup? CanvasTransform { get; set; }
        public TranslateTransform? CanvasTranslate { get; set; }
        public Canvas? TransformCanvas { get; set; }

        // 视口恢复的宿主与回调只建一次，不必每次刷新各分配一个对象与闭包。
        public AvaloniaViewportRestoreHost? RestoreHost { get; set; }
        public SurfaceViewportRestoreHostProxy RestoreProxy { get; } = new();
        public WorkflowSurfaceComposition? Surface { get; set; }
        public Action? RestoreAction { get; set; }

        // 悬停时取焦点的那个连线控件（引用比较，避免每次指针移动都重复 Focus）。
        public Control? HoverFocus { get; set; }

        // 宿主本身：悬停焦点在连线可视对象不可聚焦时的落点（模板/Trimmed 的连线视图就是这种）。
        public UserControl? Host { get; set; }

        // 连线右键菜单：菜单由模板声明（条目归用户，见 LinkMenuProperty），订阅、定位、弹出、挂起都在这里。
        public ContextMenu? LinkMenu { get; set; }
        public ILinkComponent? MenuLink { get; set; }

        // 这棵树的输入路由：菜单开着时由它挂起指针跟踪，接线的那两个订阅也从它来。
        public WorkflowInput? Input { get; set; }

        // 挂在输入路由上的画布滚动口。本类拥有它、宿主拿它去滚；换树时连同 Input 一起换新。
        public IWorkflowSurfaceScroller? Scroller { get; set; }

        public EventHandler<WfInput.PointerPressedEventArgs>? MenuPressed { get; set; }
        public EventHandler<ILinkComponent>? MenuLinkRemoved { get; set; }
        public EventHandler<INodeComponent>? NodeRemoved { get; set; }
        public EventHandler<RoutedEventArgs>? MenuOpened { get; set; }
        public EventHandler<RoutedEventArgs>? MenuClosed { get; set; }
    }

    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<WorkflowSurfaceBehavior, UserControl, bool>("IsEnabled");

    public static readonly AttachedProperty<string?> ScrollViewerNameProperty =
        AvaloniaProperty.RegisterAttached<WorkflowSurfaceBehavior, UserControl, string?>("ScrollViewerName");

    public static readonly AttachedProperty<string?> CanvasNameProperty =
        AvaloniaProperty.RegisterAttached<WorkflowSurfaceBehavior, UserControl, string?>("CanvasName");

    public static readonly AttachedProperty<string?> GridDecoratorNameProperty =
        AvaloniaProperty.RegisterAttached<WorkflowSurfaceBehavior, UserControl, string?>("GridDecoratorName");

    public static readonly AttachedProperty<string?> PointerPressSourceNameProperty =
        AvaloniaProperty.RegisterAttached<WorkflowSurfaceBehavior, UserControl, string?>("PointerPressSourceName");

    public static readonly AttachedProperty<string?> MinimapOverlayNameProperty =
        AvaloniaProperty.RegisterAttached<WorkflowSurfaceBehavior, UserControl, string?>("MinimapOverlayName");

    public static readonly AttachedProperty<bool> ZoomEnabledProperty =
        AvaloniaProperty.RegisterAttached<WorkflowSurfaceBehavior, UserControl, bool>("ZoomEnabled");

    private static readonly AttachedProperty<SurfaceState?> StateProperty =
        AvaloniaProperty.RegisterAttached<WorkflowSurfaceBehavior, UserControl, SurfaceState?>("State");

    static WorkflowSurfaceBehavior()
    {
        IsEnabledProperty.Changed.AddClassHandler<UserControl>(OnIsEnabledChanged);
        ZoomEnabledProperty.Changed.AddClassHandler<UserControl>(OnZoomEnabledChanged);
        // 菜单键可能在 IsEnabled 之后才写到元素上（XAML 属性顺序），所以它自己也要触发一次重查。
        LinkMenuKeyProperty.Changed.AddClassHandler<UserControl>((control, _) => Refresh(control));
    }

    public static bool GetIsEnabled(AvaloniaObject element) => element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(AvaloniaObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    public static bool GetZoomEnabled(AvaloniaObject element) => element.GetValue(ZoomEnabledProperty);

    public static void SetZoomEnabled(AvaloniaObject element, bool value) => element.SetValue(ZoomEnabledProperty, value);

    /// <summary>
    /// Resource key of the context menu a right press on a link opens. The entries are the user's — declare a
    /// <see cref="ContextMenu"/> resource under that key, put its items in it, and name the key here; the surface
    /// resolves which link, positions the menu, opens it, and suspends the tree's <see cref="WorkflowInput"/> while it is open.
    /// <para>
    /// A key rather than the menu itself: this property sits on the surface's own root element, and a
    /// <c>{StaticResource}</c> there would be resolved before the very resource dictionary that defines it.
    /// </para>
    /// </summary>
    public static readonly AttachedProperty<string?> LinkMenuKeyProperty =
        AvaloniaProperty.RegisterAttached<WorkflowSurfaceBehavior, UserControl, string?>("LinkMenuKey");

    public static string? GetScrollViewerName(AvaloniaObject element) => element.GetValue(ScrollViewerNameProperty);

    public static void SetScrollViewerName(AvaloniaObject element, string? value) => element.SetValue(ScrollViewerNameProperty, value);

    public static string? GetCanvasName(AvaloniaObject element) => element.GetValue(CanvasNameProperty);

    public static void SetCanvasName(AvaloniaObject element, string? value) => element.SetValue(CanvasNameProperty, value);

    public static string? GetGridDecoratorName(AvaloniaObject element) => element.GetValue(GridDecoratorNameProperty);

    public static void SetGridDecoratorName(AvaloniaObject element, string? value) => element.SetValue(GridDecoratorNameProperty, value);

    public static string? GetPointerPressSourceName(AvaloniaObject element) => element.GetValue(PointerPressSourceNameProperty);

    public static void SetPointerPressSourceName(AvaloniaObject element, string? value) => element.SetValue(PointerPressSourceNameProperty, value);

    public static string? GetMinimapOverlayName(AvaloniaObject element) => element.GetValue(MinimapOverlayNameProperty);

    public static void SetMinimapOverlayName(AvaloniaObject element, string? value) => element.SetValue(MinimapOverlayNameProperty, value);

    public static string? GetLinkMenuKey(AvaloniaObject element) => element.GetValue(LinkMenuKeyProperty);

    public static void SetLinkMenuKey(AvaloniaObject element, string? value) => element.SetValue(LinkMenuKeyProperty, value);

    public static void Refresh(UserControl host)
    {
        if (!GetIsEnabled(host))
            return;

        var state = host.GetValue(StateProperty) ?? new SurfaceState();
        host.SetValue(StateProperty, state);
        if (ResolveNamedControls(host, state))
            state.ForceRefresh = true;
        EnsureRulerOverlayHosted(state);
        WireLinkMenu(host, state);

        // 部件或树还没就绪：恢复排队要保留，等控件挂上或上下文到位后下一次刷新再来。
        if (host.DataContext is not ITreeComponent viewModel || state.ScrollViewer is not { } viewer)
        {
            CaptureViewportRestore(host, state);
            QueueViewportRestore(host, state);
            return;
        }

        // 定位输入全都没变就整趟跳过 —— ScrollChanged 会在同一偏移上反复触发。
        if (!state.ForceRefresh
            && ReferenceEquals(viewModel, state.LastTree)
            && state.LayoutValid
            && viewer.Offset == state.LastScrollOffset
            && viewer.Viewport == state.LastViewport
            && viewer.Extent == state.LastExtent
            && viewModel.Layout.ActualOffset.Horizontal == state.LastActualOffsetX
            && viewModel.Layout.ActualOffset.Vertical == state.LastActualOffsetY)
        {
            return;
        }

        state.ForceRefresh = false;
        state.LastTree = viewModel;
        state.LayoutValid = true;
        state.LastScrollOffset = viewer.Offset;
        state.LastViewport = viewer.Viewport;
        state.LastExtent = viewer.Extent;
        state.LastActualOffsetX = viewModel.Layout.ActualOffset.Horizontal;
        state.LastActualOffsetY = viewModel.Layout.ActualOffset.Vertical;

        // 捕获必须早于写回视口位置，否则存档会被当前位置覆盖。
        CaptureViewportRestore(host, state);

        // 一次 Refresh 只量一次表面读数，三个推送共用同一份快照。
        var metrics = ReadMetrics(viewModel, state);
        ApplyLayout(host, state, viewModel, metrics);
        SurfaceMetricsPush.PushViewport(metrics, viewModel);
        QueueViewportRestore(host, state);
    }

    // 连线右键菜单：**条目由模板声明**（挂在 LinkMenuProperty 上），**接线在这里** —— 订输入路由的
    // PointerPressed、定位、弹出，开着时置 WorkflowInput.IsSuspended、收起时放开，模板因此没有一行
    // 交互代码。菜单指着的那条线离树时树报 LinkRemoved，这里收自己那份。
    private static void WireLinkMenu(UserControl host, SurfaceState state)
    {
        // 资源在 attach 之后才一定就绪（第一次 Refresh 可能早于 Resources 解析完），所以每次 Refresh 都重查一次。
        var key = GetLinkMenuKey(host);
        ContextMenu? menu = null;
        if (key is { Length: > 0 } && host.TryFindResource(key, out var found))
        {
            menu = found as ContextMenu;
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

        // 画布滚动归适配器（见 OnPointerWheel）：订阅方被拦下之后从这里滚，不必知道这家用的是 ScrollViewer。
        // 换算、夹取、越界撑大与居中都在 Core，本类只把 ScrollViewer 的读数与写入包成宿主。
        var scroller = new SurfaceScrollerCore(new AvaloniaSurfaceScrollHost(state));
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
            if (ReferenceEquals(state.MenuLink, link)) state.LinkMenu?.Close();
            RestoreFocusAfterRemoval(host, link);
        };
        state.NodeRemoved = (_, node) => RestoreFocusAfterRemoval(host, node);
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

    // 右键落在表面上，而弹出要屏幕坐标；只有表面同时知道画布与屏幕两件事，所以菜单由表面弹。
    private static void ShowLinkMenu(UserControl host, SurfaceState state, WfInput.PointerPressedEventArgs e)
    {
        // 只有右键、且落在连线上才弹：空白画布没有可操作的对象。
        if (!AvaloniaInputMapper.IsRightButton(e)) return;
        if (e.Target is not ILinkComponent link) return;
        if (state.LinkMenu is null || state.Canvas is null) return;
        if (host.DataContext is not ITreeComponent tree) return;

        // 链上更靠前的一级（连线自己）可以否决这次按下 —— 它说不给菜单，这里就不给。
        if (e.Handle.PreventDefault) return;

        // 画布局部 → 宿主局部的一点：先加 ActualOffset 得到滚动坐标，再由画布换到宿主 —— PlacementRect 相对宿主。
        var scroll = WorkflowSurfaceMath.ToScroll(e.Position.Horizontal, e.Position.Vertical, tree.Layout);
        var point = state.Canvas.TranslatePoint(new Point(scroll.Horizontal, scroll.Vertical), host)
                    ?? new Point(scroll.Horizontal, scroll.Vertical);

        state.MenuLink = link;

        // 菜单的 DataContext 就是这条连线，条目据此绑定命令。
        state.LinkMenu.DataContext = link;
        state.LinkMenu.Placement = PlacementMode.AnchorAndGravity;
        state.LinkMenu.PlacementAnchor = PopupAnchor.TopLeft;
        state.LinkMenu.PlacementGravity = PopupGravity.BottomRight;
        state.LinkMenu.PlacementRect = new Rect(point.X, point.Y, 0, 0);
        state.LinkMenu.Open(host);
    }

    // 路由动作的种类：args 只在路由内部构造一次，调用方不再各分配一个捕获闭包。
    private enum PointerRouteKind
    {
        Entered,
        Moved,
        Exited,
        Pressed,
        Released,
        Wheel,
    }

    // 指针位置换算到连线发布曲线的那个坐标系（canvas-local 锚点空间）：指针在 Canvas 的局部坐标里，
    // 减去 ActualOffset 即连线视图自身的几何空间（见 WorkflowSurfaceMath / 各连线视图的 StartLeft 绑定）。
    // 命中由共享的曲线判定器回答（适配器负责「谁被指到」），事件交给输入路由（负责「谁听到」）。
    //
    // 返回这一笔输入的句柄。句柄是订阅者说「这一次不要框架那一手」的地方，而框架那一手就在调用方手上 ——
    // 平移、拖动、连线、缩放都在路由之后才决定动不动。丢掉句柄，订阅者的否决就没有任何人会读。
    private static WorkflowEventHandle? RoutePointer(
        UserControl host, SurfaceState state, PlatformInput.PointerEventArgs e, PointerRouteKind kind,
        Point? canvasPoint = null)
    {
        if (host.DataContext is not ITreeComponent viewModel || state.Canvas is null)
            return null;

        // The move path already mapped the pointer to the canvas; reuse it rather than map the same event twice.
        var point = canvasPoint ?? e.GetPosition(state.Canvas);
        var layer = (e.Source as Visual)?.ZIndex ?? 0;
        // Canvas-local doubles: the rent resets the pooled Anchor in place, so no Anchor is allocated here.
        var horizontal = point.X - viewModel.Layout.ActualOffset.Horizontal;
        var vertical = point.Y - viewModel.Layout.ActualOffset.Vertical;
        var input = WorkflowInput.For(viewModel);
        var target = ResolveTarget(e.Source, viewModel, horizontal, vertical, input.HitRadius);

        // 一条动作一具（池化）句柄：租用时清零，Route 同步返回后仍可读，下一次同类租用才被复用。
        var modifiers = e.KeyModifiers;
        WorkflowEventHandle handle = kind switch
        {
            PointerRouteKind.Entered => AvaloniaInputMapper.Entered(
                input, horizontal, vertical, layer, host, target, modifiers),
            PointerRouteKind.Moved => AvaloniaInputMapper.Moved(
                input, horizontal, vertical, layer, host, target, modifiers),
            PointerRouteKind.Exited => AvaloniaInputMapper.Exited(
                input, horizontal, vertical, layer, host, modifiers),
            PointerRouteKind.Pressed => AvaloniaInputMapper.Pressed(
                input, horizontal, vertical, layer, state.PointerPressSource ?? host, target,
                e, state.ScrollViewer, ((PlatformInput.PointerPressedEventArgs)e).ClickCount),
            PointerRouteKind.Released => AvaloniaInputMapper.Released(
                input, horizontal, vertical, layer, host, target, e, state.ScrollViewer),
            _ => AvaloniaInputMapper.Wheel(
                input, horizontal, vertical, layer, host, target, modifiers,
                -((PlatformInput.PointerWheelEventArgs)e).Delta.X, ((PlatformInput.PointerWheelEventArgs)e).Delta.Y),
        };

        FocusHoveredLink(input, state);
        return handle;
    }

    // 指针底下是什么，由适配器回答 —— 节点和插槽也是答案的一部分。只认连线的话，路由的 Target 就永远
    // 只是「连线或空白」，`WorkflowInput.Chain` 里 slot → node → tree 那条链于是永远走不到，组件自己的
    // InputRelay 收不到指针，使用方也就没有任何办法在节点的输入上做文章。
    private static IWorkflowComponent? ResolveTarget(
        object? source, ITreeComponent tree, double x, double y, double radius)
    {
        if (source is Visual visual)
        {
            // Self-then-parent chain, walked without the per-call enumerable GetSelfAndVisualAncestors() allocates.
            // Same candidates in the same order; only the allocation differs.
            for (Visual? candidate = visual; candidate is not null; candidate = candidate.GetVisualParent())
            {
                switch (candidate)
                {
                    case StyledElement { DataContext: INodeComponent node }:
                        return node;
                    case StyledElement { DataContext: ISlotComponent slot }:
                        return slot;
                }
            }
        }

        return tree.HitTestVisibleLinks(x, y, radius);
    }

    // 悬停把键盘焦点交给能接住它的东西：Delete 才能沿焦点所在子树冒泡到宿主的键路由。
    // 优先交给画出那条线的控件；它不可聚焦时（**模板与 Trimmed 的连线视图默认就是**）退回宿主本身 ——
    // 否则「悬停 + Delete」在生成出来的工程里根本没有路由，而且不报错。
    // 输入框自己处理 Delete 时事件已被标记、冒泡到宿主前被吃掉，所以编辑文本不受影响。
    // 被删对象可能正持有键盘焦点（悬停聚焦的连线、节点卡里的控件）；先收回表面宿主，
    // 否则焦点掉到空处，Ctrl+Z 等全局键在旧焦点子树里不再经过全局处理。
    private static void RestoreFocusAfterRemoval(UserControl host, IWorkflowComponent removed)
    {
        if (TopLevel.GetTopLevel(host)?.FocusManager?.GetFocusedElement() is not Visual focused) return;
        foreach (var current in focused.GetSelfAndVisualAncestors())
        {
            if (current is StyledElement { DataContext: var data } && ReferenceEquals(data, removed))
            {
                host.Focus();
                return;
            }
        }
    }

    private static void FocusHoveredLink(WorkflowInput input, SurfaceState state)
    {
        var hovered = input.HoveredLink?.HitTarget()?.Visual as IInputElement;
        IInputElement? target = hovered is null
            ? null
            : hovered is { Focusable: true } ? hovered : state.Host;

        if (ReferenceEquals(state.HoverFocus, target))
            return;

        state.HoverFocus = target as Control;
        if (target is { Focusable: true })
            target.Focus();
    }

    // 树刚挂上来且不是上一棵：把它存档里的视口位置排进待恢复（世界 → 滚动）。
    // 必须在 UpdateVisibleRegion 之前 —— 那一步会拿控件当前（还没滚过去的）位置覆盖 ViewportOffset。
    private static void CaptureViewportRestore(UserControl host, SurfaceState state)
    {
        if (host.DataContext is not ITreeComponent viewModel) return;
        state.Restore?.Capture(viewModel);
    }

    // 布局稳定后再滚：DataContext 变化这一刻控件往往还没排版，Extent 还是 0，直接滚会被夹没。
    // 控件也还没解析出来时由 Core 保留待恢复标记 —— 下一次 Refresh 会再排一次，这就是重试。
    private static void QueueViewportRestore(UserControl host, SurfaceState state)
    {
        if (state.Restore is not { } restore)
            return;

        state.RestoreHost ??= new AvaloniaViewportRestoreHost(host, state);
        state.RestoreProxy.Target = state.RestoreHost;
        state.RestoreAction ??= () => UpdateVisibleRegion(host, state);
        restore.Schedule(state.RestoreHost, state.RestoreAction);
    }

    private static void OnIsEnabledChanged(UserControl control, AvaloniaPropertyChangedEventArgs e)
    {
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

        var state = new SurfaceState { Host = control, Restore = new SurfaceViewportRestoreCore() };
        control.SetValue(StateProperty, state);

        // 宿主必须能拿焦点，悬停焦点才有落点、Delete 才有路由。`UserControl` 的 `Focusable` 默认是
        // **false**，所以这里由适配器自己打开 —— 不能指望模板/宿主去设（生成出来的工程不会）。
        control.Focusable = true;
        control.AttachedToVisualTree += OnAttachedToVisualTree;
        control.DetachedFromVisualTree += OnDetachedFromVisualTree;
        control.DataContextChanged += OnDataContextChanged;
        // 按下走隧道相：节点与插槽的处理器在视觉树上更深，冒泡相里它们先跑，那时句柄还不存在。
        // 隧道相从根往下走，这里比谁都早 —— 路由一次、把句柄存进 state，需要它的人去读。
        control.AddHandler(InputElement.PointerPressedEvent, OnPressRoute, RoutingStrategies.Tunnel);
        control.PointerEntered += OnPointerEntered;
        control.PointerMoved += OnPointerMoved;
        control.PointerExited += OnPointerExited;
        // 普通滚轮走宿主的**隧道**相：`ScrollViewer` 是宿主的下代，冒泡相上它先滚，位置与目标于是取的是
        // 滚动之后的值。隧道相排在它前面，与按下那条路由（上面那行）同一个相。
        control.AddHandler(InputElement.PointerWheelChangedEvent, OnPointerWheel, RoutingStrategies.Tunnel);
        control.PointerReleased += OnPointerReleased;
        control.PointerCaptureLost += OnPointerCaptureLost;
        control.KeyUp += OnKeyUp;
        control.KeyDown += OnKeyDown;
        ResolveNamedControls(control, state);
        Refresh(control);
    }

    private static void Detach(UserControl control)
    {
        control.AttachedToVisualTree -= OnAttachedToVisualTree;
        control.DetachedFromVisualTree -= OnDetachedFromVisualTree;
        control.DataContextChanged -= OnDataContextChanged;
        control.RemoveHandler(InputElement.PointerPressedEvent, OnPressRoute);
        control.PointerEntered -= OnPointerEntered;
        control.PointerMoved -= OnPointerMoved;
        control.PointerExited -= OnPointerExited;
        control.RemoveHandler(InputElement.PointerWheelChangedEvent, OnPointerWheel);
        control.PointerReleased -= OnPointerReleased;
        control.PointerCaptureLost -= OnPointerCaptureLost;
        control.KeyUp -= OnKeyUp;
        control.KeyDown -= OnKeyDown;

        if (control.GetValue(StateProperty) is SurfaceState state)
        {
            ReleaseParts(state);
            UnwireLinkMenu(state);
        }

        control.ClearValue(StateProperty);
    }

    private static void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is UserControl control)
        {
            // 重新挂树：名字域与部件都可能换了，下一次刷新不能走“读数没变”的短路。
            if (control.GetValue(StateProperty) is SurfaceState state)
                state.ForceRefresh = true;
            Refresh(control);
        }
    }

    private static void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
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

    private static void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (sender is UserControl control)
        {
            if (control.GetValue(StateProperty) is SurfaceState state)
                state.ForceRefresh = true;
            Refresh(control);
        }
    }

    // 返回「这次解析是否换了部件」。名字不变且每个部件都已解析时直接跳过：滚动路径每个 tick 都会到这里。
    private static bool ResolveNamedControls(UserControl control, SurfaceState state)
    {
        // 状态可能由 Refresh 自己新建（先于 Attach）：绑定没建过就先补上，否则部件会被登记但没人订阅。
        if (state.PartBindings.Count == 0)
        {
            BindParts(control, state);
        }

        var scrollViewerName = GetScrollViewerName(control);
        var canvasName = GetCanvasName(control);
        var gridDecoratorName = GetGridDecoratorName(control);
        var minimapOverlayName = GetMinimapOverlayName(control);
        var pointerPressSourceName = GetPointerPressSourceName(control);

        // 名字与上次相同、且上次每个非空名字都解析到了控件：不必再沿名字域找一遍。
        if (!state.ForceRefresh
            && state.PartsResolved
            && string.Equals(scrollViewerName, state.ResolvedScrollViewerName)
            && string.Equals(canvasName, state.ResolvedCanvasName)
            && string.Equals(gridDecoratorName, state.ResolvedGridDecoratorName)
            && string.Equals(minimapOverlayName, state.ResolvedMinimapOverlayName)
            && string.Equals(pointerPressSourceName, state.ResolvedPointerPressSourceName))
        {
            return false;
        }

        var changed = false;
        changed |= SetPart(state, WorkflowSurfacePart.ScrollViewer,
            ResolveNamed<ScrollViewer>(control, scrollViewerName));
        changed |= SetPart(state, WorkflowSurfacePart.Canvas,
            ResolveNamed<Canvas>(control, canvasName));
        changed |= SetPart(state, WorkflowSurfacePart.GridDecorator,
            ResolveNamed<Control>(control, gridDecoratorName));
        changed |= SetPart(state, WorkflowSurfacePart.MinimapOverlay,
            ResolveNamed<Control>(control, minimapOverlayName));
        changed |= SetPart(state, WorkflowSurfacePart.PointerPressSource,
            ResolveNamed<Control>(control, pointerPressSourceName));

        state.ResolvedScrollViewerName = scrollViewerName;
        state.ResolvedCanvasName = canvasName;
        state.ResolvedGridDecoratorName = gridDecoratorName;
        state.ResolvedMinimapOverlayName = minimapOverlayName;
        state.ResolvedPointerPressSourceName = pointerPressSourceName;

        // 只有一个非空名字真的解析到了控件（或名字本来就留空）才算解析完成；
        // 名字域还没挂上时保持 false，下一次刷新会再找（见 FindNamed 的说明）。
        state.PartsResolved =
            (string.IsNullOrWhiteSpace(scrollViewerName) || state.Parts.Get(WorkflowSurfacePart.ScrollViewer) is not null)
            && (string.IsNullOrWhiteSpace(canvasName) || state.Parts.Get(WorkflowSurfacePart.Canvas) is not null)
            && (string.IsNullOrWhiteSpace(gridDecoratorName) || state.Parts.Get(WorkflowSurfacePart.GridDecorator) is not null)
            && (string.IsNullOrWhiteSpace(minimapOverlayName) || state.Parts.Get(WorkflowSurfacePart.MinimapOverlay) is not null)
            && (string.IsNullOrWhiteSpace(pointerPressSourceName) || state.Parts.Get(WorkflowSurfacePart.PointerPressSource) is not null);

        return changed;
    }

    private static bool SetPart(SurfaceState state, WorkflowSurfacePart part, object? value)
        => !ReferenceEquals(state.Parts.Set(part, value), value);

    // 订阅随部件走：绑定负责「先退旧、再进新」，并把每个部件持有的处理器收在一条订阅里。
    private static void BindParts(UserControl host, SurfaceState state)
    {
        var parts = state.Parts;

        state.PartBindings.Add(new SurfacePartBinding<ScrollViewer>(
            parts,
            WorkflowSurfacePart.ScrollViewer,
            viewer =>
            {
                viewer.ScrollChanged += OnScrollChanged;
                // 套模板会新建滚动条；套完要让小地图重新量一次厚度。
                viewer.TemplateApplied += OnScrollViewerTemplateApplied;
                // 移除 ScrollContentPresenter 内置的 ScrollGestureRecognizer：否则在触屏平台（Android/iOS）它会在拖拽中
                // 抢走指针捕获，破坏节点拖拽与插槽连接；本类自带完整的平移逻辑。
                viewer.LayoutUpdated += OnScrollViewerLayoutUpdated;
                if (GetZoomEnabled(host))
                    HookZoom(state, viewer);
            },
            viewer =>
            {
                UnhookZoom(state, viewer);
                viewer.ScrollChanged -= OnScrollChanged;
                viewer.TemplateApplied -= OnScrollViewerTemplateApplied;
                viewer.LayoutUpdated -= OnScrollViewerLayoutUpdated;
            }));

        state.PartBindings.Add(new SurfacePartBinding<Control>(
            parts,
            WorkflowSurfacePart.MinimapOverlay,
            overlay =>
            {
                // 浮层铺满表面后，可用右上角取的是浮层自身尺寸；窗口/宿主改尺寸时这里也要重下发。
                overlay.SizeChanged += OnMinimapOverlaySizeChanged;
            },
            overlay => overlay.SizeChanged -= OnMinimapOverlaySizeChanged));

        state.PartBindings.Add(new SurfacePartBinding<Control>(
            parts,
            WorkflowSurfacePart.PointerPressSource,
            source => source.PointerPressed += OnPointerPressed,
            source => source.PointerPressed -= OnPointerPressed));
    }

    private static void ReleaseParts(SurfaceState state)
    {
        // 先释放绑定（各自退订当前部件），再清空注册表：Clear 时已经没人订阅，不会重复退订。
        foreach (var binding in state.PartBindings)
            binding.Dispose();

        state.PartBindings.Clear();
        state.Parts.Clear();
    }

    private static T? ResolveNamed<T>(UserControl control, string? name) where T : Control
        => string.IsNullOrWhiteSpace(name) ? null : FindNamed<T>(control, name!);

    /// <summary>
    /// Resolves one named control, or <see langword="null"/> when the names cannot be resolved yet.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Avalonia's <c>FindControl</c> needs a parent name scope and throws <c>Could not find parent name scope</c>
    /// without one. During XAML load there is none: the loader writes the attached properties one at a time, so the
    /// one written last finds every name already set and goes looking for real controls — while the scope is still
    /// missing. Which property that is depends on the order a given axaml writes them in, and the templates and
    /// the demos do not all agree.
    /// </para>
    /// <para>
    /// <see langword="null"/> is the honest answer there ("not yet"), not a swallowed failure:
    /// <see cref="Refresh"/> runs again when the control reaches the visual tree and whenever its data context
    /// changes, and by then the scope exists.
    /// </para>
    /// </remarks>
    private static T? FindNamed<T>(UserControl control, string name) where T : Control
    {
        try
        {
            return control.FindControl<T>(name);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static void OnZoomEnabledChanged(UserControl control, AvaloniaPropertyChangedEventArgs e)
    {
        if (control.GetValue(StateProperty) is not SurfaceState state || state.ScrollViewer is not { } viewer)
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

    // Avalonia 没有 PreviewMouseWheel，所以滚轮在 ScrollViewer 上做隧道：它在控件滚动前触发并标记已处理，
    // 普通滚轮滚动因此不受影响。
    private static void HookZoom(SurfaceState state, ScrollViewer viewer)
    {
        if (state.ZoomHandler is null)
        {
            state.ZoomHandler = OnZoomPointerWheelChanged;
            viewer.AddHandler(InputElement.PointerWheelChangedEvent, state.ZoomHandler, RoutingStrategies.Tunnel);
        }
    }

    private static void UnhookZoom(SurfaceState state, ScrollViewer viewer)
    {
        if (state.ZoomHandler is not null)
        {
            viewer.RemoveHandler(InputElement.PointerWheelChangedEvent, state.ZoomHandler);
            state.ZoomHandler = null;
        }
    }

    private static void OnZoomPointerWheelChanged(object? sender, PlatformInput.PointerWheelEventArgs e)
    {
        if (sender is not Control source)
        {
            return;
        }

        var host = source.GetVisualAncestors().OfType<UserControl>().FirstOrDefault(GetIsEnabled);
        if (host is null || host.DataContext is not ITreeComponent viewModel)
        {
            return;
        }

        if ((e.KeyModifiers & KeyModifiers.Control) == 0)
        {
            return;
        }

        // Ctrl+滚轮也进路由，订阅者才有机会说「这一次别缩放」。先前这条路完全不路由，于是它对
        // PreventDefault 天然免疫。不会造成二次路由：非 Ctrl 的滚轮走 OnPointerWheel 那一条，
        // 两支笔各走各的。
        // 这家的平台事件横轴与 OS 相反（MOUSEEVENTF_HWHEEL 正 = 向右，这里向右倾斜却给 Delta.X < 0），
        // 适配器吸收它，好让契约在七家一致。纵轴不动。
        if (host.GetValue(StateProperty) is SurfaceState zoomState)
        {
            WorkflowEventHandle? wheelHandle = RoutePointer(host, zoomState, e, PointerRouteKind.Wheel);

            if (wheelHandle?.PreventDefault == true)
            {
                return;
            }
        }

        // 滚轮向上（Delta.Y 为正）放大：Scale 是折叠因子，放大要除以 1/1.1。
        var factor = e.Delta.Y > 0 ? 1 / 1.1 : 1.1;
        var next = Math.Max(0.1, Math.Min(10, viewModel.Layout.Scale.Horizontal * factor));
        var layout = viewModel.Layout;

        if (layout.ZoomCenter == ZoomCenter.ViewportCenter
            && host.GetValue(StateProperty) is SurfaceState state
            && state.ScrollViewer is { } sv)
        {
            var (wx, wy) = WorkflowSurfaceMath.WorldAtViewportCenter(
                sv.Offset.X, sv.Offset.Y, sv.Viewport.Width, sv.Viewport.Height, layout);
            layout.CollapsePivot = new Anchor(wx, wy, 0);
            layout.Scale = new Scale(next, next);
            // 深度放大时负向内容会越过固定的画布平移；必须在 ApplyLayout 采纳新偏移前扩大覆盖，
            // 下面的 PivotCenterScroll 才会读到长大的偏移、枢轴保持居中。只有正向内容时无事发生。
            WorkflowSurfaceMath.EnsureNegativeCover(viewModel);

            // 先重排，让 ScrollViewer 在读取最大值前采纳新范围；否则夹取落在陈旧范围上、枢轴偏离中心，
            // 下一次滚轮又从这个误差重捕 —— 累积漂移表现为缩放抖动。
            ApplyLayout(host, state);
            sv.UpdateLayout();

            var (tx, ty) = WorkflowSurfaceMath.PivotCenterScroll(wx, wy, layout, sv.Viewport.Width, sv.Viewport.Height);
            var maxH = GetHorizontalScrollMaximum(sv);
            var maxV = GetVerticalScrollMaximum(sv);

            // 越界扩展画布（与拖过边界同一机制），让枢轴总能到达；单纯夹取会把枢轴推离中心并逐格漂移。
            // 缩放不动画布几何（ActualOffset == NegativeOffset），只动滚动。
            var newX = WorkflowSurfaceMath.ClampScrollOffset(tx, maxH, layout, horizontal: true);
            var newY = WorkflowSurfaceMath.ClampScrollOffset(ty, maxV, layout, horizontal: false);
            if (Math.Abs(newX - tx) > double.Epsilon || Math.Abs(newY - ty) > double.Epsilon)
            {
                ApplyLayout(host, state);
                sv.UpdateLayout();
                maxH = GetHorizontalScrollMaximum(sv);
                maxV = GetVerticalScrollMaximum(sv);
            }

            sv.Offset = new Vector(
                WorkflowSurfaceMath.ClampValue(tx, 0, maxH),
                WorkflowSurfaceMath.ClampValue(ty, 0, maxV));
        }
        else
        {
            layout.Scale = new Scale(next, next);
            // 世界原点缩放（视口居中示例中未启用）：覆盖长大后重排，让画布平移/范围跟上新的 ActualOffset。
            if (WorkflowSurfaceMath.EnsureNegativeCover(viewModel)
                && host.GetValue(StateProperty) is SurfaceState fallbackState
                && fallbackState.ScrollViewer is { } fallbackViewer)
            {
                ApplyLayout(host, fallbackState);
                fallbackViewer.UpdateLayout();
            }
        }

        // 缩放只改 Scale：节点锚点/尺寸的通知能兜住大部分节点，但「外框与实测尺寸都没变」的节点指纹看不见
        // transform-only 变化 —— 与 MAUI 同形，在最终布局提交后对画布里的节点视图各强制重测一次。
        RefreshSlotLayouts(host);
        e.Handled = true;
    }

    // 一次缩放事件一次；范围是画布的直接子级（池里的节点视图），量级等于可见视图数，和缩放本身
    // 已经要跑的整树布局同一数量级以下。未启用槽位布局的视图在 Refresh 里是 no-op。
    internal static void RefreshSlotLayouts(UserControl host)
    {
        if (host.GetValue(StateProperty) is not SurfaceState { Canvas: { } canvas })
        {
            return;
        }

        foreach (var child in canvas.Children)
        {
            if (child is UserControl view && view.DataContext is INodeComponent)
            {
                WorkflowSlotLayoutBehavior.Refresh(view);
            }
        }
    }

    // 每一次按下都在这里路由一次，并把句柄留在 state 里。隧道相保证它比节点与插槽的处理器更早跑，
    // 所以那两处的处理器读得到 —— 而"路由只有一处"也让兜底天然成立：落在任何地方的按下都经过这里，
    // 使用方想定制，就走这条已经注册好的管道。
    private static void OnPressRoute(object? sender, PlatformInput.PointerPressedEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
            return;

        if (host.DataContext is not ITreeComponent || state.Canvas is null || IsMinimapSource(state, e.Source))
            return;

        // Source 仍是「输入来自哪个视图」：原来那个冒泡处理器收到的 sender 就是按下源，这里保持同一个值。
        state.PressHandle = RoutePointer(host, state, e, PointerRouteKind.Pressed);

        // 键要有人接：焦点得落在表面自己身上，Ctrl+Z 才有路由 —— 先前只在**悬停到连线**时收焦点，
        // 点一下空白画布是收不到的，键于是静默不来。卡片里的可编辑控件除外：在那里按 Ctrl+Z 撤的该是文字。
        if (!IsInsideEditable(e.Source))
        {
            host.Focus();
        }
    }

    // 落在可编辑控件里的按下，焦点归那个控件 —— 表面不该把它抢走。
    private static bool IsInsideEditable(object? source)
    {
        if (source is not Visual visual)
            return false;

        foreach (var element in visual.GetSelfAndVisualAncestors())
        {
            if (element is TextBox) return true;
        }

        return false;
    }

    // 组件行为用它读这一笔按下的句柄：路由在隧道相、比它们更早，句柄只能由那里交出。
    internal static WorkflowEventHandle? GetPressHandle(Visual? descendant)
    {
        if (descendant is null) return null;

        var host = descendant.GetVisualAncestors().OfType<UserControl>().FirstOrDefault(GetIsEnabled);
        return host?.GetValue(StateProperty) is SurfaceState state ? state.PressHandle : null;
    }

    private static void OnPointerPressed(object? sender, PlatformInput.PointerPressedEventArgs e)
    {
        if (sender is not Control source)
            return;

        var host = source.GetVisualAncestors().OfType<UserControl>().FirstOrDefault(GetIsEnabled);
        if (host is null || host.GetValue(StateProperty) is not SurfaceState state || state.ScrollViewer is null)
            return;

        if (IsMinimapSource(state, e.Source))
            return;

        // 按下先进输入路由：按在哪条连线上由共享的曲线命中裁。左键落在连线上时下面照样会起一次平移
        // （连线算空白），两者互不冲突 —— 路由只报「按到了哪条」，平移是这层的另一件事。
        // 这一笔按下已经由 OnPressRoute 在隧道相里路由过 —— 那时句柄就建好了，存在 state 里。
        // 订阅者说要走自己的路，框架那一手就让开。先前这里自己路由又立刻把句柄丢掉，于是「订阅、置
        // PreventDefault，框架就会跳过」这条写进文档的契约，在平移上是不成立的。
        if (state.PressHandle?.PreventDefault == true)
            return;

        if (!ShouldStartPan(e, state))
            return;

        state.IsPanning = true;
        state.PanStart = e.GetPosition(host);
        state.PanStartOffset = state.ScrollViewer.Offset;
        e.Pointer.Capture(source);
        e.Handled = true;
    }

    private static void OnPointerEntered(object? sender, PlatformInput.PointerEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
            return;

        if (IsMinimapSource(state, e.Source))
            return;

        RoutePointer(host, state, e, PointerRouteKind.Entered);
    }

    // 滚轮也进输入路由（缩放那条路是 Ctrl+滚轮，挂在 ScrollViewer 上，两者不重叠）。
    // 普通滚轮**整笔归适配器**：平台的滚动容器一次都不许滚，默认竖滚由这里在路由之后补上。
    // 订阅方置 PreventDefault 就是「这一笔不滚」，由他走 Scroller 决定往哪滚 —— 于是七家宿主是同一段代码。
    // 挂宿主的隧道相（它是 ScrollViewer 的祖先），所以位置与目标都还是**滚动之前**的。
    private static void OnPointerWheel(object? sender, PlatformInput.PointerWheelEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
            return;

        if (AvaloniaInputMapper.HasControl(e.KeyModifiers))
            return;

        // 内层闸门：指针底下最近的、且不是画布自己那台的滚动容器，若沿这一笔方向还有余量，这一笔归它。
        // 这家**有原生滚动链**（内层滚到边自动冒泡给外层，`IsScrollChainingEnabled` 默认 true），所以
        // 这里不是「抢」而是「别插手」：不置 Handled、不路由、不默认滚，让平台那一笔照常落在内层。
        // 到边时返回 false，这一笔照旧走本类的路由 → 裁决 → 默认滚 —— 于是「画布接」是本类自己滚的、
        // 可被订阅者否决，不是平台链送过来的。
        // ⚠ 这家的 Shift 换轴发生在 presenter 里，所以这里看到的是**未换轴的原始 delta**，按原始 e.Delta 判。
        if (InnerScrollViewerHasRoom(e.Source as Visual, state, e.Delta.X, e.Delta.Y))
        {
            return;
        }

        // 横轴取反同上（这家平台事件横轴与 OS 相反）；这处的 InnerScrollViewerHasRoom 判的是平台内层
        // 自己的余量，用平台原样的 e.Delta.X，不改。
        var handle = RoutePointer(host, state, e, PointerRouteKind.Wheel);

        if (handle is null)
            return;

        // 到这里为止平台一次都没滚过 —— 拦下来，再按裁决决定这一笔的归属。
        e.Handled = true;
        if (!handle.PreventDefault)
        {
            state.Scroller?.ScrollBy(0d, e.Delta.Y);
        }
    }

    // ScrollViewer 的宿主层：只报告当前读数、写偏移、让布局认下长大的范围。
    // 换算/夹取/居中都在 SurfaceScrollerCore，本类不再保留一份。
    private sealed class AvaloniaSurfaceScrollHost : ISurfaceScrollHost
    {
        private readonly SurfaceState state;

        public AvaloniaSurfaceScrollHost(SurfaceState state) => this.state = state;

        public CanvasLayout? Layout => (state.Host?.DataContext as ITreeComponent)?.Layout;

        public double ViewportWidth => state.ScrollViewer?.Viewport.Width ?? 0d;

        public double ViewportHeight => state.ScrollViewer?.Viewport.Height ?? 0d;

        public double HorizontalOffset => state.ScrollViewer?.Offset.X ?? 0d;

        public double VerticalOffset => state.ScrollViewer?.Offset.Y ?? 0d;

        public double HorizontalMaximum
            => state.ScrollViewer is { } viewer ? GetHorizontalScrollMaximum(viewer) : 0d;

        public double VerticalMaximum
            => state.ScrollViewer is { } viewer ? GetVerticalScrollMaximum(viewer) : 0d;

        // 这家的滚轮 Delta 已是一格 ±1，ScrollViewer 自己每格滚 50 —— 取同一个数，接管之后手感不变。
        public SurfaceWheelProfile WheelProfile => SurfaceWheelProfile.FromPixels(1d, 50d);

        public void ApplyOffset(double? horizontalOffset, double? verticalOffset)
        {
            if (state.ScrollViewer is not { } viewer) return;

            // 只写传进来的那几轴：零增量的另一轴不许被夹回范围。
            viewer.Offset = new Vector(
                horizontalOffset ?? viewer.Offset.X,
                verticalOffset ?? viewer.Offset.Y);
        }

        public void ExpandCanvas()
        {
            if (state.Host is not { } host) return;

            // 一次 UpdateLayout 就是整棵树一次布局 pass（Avalonia 没有逐控件重排）。
            ApplyLayout(host, state);
            state.ScrollViewer?.UpdateLayout();
        }
    }

    // 视口恢复的宿主层：延迟到 Loaded 相、检查仍然挂着、把恢复结果写进 ScrollViewer。
    private sealed class AvaloniaViewportRestoreHost : ISurfaceViewportRestoreHost
    {
        private readonly UserControl host;
        private readonly SurfaceState state;

        public AvaloniaViewportRestoreHost(UserControl host, SurfaceState state)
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

            viewer.Offset = new Vector(horizontalOffset, verticalOffset);
        }

        public void DeferRestore(Action restore)
            => Dispatcher.UIThread.Post(restore, DispatcherPriority.Loaded);
    }

    // 内层闸门用：沿可视祖先链找**最近的、且不是画布自己那台的**滚动容器，判它沿这一笔方向还有没有余量。
    // 「最近的」即判据：它到边就意味着这一笔不归它 —— 不再往外找第二台（画布自己那台之上没有别的滚动容器）。
    // 判据 = 沿方向的绝对余量：向下滚（delta < 0）看 Offset < max，向上滚看 Offset > 0，横轴同理；max = extent − viewport。
    private static bool InnerScrollViewerHasRoom(Visual? source, SurfaceState state, double deltaX, double deltaY)
    {
        if (source is null || (deltaX == 0d && deltaY == 0d))
            return false;

        foreach (var candidate in source.GetSelfAndVisualAncestors())
        {
            if (candidate is not (ScrollViewer or ScrollContentPresenter))
                continue;

            // 画布自己那台（含它的 presenter）：到边也不由闸门拦，这一笔归画布（见 IsCanvasOwnScrollContainer）。
            if (IsCanvasOwnScrollContainer(candidate, state))
                return false;

            // ⚠ Size 必须全限定：本文件的命名空间是 VeloxDev.WorkflowSystem 的下级，裸 Size 会解析到 Core 的同名类型。
            (Vector offset, Avalonia.Size extent, Avalonia.Size viewport) = candidate switch
            {
                ScrollViewer viewer => (viewer.Offset, viewer.Extent, viewer.Viewport),
                ScrollContentPresenter presenter => (presenter.Offset, presenter.Extent, presenter.Viewport),
                _ => (default, default, default),
            };

            var maxX = WorkflowSurfaceMath.ScrollMax(extent.Width, viewport.Width);
            var maxY = WorkflowSurfaceMath.ScrollMax(extent.Height, viewport.Height);

            var verticalRoom = deltaY == 0d || (deltaY < 0d ? offset.Y < maxY : offset.Y > 0d);
            var horizontalRoom = deltaX == 0d || (deltaX < 0d ? offset.X < maxX : offset.X > 0d);

            // 这一笔里非零的那几轴都要有余量才算「归它」；单轴滚轮到边就该由画布接。
            return verticalRoom && horizontalRoom;
        }

        return false;
    }

    // 画布自己那台滚动容器（画布的 ScrollViewer 与它的 ScrollContentPresenter）是画布的**祖先**；
    // 卡片里那些内层滚动容器是画布的**后代** —— 判据正好相反，用「画布在不在它的后代里」把两者分开。
    private static bool IsCanvasOwnScrollContainer(Visual candidate, SurfaceState state)
    {
        if (ReferenceEquals(candidate, state.ScrollViewer))
            return true;

        return state.Canvas is { } canvas && canvas.GetVisualAncestors().Contains(candidate);
    }

    private static bool IsMinimapSourceWhileIdle(SurfaceState state, object? source)
        => IsMinimapSource(state, source)
           && (state.Host?.DataContext is not ITreeComponent tree
               || !WorkflowInput.For(tree).IsPointerGestureActive);

    private static bool IsMinimapSource(SurfaceState state, object? source)
    {
        if (source is not Visual visual || state.MinimapOverlay is not { } minimap)
            return false;

        foreach (var candidate in visual.GetSelfAndVisualAncestors())
            if (ReferenceEquals(candidate, minimap))
                return true;

        return false;
    }

    private static void OnPointerMoved(object? sender, PlatformInput.PointerEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
            return;

        OnCanvasPanMoved(host, state, e);
        if (state.IsPanning)
            return;

        if (IsMinimapSourceWhileIdle(state, e.Source))
            return;

        if (host.DataContext is not ITreeComponent viewModel || state.Canvas is null)
            return;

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

        // 连线建立过程中橡皮筋就在指针底下，逐帧判悬停只会把沿途那些实连线点亮（VirtualLink 仅在拖时可见）。
        // 候选接收口仍要报给树：几何命中不看可视树，Slot 的 preview 位与虚拟连线的阶段都由它驱动。
        if (viewModel.VirtualLink is { IsVisible: true })
        {
            viewModel.StandardSetPreviewReceiver(SlotHitTestEx.HitTest(viewModel, localX, localY));
            return;
        }

        // Reuse the canvas-local point computed above instead of mapping the same event a second time.
        RoutePointer(host, state, e, PointerRouteKind.Moved, point);
    }

    private static void OnPointerExited(object? sender, PlatformInput.PointerEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
            return;

        // 子元素之间移动也会把 PointerExited 冒泡到这里；只有指针真的离开宿主边界才算退出。
        var position = e.GetPosition(host);
        if (position.X >= 0 && position.Y >= 0
            && position.X <= host.Bounds.Width && position.Y <= host.Bounds.Height)
        {
            return;
        }

        RoutePointer(host, state, e, PointerRouteKind.Exited);
    }

    private static void OnKeyDown(object? sender, PlatformInput.KeyEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
            return;

        if (host.DataContext is not ITreeComponent viewModel)
            return;

        var input = WorkflowInput.For(viewModel);

        // 键也过输入路由。target 用路由**已经在维护**的那个指针目标，不再要求「指针停在一条线上」：
        // Ctrl+Z 是树级的键，指针在空白画布上时链的尽头仍是树。
        // Avalonia 的键事件参数不带自动重复标记（WPF 的 IsRepeat 在这里没有对应），所以一律报 false。
        AvaloniaInputMapper.KeyDown(
            input, e.Key, (int)e.Key, e.KeyModifiers, false, host, input.PointerTarget);
        // 只吞本层自己那一手管的键。先前无条件吞，于是指针停在一条线上时方向键、翻页键、空格全被吃掉，
        // 画布那段时间对键盘整段无响应；其它适配器也只吞 Delete，与它们同形。
        if (e.Key == Key.Delete)
        {
            e.Handled = true;
        }
    }

    private static void OnKeyUp(object? sender, PlatformInput.KeyEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
            return;

        if (host.DataContext is not ITreeComponent viewModel)
            return;

        var input = WorkflowInput.For(viewModel);
        AvaloniaInputMapper.KeyUp(
            input, e.Key, (int)e.Key, e.KeyModifiers, false, host, input.PointerTarget);
    }

    private static void OnPointerReleased(object? sender, PlatformInput.PointerReleasedEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
            return;

        if (IsMinimapSourceWhileIdle(state, e.Source))
            return;

        if (state.IsPanning)
        {
            state.IsPanning = false;
            ClearPanPrefetch(host.DataContext as ITreeComponent);
            e.Pointer.Capture(null);
            e.Handled = true;
            return;
        }

        if (host.DataContext is not ITreeComponent viewModel)
            return;

        viewModel.VirtualLink.Sender.State &= ~SlotState.PreviewSender;
        viewModel.ResetVirtualLinkCommand.Execute(null);

        // 松手也进输入路由：谁要收「这次手势结束了」就订它。
        RoutePointer(host, state, e, PointerRouteKind.Released);
    }

    private static void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (sender is not UserControl host || host.GetValue(StateProperty) is not SurfaceState state)
            return;

        var wasPanning = state.IsPanning;
        state.IsPanning = false;
        if (wasPanning)
        {
            ClearPanPrefetch(host.DataContext as ITreeComponent);
        }
    }

#pragma warning disable IL2075 // Avalonia 的 GestureRecognizerCollection 把列表藏在非公开字段里；这里只是尽力移除手势，取不到就跳过
    private static void OnScrollViewerLayoutUpdated(object? sender, EventArgs e)
    {
        if (sender is not ScrollViewer viewer)
            return;

        // GestureRecognizerCollection 只暴露 Add（IReadOnlyCollection）；用反射取背后的 _recognizers 字段
        // 来移除 ScrollGestureRecognizer，否则它在触屏平台会在拖拽中抢走指针捕获。
        var presenter = viewer.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault();
        if (presenter is null)
            return;

        var hasScrollRecognizer = presenter.GestureRecognizers.OfType<ScrollGestureRecognizer>().Any();
        if (!hasScrollRecognizer)
            return;

        var field = presenter.GestureRecognizers.GetType()
            .GetField("_recognizers", BindingFlags.NonPublic | BindingFlags.Instance);
        if (field?.GetValue(presenter.GestureRecognizers) is System.Collections.Generic.List<GestureRecognizer> list)
        {
            list.RemoveAll(static r => r is ScrollGestureRecognizer);
            viewer.LayoutUpdated -= OnScrollViewerLayoutUpdated;
        }
    }
#pragma warning restore IL2075

    private static void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer viewer)
            return;

        var host = viewer.GetVisualAncestors().OfType<UserControl>().FirstOrDefault(GetIsEnabled);
        if (host is not null)
            Refresh(host);
    }

    private static void OnCanvasPanMoved(UserControl host, SurfaceState state, PlatformInput.PointerEventArgs e)
    {
        if (!state.IsPanning || state.ScrollViewer is null || host.DataContext is not ITreeComponent viewModel)
            return;

        if (!IsPanStillActive(host, e))
        {
            state.IsPanning = false;
            ClearPanPrefetch(viewModel);
            e.Pointer.Capture(null);
            return;
        }

        var current = e.GetPosition(host);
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
            maxH = GetHorizontalScrollMaximum(state.ScrollViewer);
            maxV = GetVerticalScrollMaximum(state.ScrollViewer);
            newOffsetX = Math.Min(newOffsetX, maxH);
            newOffsetY = Math.Min(newOffsetY, maxV);
            state.PanStart = current;
            state.PanStartOffset = new Vector(
                WorkflowSurfaceMath.ClampValue(newOffsetX, 0, maxH),
                WorkflowSurfaceMath.ClampValue(newOffsetY, 0, maxV));
        }

        var appliedX = WorkflowSurfaceMath.ClampValue(newOffsetX, 0, maxH);
        var appliedY = WorkflowSurfaceMath.ClampValue(newOffsetY, 0, maxV);
        state.ScrollViewer.Offset = new Vector(appliedX, appliedY);

        viewModel.PrepareVirtualizePanPrefetch(
            appliedX, appliedY,
            state.ScrollViewer.Viewport.Width, state.ScrollViewer.Viewport.Height);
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

    private static void ApplyLayout(UserControl host, SurfaceState state)
    {
        if (host.DataContext is not ITreeComponent viewModel)
            return;

        ApplyLayout(host, state, viewModel, ReadMetrics(viewModel, state));
    }

    // 复用同一件变换：换新对象会让每个节点/连线视图重推自己的 RenderTransform。只改内层
    // TranslateTransform，TransformGroup 会把子变换的变化冒上去，视图照样重绘。
    private static void ApplyLayout(UserControl host, SurfaceState state, ITreeComponent viewModel, in SurfaceMetrics metrics)
    {
        if (state.Canvas is { } canvas)
        {
            if (state.CanvasTransform is null || state.CanvasTranslate is null)
            {
                state.CanvasTranslate = new TranslateTransform();
                state.CanvasTransform = new TransformGroup { Children = [state.CanvasTranslate] };
            }

            // RenderTransformOrigin 必须保持 (0,0) —— ActualOffset 的语义依赖它；只在画布换件时写一次。
            if (!ReferenceEquals(state.TransformCanvas, canvas))
            {
                canvas.RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative);
                state.TransformCanvas = canvas;
            }

            state.CanvasTranslate.X = viewModel.Layout.ActualOffset.Horizontal;
            state.CanvasTranslate.Y = viewModel.Layout.ActualOffset.Vertical;
            WorkflowCanvasTransformBehavior.Apply(host, state.CanvasTransform);
        }

        if (state.ScrollViewer is null)
            return;

        if (state.GridDecorator is IWorkflowGridDecorator decorator)
            SurfaceMetricsPush.PushGrid(metrics, decorator, viewModel);

        if (state.MinimapOverlay is IWorkflowMinimapOverlay minimap)
            SurfaceMetricsPush.PushMinimap(metrics, minimap, viewModel);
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

    private static Control? FindRulerOverlay(Control decorator) => FindRulerOverlayIn(decorator);

    private static Control? FindRulerOverlayIn(Visual node)
    {
        foreach (var child in node.GetVisualChildren())
        {
            if (child is ScrollContentPresenter)
            {
                continue;
            }

            if (child is Control control && string.Equals(control.Name, RulerOverlayPartName, StringComparison.Ordinal))
            {
                return control;
            }

            if (FindRulerOverlayIn(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static void ApplyRulerFallbackClip(SurfaceState state, ScrollViewer viewer, Control target)
    {
        if (!ReferenceEquals(state.ClippedRulerFallback, target))
        {
            RestoreRulerClip(state);
            state.ClippedRulerFallback = target;
            state.SavedRulerClip = target.Clip;
        }

        if (viewer.Bounds.Width <= 0 || viewer.Bounds.Height <= 0)
        {
            return;
        }

        var width = Math.Max(0, viewer.Bounds.Width - GetVisibleScrollBarThickness(viewer, Avalonia.Layout.Orientation.Vertical));
        var height = Math.Max(0, viewer.Bounds.Height - GetVisibleScrollBarThickness(viewer, Avalonia.Layout.Orientation.Horizontal));
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var origin = viewer.TranslatePoint(new Point(0, 0), target);
        if (origin is null)
        {
            return;
        }

        target.Clip = new RectangleGeometry(new Rect(origin.Value.X, origin.Value.Y, width, height));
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

    private static bool TryHostRulerOverlay(ScrollViewer viewer, Control ruler)
    {
        var presenter = FindTemplatePresenter(viewer);
        if (presenter is null || presenter.GetVisualParent() is not Grid panel)
        {
            return false;
        }

        var verticalBar = FindTemplateScrollBar(viewer, viewer, "PART_VerticalScrollBar");
        var horizontalBar = FindTemplateScrollBar(viewer, viewer, "PART_HorizontalScrollBar");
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

        var existingIndex = ruler.GetVisualParent() is Panel existingParent && ReferenceEquals(existingParent, panel)
            ? panel.Children.IndexOf(ruler)
            : -1;
        if (existingIndex > presenterIndex && existingIndex < firstBarIndex)
        {
            return true;
        }

        if (ruler.GetVisualParent() is Panel oldParent)
        {
            oldParent.Children.Remove(ruler);
        }

        firstBarIndex = Math.Min(panel.Children.IndexOf(verticalChild), panel.Children.IndexOf(horizontalChild));
        Grid.SetRow(ruler, 0);
        Grid.SetColumn(ruler, 0);
        Grid.SetRowSpan(ruler, Math.Max(1, panel.RowDefinitions.Count));
        Grid.SetColumnSpan(ruler, Math.Max(1, panel.ColumnDefinitions.Count));
        ruler.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        ruler.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
        ruler.IsHitTestVisible = false;
        ruler.ZIndex = 0;
        panel.Children.Insert(Math.Min(Math.Max(firstBarIndex, 0), panel.Children.Count), ruler);
        return true;
    }

    private static void RestoreRulerOverlay(Control? decorator, Control ruler)
    {
        if (decorator is not Panel panel || ReferenceEquals(ruler.GetVisualParent(), panel))
        {
            return;
        }

        if (ruler.GetVisualParent() is Panel oldParent)
        {
            oldParent.Children.Remove(ruler);
        }

        ruler.ZIndex = 100;
        panel.Children.Add(ruler);
    }

    // 只走模板壳：遇到内容呈现器就不再向下，画布里节点自带的 ScrollViewer 不参与解析。
    private static ScrollContentPresenter? FindTemplatePresenter(Visual root)
    {
        foreach (var child in root.GetVisualChildren())
        {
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

    private static Control? GetDirectChild(Panel panel, Visual descendant)
    {
        Visual? current = descendant;
        while (current is not null && !ReferenceEquals(current, panel))
        {
            var parent = current.GetVisualParent();
            if (ReferenceEquals(parent, panel))
            {
                return current as Control;
            }

            current = parent;
        }

        return null;
    }

    private static void UpdateVisibleRegion(UserControl host, SurfaceState state)
    {
        if (host.DataContext is not ITreeComponent viewModel || state.ScrollViewer is null)
            return;

        var metrics = ReadMetrics(viewModel, state);
        if (state.GridDecorator is IWorkflowGridDecorator decorator)
            SurfaceMetricsPush.PushGrid(metrics, decorator, viewModel);

        if (state.MinimapOverlay is IWorkflowMinimapOverlay minimap)
            SurfaceMetricsPush.PushMinimap(metrics, minimap, viewModel);

        SurfaceMetricsPush.PushViewport(metrics, viewModel);
    }

    private static void UpdateMinimapOverlay(ITreeComponent viewModel, SurfaceState state)
    {
        if (state.MinimapOverlay is not IWorkflowMinimapOverlay minimap || state.ScrollViewer is null)
            return;

        SurfaceMetricsPush.PushMinimap(ReadMetrics(viewModel, state), minimap, viewModel);
    }

    // 平台读数 → Core 的快照。可用右/上/下边缘的减法在 SurfaceMetrics.Create 里，本类只报事实。
    private static SurfaceMetrics ReadMetrics(ITreeComponent viewModel, SurfaceState state)
    {
        var viewer = state.ScrollViewer;
        if (viewer is null)
            return default;

        var overlayWidth = state.MinimapOverlay?.Bounds.Width ?? viewer.Bounds.Width;
        var overlayHeight = state.MinimapOverlay?.Bounds.Height ?? viewer.Bounds.Height;
        var verticalBar = GetVisibleScrollBarThickness(viewer, Avalonia.Layout.Orientation.Vertical);
        var horizontalBar = GetVisibleScrollBarThickness(viewer, Avalonia.Layout.Orientation.Horizontal);
        var rulerBand = state.GridDecorator is IWorkflowGridDecorator decorator ? decorator.RulerBand : 0d;
        var margin = state.MinimapOverlay is IWorkflowMinimapOverlay minimap ? minimap.MinimapMargin : 0d;

        return SurfaceMetrics.Create(
            viewer.Offset.X,
            viewer.Offset.Y,
            viewModel.Layout.ActualOffset.Horizontal,
            viewModel.Layout.ActualOffset.Vertical,
            viewer.Viewport.Width,
            viewer.Viewport.Height,
            overlayWidth,
            overlayHeight,
            rulerBand,
            verticalBar,
            horizontalBar,
            margin);
    }

    // Avalonia 11 的 ScrollViewer 没有公开“计算后的滚动条可见性”（WPF 的 Computed*ScrollBarVisibility），
    // 所以厚度只能量模板里真实的那两根 ScrollBar：按模板部件名找到它们，只要 IsVisible 且量到尺寸就取该尺寸；
    // 套模板之前、或滚动条隐藏时退化为 0（此时内容本来就贴到边）。
    private static double GetVisibleScrollBarThickness(ScrollViewer viewer, Avalonia.Layout.Orientation orientation)
    {
        var partName = orientation == Avalonia.Layout.Orientation.Vertical
            ? "PART_VerticalScrollBar"
            : "PART_HorizontalScrollBar";

        var bar = FindTemplateScrollBar(viewer, viewer, partName);
        if (bar is null || !bar.IsVisible)
            return 0d;

        var thickness = orientation == Avalonia.Layout.Orientation.Vertical
            ? bar.Bounds.Width
            : bar.Bounds.Height;
        return Math.Max(0, thickness);
    }

    // 只走模板外壳：遇到 ScrollContentPresenter 就不再往下 —— 那里面是整棵画布，卡片自带的内层
    // ScrollViewer 也用同名部件；钻进去既会量错，也会让每次平移都扫全树。
    // TemplatedParent 再兜一层，确保量到的是这台 ScrollViewer 自己的滚动条。
    private static ScrollBar? FindTemplateScrollBar(Visual parent, ScrollViewer owner, string name)
    {
        foreach (var child in parent.GetVisualChildren())
        {
            if (child is ScrollContentPresenter)
                continue;

            if (child is ScrollBar bar && bar.Name == name && ReferenceEquals(bar.TemplatedParent, owner))
                return bar;

            var found = FindTemplateScrollBar(child, owner, name);
            if (found is not null)
                return found;
        }

        return null;
    }

    private static void OnMinimapOverlaySizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is not Control overlay)
            return;

        var host = overlay.GetVisualAncestors().OfType<UserControl>().FirstOrDefault(GetIsEnabled);
        if (host?.GetValue(StateProperty) is not SurfaceState state)
            return;

        if (host.DataContext is not ITreeComponent viewModel)
            return;

        UpdateMinimapOverlay(viewModel, state);
    }

    // TemplateApplied 时滚动条刚建出来、还没排版；推迟到布局相再量，否则读到的是零尺寸。
    private static void OnScrollViewerTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        if (sender is not ScrollViewer viewer)
            return;

        var host = viewer.GetVisualAncestors().OfType<UserControl>().FirstOrDefault(GetIsEnabled);
        if (host?.GetValue(StateProperty) is not SurfaceState state)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!GetIsEnabled(host) || host.DataContext is not ITreeComponent viewModel)
                return;

            UpdateMinimapOverlay(viewModel, state);
        }, DispatcherPriority.Loaded);
    }

    private static double GetHorizontalScrollMaximum(ScrollViewer scrollViewer)
        => WorkflowSurfaceMath.ScrollMax(scrollViewer.Extent.Width, scrollViewer.Viewport.Width);

    private static double GetVerticalScrollMaximum(ScrollViewer scrollViewer)
        => WorkflowSurfaceMath.ScrollMax(scrollViewer.Extent.Height, scrollViewer.Viewport.Height);

    private static bool ShouldStartPan(PlatformInput.PointerPressedEventArgs e, SurfaceState state)
    {
        var properties = e.GetCurrentPoint(state.ScrollViewer!).Properties;
        return (properties.IsLeftButtonPressed || properties.IsMiddleButtonPressed)
            && IsSurfaceBlankInteraction(e.Source, state);
    }

    private static bool IsPanStillActive(UserControl host, PlatformInput.PointerEventArgs e)
    {
        var properties = e.GetCurrentPoint(host).Properties;
        return properties.IsLeftButtonPressed || properties.IsMiddleButtonPressed;
    }

    private static bool IsSurfaceBlankInteraction(object? source, SurfaceState state)
    {
        if (source is not Visual visual)
            return false;

        if (IsWorkflowNodeOrSlotVisual(visual))
            return false;

        var ancestors = visual.GetVisualAncestors().OfType<Visual>().ToArray();
        if (ancestors.Any(IsWorkflowNodeOrSlotVisual))
            return false;

        if (IsWorkflowLinkVisual(visual) || ancestors.Any(IsWorkflowLinkVisual))
            return true;

        return ReferenceEquals(visual, state.Canvas)
            || ReferenceEquals(visual, state.ScrollViewer)
            || ReferenceEquals(visual, state.PointerPressSource)
            || ReferenceEquals(visual, state.GridDecorator)
            || ancestors.Any(x => ReferenceEquals(x, state.Canvas)
                || ReferenceEquals(x, state.ScrollViewer)
                || ReferenceEquals(x, state.PointerPressSource)
                || ReferenceEquals(x, state.GridDecorator)
                || string.Equals(x.GetType().Name, "ScrollContentPresenter", StringComparison.Ordinal));
    }

    private static bool IsWorkflowNodeOrSlotVisual(Visual source)
        => source is StyledElement { DataContext: INodeComponent or ISlotComponent };

    private static bool IsWorkflowLinkVisual(Visual source)
        => source is StyledElement element
            && (element.DataContext is ILinkComponent
                || string.Equals(element.GetType().Name, "BezierCurveView", StringComparison.Ordinal)
                || string.Equals(element.GetType().Name, "PolylineCurveView", StringComparison.Ordinal));


    }
