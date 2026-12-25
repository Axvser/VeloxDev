using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Threading;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using PlatformInput = Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using VeloxDev.WorkflowSystem;
using Wf = VeloxDev.WorkflowSystem;
using WfInput = VeloxDev.WorkflowSystem.Input;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>
/// Blazor analogue of the XAML adapters' <c>WorkflowSurfaceBehavior</c> attached property.
/// Renders a scrollable workflow canvas and orchestrates scroll reporting, canvas panning
/// (middle mouse / space+left / left-drag on blank), viewport bookkeeping
/// (<see cref="ITreeHelper.Viewport"/>), and pushes a
/// <see cref="SurfaceViewport"/> context into the optional grid-decorator and minimap fragments.
/// </summary>
public partial class WorkflowSurfaceBehavior : ComponentBase, IAsyncDisposable
{
    [Inject]
    private IJSRuntime JS { get; set; } = null!;

    /// <summary>Gets or sets the workflow tree rendered by the surface.</summary>
    [Parameter]
    public ITreeComponent? Tree { get; set; }

    /// <summary>Gets or sets whether the surface behaviors (pan, scroll tracking) are enabled.</summary>
    [Parameter]
    public bool IsEnabled { get; set; }

    /// <summary>Gets or sets whether Ctrl + mouse-wheel zoom is enabled (wired via JS).</summary>
    [Parameter]
    public bool ZoomEnabled { get; set; }

    /// <summary>Gets or sets the scroll container element id.</summary>
    [Parameter]
    public string ScrollViewerId { get; set; } = "veloxdev-wf-scroll";

    /// <summary>Gets or sets the canvas element id.</summary>
    [Parameter]
    public string CanvasId { get; set; } = "veloxdev-wf-canvas";

    /// <summary>Gets or sets an optional ruler/grid-decorator fragment that receives the current <see cref="SurfaceViewport"/>.</summary>
    [Parameter]
    public RenderFragment<SurfaceViewport>? GridDecorator { get; set; }

    /// <summary>Gets or sets an optional minimap fragment that receives the current <see cref="SurfaceViewport"/>.</summary>
    [Parameter]
    public RenderFragment<SurfaceViewport>? Minimap { get; set; }

    /// <summary>Gets or sets the canvas content (nodes, links, slots). Receives the computed canvas size.</summary>
    [Parameter]
    public RenderFragment<SurfaceCanvas>? ChildContent { get; set; }

    /// <summary>
    /// Gets or sets the entries of the link context menu. The fragment receives the link the menu is
    /// about, so a host binds it directly in its buttons (for example
    /// <c>@onclick="() =&gt; link.DeleteCommand.Execute(null)"</c>) and writes no other wiring: the
    /// surface renders the chrome, positions the menu, opens and closes it, and suspends the tree's
    /// <see cref="WorkflowInput"/> while it is open.
    /// </summary>
    [Parameter]
    public RenderFragment<ILinkComponent>? LinkMenu { get; set; }

    /// <summary>Gets the link the open context menu is about, or <see langword="null"/> when none is open.</summary>
    public ILinkComponent? MenuLink { get; private set; }

    /// <summary>Gets or sets the canvas background color.</summary>
    [Parameter]
    public string Background { get; set; } = "#0B1120";

    /// <summary>Gets or sets the canvas grid line color.</summary>
    [Parameter]
    public string GridColor { get; set; } = "#2A2D2E";

    /// <summary>Gets or sets the canvas grid spacing in pixels.</summary>
    [Parameter]
    public double GridSpacing { get; set; } = 40;

    /// <summary>Gets or sets the canvas major grid line color.</summary>
    [Parameter]
    public string MajorGridColor { get; set; } = "#3A3D40";

    /// <summary>Gets or sets the number of minor cells between major grid lines.</summary>
    [Parameter]
    public int MajorLineEvery { get; set; } = 5;

    /// <summary>Gets or sets the canvas origin (world 0) axis line color.</summary>
    [Parameter]
    public string AxisColor { get; set; } = "#4D4D4D";

    /// <summary>Gets or sets the ruler band thickness reserved for the grid decorator overlay.</summary>
    [Parameter]
    public double RulerThickness { get; set; } = 28;

    private ElementReference _scroller;
    private ElementReference _canvasHost;
    private ElementReference _canvas;
    private ElementReference _grid;
    private ElementReference _axisX;
    private ElementReference _axisY;
    private ElementReference _content;
    private IJSObjectReference? _module;
    private DotNetObjectReference<WorkflowSurfaceBehavior>? _dotNetRef;
    private IJSObjectReference? _handle;
    private IJSObjectReference? _wheelHandle;
    private IJSObjectReference? _scrollHandle;

    private double _scrollLeft;
    private double _scrollTop;
    private double _viewportW = 800;
    private double _viewportH = 600;
    private double _canvasW = 1600;
    private double _canvasH = 1200;
    private double _lastContentX;
    private double _lastContentY;

    // 左/上画布扩展的内容平移：画布元素向四个方向长大，内容包装元素按此偏移右/下移，世界（节点/插槽）坐标因此不动，新露出的区域出现在左/上。
    private double _offsetX;
    private double _offsetY;
    private SurfaceViewport _viewport = null!;

    // 树模型不会自动刷新视图：这里订上节点/连线集合、树自身、虚拟连线与每个节点的锚点/尺寸。
    // 集合/树变化重建表面；节点的纯位置变化不重建 —— 见 OnNodePropertyChanged。
    private readonly HashSet<INodeComponent> _subscribedNodes = [];
    private ITreeComponent? _subscribedTreeModel;
    private ITreeHelper? _subscribedHelper;
    private INotifyPropertyChanged? _subscribedTreeNotifier;
    private INotifyPropertyChanged? _subscribedVirtualLink;

    // 可见集的线程安全投影：虚拟化 tick 可能在后台线程改 VisibleItems，缩放时直接枚举它会撞上
    // 「集合已修改」。增删事件本身就在改集合的那条线程上，这里只把它们记进并发字典；缩放只编组
    // DOM 里真有包装元素的节点（= 可见集），不再把全部 Tree.Nodes 编成字符串。
    private readonly ConcurrentDictionary<INodeComponent, byte> _visibleNodes =
        new(ReferenceEqualityComparer.Instance);
    private EventHandler<IWorkflowComponent>? _visibleItemAdded;
    private EventHandler<IWorkflowComponent>? _visibleItemRemoved;
    private INotifyCollectionChanged? _visibleItemsNotifier;

    // 挂在输入路由上的画布滚动口。本类拥有它、宿主拿它去滚；滚动容器是库渲染的 DOM，所以滚动走 JS。
    private SurfaceScroller? _surfaceScroller;
    private WorkflowSurfaceComposition? _surface;

    // 连线右键菜单：条目由宿主以 LinkMenu 传入，接线全在这里 —— 订输入面、弹出、挂起指针跟踪。
    private WorkflowInput? _input;
    private EventHandler<WfInput.PointerPressedEventArgs>? _menuPressed;
    private EventHandler<ILinkComponent>? _menuLinkRemoved;
    private int _menuLeft;
    private int _menuTop;

    // 悬停命中的节点/插槽（JS 只在命中 id 变了时回传）：Moved 路由据此把目标认成节点/插槽，
    // 认不到才回退到共享的连线曲线命中。
    private IWorkflowComponent? _hoverTarget;

    // 上一次被挂上来的树（引用比较）。恢复只因「换了树」触发一次，之后的渲染不再把用户滚回去。
    private ITreeComponent? _lastRestoreTree;
    private bool _hasPendingRestore;
    private double _pendingScrollX;
    private double _pendingScrollY;

    // 渲染闸门：只有结构变化才重建内容子树。纯位置变化（拖拽的每帧 Anchor）由节点包装元素经
    // JS 重定位、连线视图订着端点自绘，表面不重建 —— 这是本家最大的服务端开销。
    // volatile：虚拟化 tick 在后台线程置位，渲染线程消费。
    private volatile bool _renderRequested = true;

    // 小地图把视口块交给 JS 自行移动；没有小地图注册时不必每帧跨一次 interop。
    private int _minimapViewportSinks;

    // 虚拟化 tick 每 100ms 对每个可见节点无条件重发 Anchor/Size；缓存最后尺寸，
    // 尺寸没变就不重建表面（否则空闲时仍有 10 次/秒的整棵重渲染）。
    private readonly ConcurrentDictionary<INodeComponent, (double W, double H)> _lastSizes =
        new(ReferenceEqualityComparer.Instance);

    // 画布尺寸是「所有节点右下角的最大值」：只在集合/几何变化后重算，不在每次结构渲染重扫。
    // volatile：几何变化可能来自后台 tick 线程。
    private int _canvasSizeCount = -1;
    private volatile bool _canvasSizeDirty = true;
    private double _canvasMaxX;
    private double _canvasMaxY;

    // 表面导入一次模块，子孙行为共用（不再每节点/每插槽各 import 一次）。
    private readonly WorkflowJsModuleHandle _sharedModule = new();

    // 表面自己就是按键宿主（见 .razor 的 tabindex），生成的工程没有宿主代码，Delete 与 Escape 也有路由。
    // 删哪条仍由输入路由决定：这里只把按键翻译过去。
    private async Task OnSurfaceKeyDown(KeyboardEventArgs e)
    {
        // Escape 与菜单同层：菜单由表面弹，也由表面收，宿主不必再绑一次。
        if (e.Key == "Escape")
        {
            CloseLinkMenu();
        }

        await RouteKeyAsync(e, isDown: true);
    }

    private async Task OnSurfaceKeyUp(KeyboardEventArgs e) => await RouteKeyAsync(e, isDown: false);

    private async Task RouteKeyAsync(KeyboardEventArgs e, bool isDown)
    {
        if (_input is not { } input) return;

        // 键没有坐标，目标取路由**已经在跟踪**的那个指针目标（与六家原生适配器同形）：指针停在空白画布上时
        // 它是 null，链的尽头仍是树，Ctrl+Z 这类树级的键因此照常走得到。
        if (isDown)
        {
            RazorInputMapper.KeyDown(input, e.Key, e.Code, e.Repeat, _surfaceRoot, input.PointerTarget,
                e.CtrlKey, e.ShiftKey, e.AltKey, e.MetaKey);
        }
        else
        {
            RazorInputMapper.KeyUp(input, e.Key, e.Code, e.Repeat, _surfaceRoot, input.PointerTarget,
                e.CtrlKey, e.ShiftKey, e.AltKey, e.MetaKey);
        }

        await Task.CompletedTask;
    }

    // 视口坐标是右键那一刻记下的；菜单相对视口定位，与画布坐标无关。
    private string MenuLeftCss => _menuLeft.ToString(CultureInfo.InvariantCulture);
    private string MenuTopCss => _menuTop.ToString(CultureInfo.InvariantCulture);

    // 右键落在表面上：屏幕坐标只有 DOM 事件知道（先记下），再把这次右键喂进输入路由 ——
    // 命中由共享判定 LinkHitTestEx 给出，Target 非空时适配器自己订的 PointerPressed 才弹菜单；空白画布不给菜单。
    private async Task OnSurfaceContextMenu(MouseEventArgs e)
    {
        // 客户端坐标取整后写出去：整数字符串没有小数点，区域设置就碰不到它。
        _menuLeft = (int)Math.Round(e.ClientX);
        _menuTop = (int)Math.Round(e.ClientY);

        await RoutePointerAsync(SurfacePointerKind.Pressed, e.ClientX, e.ClientY, WfInput.MouseButton.Right,
            modifiers: RazorInputMapper.ModifiersOf(e.CtrlKey, e.ShiftKey, e.AltKey, e.MetaKey));
    }

    // 指针移动/松开也进输入路由：占位法（surface 自己转发）与逐线转发汇到同一个入口。
    // 悬停到节点/插槽时把那一级当目标交出去（否则只认连线，链上 slot → node → tree 永远走不到）。
    // 普通滚轮不在这里 —— 它整笔归 JS（见 veloxdev.workflow.js 的 initWheelScroll 与 RequestWheelScroll）。
    private async Task OnSurfacePointerMove(PlatformInput.PointerEventArgs e)
        => await RoutePointerAsync(SurfacePointerKind.Moved, e.ClientX, e.ClientY,
            target: _hoverTarget, modifiers: RazorInputMapper.ModifiersOf(e.CtrlKey, e.ShiftKey, e.AltKey, e.MetaKey));

    private async Task OnSurfacePointerUp(PlatformInput.PointerEventArgs e)
        => await RoutePointerAsync(SurfacePointerKind.Released, e.ClientX, e.ClientY, WfInput.MouseButton.Left,
            target: _hoverTarget, modifiers: RazorInputMapper.ModifiersOf(e.CtrlKey, e.ShiftKey, e.AltKey, e.MetaKey));

    // 换树才重接：按模型实例比对，同一棵树在重复的 OnParametersSet 里不再动订阅。
    private void SyncTreeSubscriptions()
    {
        if (ReferenceEquals(_subscribedTreeModel, Tree)) return;
        UnsubscribeTree();
        SubscribeTree(Tree);
    }

    private void SubscribeTree(ITreeComponent? tree)
    {
        if (tree is null) return;

        _subscribedTreeModel = tree;

        if (tree is INotifyPropertyChanged np)
        {
            _subscribedTreeNotifier = np;
            np.PropertyChanged += OnTreePropertyChanged;
        }

        tree.Nodes.CollectionChanged += OnNodesOrLinksChanged;
        tree.Links.CollectionChanged += OnNodesOrLinksChanged;

        // 虚拟连线自己发 PropertyChanged（Send/Receive/Reset 只改它、不改树），所以直接订它重画手势。
        if (tree.VirtualLink is INotifyPropertyChanged vp)
        {
            _subscribedVirtualLink = vp;
            vp.PropertyChanged += OnVirtualLinkPropertyChanged;
        }

        SubscribeNodeChanges(tree);
        SubscribeVisibleItemChanges(tree);
    }

    // 维护可见节点的并发投影（见 _visibleNodes）。事件在改 VisibleItems 的线程上触发，字典本身线程安全。
    private void SubscribeVisibleItemChanges(ITreeComponent tree)
    {
        var helper = tree.GetHelper();
        _subscribedHelper = helper;

        _visibleItemAdded = (_, item) =>
        {
            if (item is INodeComponent node) _visibleNodes[node] = 0;
        };
        _visibleItemRemoved = (_, item) =>
        {
            if (item is INodeComponent node) _visibleNodes.TryRemove(node, out byte _);
        };

        helper.VisibleItemAdded += _visibleItemAdded;
        helper.VisibleItemRemoved += _visibleItemRemoved;

        // Reset（Clear）不逐项发增删事件（生成的集合只调用 OnItemsResetIn*，TreeHelper 未实现）：
        // 这里跟着清空投影，否则 Uninstall 后仍留着一整棵树的陈旧条目。
        if (helper.VisibleItems is INotifyCollectionChanged notifier)
        {
            _visibleItemsNotifier = notifier;
            _visibleItemsNotifier.CollectionChanged += OnVisibleItemsCollectionChanged;
        }

        // 订阅前已在可见集里的节点补一次。若宿主没把虚拟化 tick 钉在 UI 线程上，这里可能撞上正在
        // 进行的增删 —— 忽略即可，之后的事件会补齐；缩放端在集合为空时退回 Tree.Nodes。
        try
        {
            foreach (var item in helper.VisibleItems)
            {
                if (item is INodeComponent node) _visibleNodes[node] = 0;
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void OnVisibleItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // 只有 Clear/Reset 会走到这里，且之后集合为空；随后的 Add 事件会重新填充。
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            _visibleNodes.Clear();
        }
    }

    private void UnsubscribeTree()
    {
        if (_subscribedTreeNotifier is not null)
        {
            _subscribedTreeNotifier.PropertyChanged -= OnTreePropertyChanged;
            _subscribedTreeNotifier = null;
        }

        if (_subscribedTreeModel is not null)
        {
            _subscribedTreeModel.Nodes.CollectionChanged -= OnNodesOrLinksChanged;
            _subscribedTreeModel.Links.CollectionChanged -= OnNodesOrLinksChanged;
            _subscribedTreeModel = null;
        }

        if (_subscribedVirtualLink is not null)
        {
            _subscribedVirtualLink.PropertyChanged -= OnVirtualLinkPropertyChanged;
            _subscribedVirtualLink = null;
        }

        if (_subscribedHelper is not null)
        {
            if (_visibleItemAdded is not null) _subscribedHelper.VisibleItemAdded -= _visibleItemAdded;
            if (_visibleItemRemoved is not null) _subscribedHelper.VisibleItemRemoved -= _visibleItemRemoved;
            if (_visibleItemsNotifier is not null)
            {
                _visibleItemsNotifier.CollectionChanged -= OnVisibleItemsCollectionChanged;
                _visibleItemsNotifier = null;
            }

            _visibleItemAdded = null;
            _visibleItemRemoved = null;
            _subscribedHelper = null;
        }

        _visibleNodes.Clear();
        UnsubscribeNodeChanges();
    }

    private void SubscribeNodeChanges(ITreeComponent tree)
    {
        // 集合可能被虚拟化/输入在枚举途中改动：先快照再逐项订阅。
        foreach (var node in tree.Nodes.ToArray())
        {
            SubscribeNode(node);
        }
    }

    private void SubscribeNode(INodeComponent? node)
    {
        if (node is INotifyPropertyChanged npc && _subscribedNodes.Add(node))
        {
            npc.PropertyChanged += OnNodePropertyChanged;
        }
    }

    private void UnsubscribeNode(INodeComponent? node)
    {
        if (node is null)
        {
            return;
        }

        _lastSizes.TryRemove(node, out _);
        if (_subscribedNodes.Remove(node) && node is INotifyPropertyChanged npc)
        {
            npc.PropertyChanged -= OnNodePropertyChanged;
        }
    }

    private void UnsubscribeNodeChanges()
    {
        foreach (var node in _subscribedNodes)
        {
            if (node is INotifyPropertyChanged npc)
                npc.PropertyChanged -= OnNodePropertyChanged;
        }
        _subscribedNodes.Clear();
        _lastSizes.Clear();
    }

    private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 拖拽中的节点位置与连线实时更新（Anchor/Size 变化）。缩放时表面已用 JS 同步盖上折叠后的
        // 节点几何与连线（applyZoomSurface），这里若重渲染整棵树，会用往返回来的旧值重建节点/连线层，
        // 缩放中途闪一下。
        if (e.PropertyName is nameof(INodeComponent.Anchor) or nameof(INodeComponent.Size))
        {
            if (WorkflowGeometryScope.IsZooming) return;

            // 位置变了，画布右/下边界可能增长。
            if (e.PropertyName is nameof(INodeComponent.Anchor))
            {
                _canvasSizeDirty = true;
                return;
            }

            // 虚拟化 tick 每 100ms 对每个可见节点无条件重发 Anchor/Size。Size 值没变就什么也不做（否则空闲时
            // 仍会 10 次/秒把画布标脏）；变了才记画布需要重扫。几何本身不重建表面，见下。
            if (sender is INodeComponent node)
            {
                var size = node.Size;
                if (_lastSizes.TryGetValue(node, out var cached)
                    && cached.W == size.Width
                    && cached.H == size.Height)
                {
                    return;
                }

                _lastSizes[node] = (size.Width, size.Height);
            }

            _canvasSizeDirty = true;

            // 纯几何变化不重建表面：节点包装元素/尺寸由 WorkflowNodeDragBehavior 经 JS 更新（拖拽中
            // 位置归 JS，Size 归 setNodeSize），连线视图订着端点各自重画。整棵重渲染只会每帧重建
            // O(可见节点+连线) 的渲染树 —— 这是本家最大的服务端开销。
            return;
        }
    }

    private void OnNodesOrLinksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _canvasSizeDirty = true;

        // 逐项增量维护订阅；只有整表 Reset（Clear / 批量替换）才走全量重接。链路的增删不进
        // _subscribedNodes（过滤掉），所以两条集合共用这一个处理器。
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            if (ReferenceEquals(sender, _subscribedTreeModel?.Nodes))
            {
                UnsubscribeNodeChanges();
                if (_subscribedTreeModel is not null) SubscribeNodeChanges(_subscribedTreeModel);
            }
        }
        else
        {
            if (e.OldItems is not null)
            {
                foreach (var item in e.OldItems)
                {
                    if (item is INodeComponent node) UnsubscribeNode(node);
                }
            }

            if (e.NewItems is not null)
            {
                foreach (var item in e.NewItems)
                {
                    if (item is INodeComponent node) SubscribeNode(node);
                }
            }
        }

        RequestRender();
    }

    private void OnTreePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _canvasSizeDirty = true;
        RequestRender();
    }

    private void OnVirtualLinkPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => RequestRender();

    // 请求一次结构渲染。几何变化不在这里 —— 见 OnNodePropertyChanged。
    private void RequestRender()
    {
        _renderRequested = true;
        _ = InvokeAsync(StateHasChanged);
    }

    /// <inheritdoc />
    protected override bool ShouldRender()
    {
        // 没有结构变化就不重建；StateHasChanged 只在 RequestRender / 宿主参数进来时放行。
        if (!_renderRequested)
        {
            return false;
        }

        _renderRequested = false;
        return true;
    }

    // 订输入面：右键按下与「菜单指着的那条线离树」两相都在这。路由按树取用（Core 缓存），
    // 换树就换实例，所以按实例比对重新接。
    private void WireLinkMenu()
    {
        var input = Tree is { } tree ? WorkflowInput.For(tree) : null;
        if (ReferenceEquals(input, _input)) return;

        if (_input is not null)
        {
            UnsubscribeMenuHub();
            // 菜单还开着就换树：先放开旧路由的挂起，别把它留在那儿。
            if (MenuLink is not null) MenuLink = null;
        }

        _input = input;
        // 换树：上一棵树上认出来的悬停目标不再成立，清掉等 JS 重新报。
        _hoverTarget = null;
        if (input is null) return;

        // 画布滚动归适配器（见 RequestWheelScroll）：订阅方被拦下之后从这里滚，不必知道这家的滚动容器是 DOM。
        _surfaceScroller ??= new SurfaceScroller(this);
        _surface ??= new WorkflowSurfaceComposition(
            _surfaceScroller,
            _surfaceScroller,
            new DelegateSurfaceMetricsSource(() => SurfaceMetrics.Create(
                _scrollLeft,
                _scrollTop,
                EffectiveContentX,
                EffectiveContentY,
                _viewportW,
                _viewportH,
                Math.Max(1, _viewportW),
                Math.Max(1, _viewportH),
                RulerThickness,
                0d,
                0d,
                0d)),
            new RazorViewportRestoreHost(this));
        input.Scroller = _surface;
        input.Navigator = _surface;

        var bound = input.Tree;
        _menuPressed = (_, e) => ShowLinkMenu(e);
        _menuLinkRemoved = (_, link) =>
        {
            // 「菜单不能比它指着的那条线活得久」：Delete、Undo、Agent 改树都走这条路。
            if (!ReferenceEquals(MenuLink, link)) return;
            CloseLinkMenu();
        };
        ((WfInput.IInputEvents)bound.GetHelper()).Input.PointerPressed += _menuPressed;
        bound.GetHelper().LinkRemoved += _menuLinkRemoved;
    }

    private void UnsubscribeMenuHub()
    {
        if (_input is not { } input) return;

        var helper = input.Tree.GetHelper();
        if (_menuPressed is not null && helper is WfInput.IInputEvents events) events.Input.PointerPressed -= _menuPressed;
        if (_menuLinkRemoved is not null) helper.LinkRemoved -= _menuLinkRemoved;

        // 只在还挂着自己那一个时才摘：同一棵树上两个表面时，摘别人的会把对方的滚动口一起清掉。
        if (ReferenceEquals(input.Scroller, _surface))
        {
            input.Scroller = null;
            input.Navigator = null;
        }

        _menuPressed = null;
        _menuLinkRemoved = null;
        _input = null;
    }

    // 命中连线且宿主真的给了条目才开菜单：空白处也会路由一次（Target 为 null），在这里挡掉。
    private void ShowLinkMenu(WfInput.PointerPressedEventArgs e)
    {
        if (!RazorInputMapper.IsRightButton(e.Button)) return;
        if (e.Target is not ILinkComponent link || LinkMenu is null) return;

        // 链上更靠前的一级（连线自己）可以否决这次按下 —— 它说不给菜单，这里就不给。
        if (e.Handle.PreventDefault) return;

        MenuLink = link;
        // 菜单在屏期间挂起悬停：指针移到菜单上不会清掉这次选中的连线。
        if (_input is { } input) input.IsSuspended = true;
        RequestRender();
    }

    // 收起即放开挂起。点条目、点背景、按 Escape 都走这里。
    private void CloseLinkMenu()
    {
        if (MenuLink is null) return;

        MenuLink = null;
        if (_input is { } input) input.IsSuspended = false;
        RequestRender();
    }

    // 点面板里任何一处都收起菜单 —— 与平台原生的右键菜单一致：条目一击即散。
    private void OnMenuPanelClick() => CloseLinkMenu();

    /// <summary>
    /// Routes one pointer event into the tree's input route, converting the viewport coordinates the browser
    /// reports into the canvas-local space the link curves are published in.
    /// </summary>
    /// <param name="kind">What the pointer did.</param>
    /// <param name="clientX">Viewport x of the pointer, as reported by the browser.</param>
    /// <param name="clientY">Viewport y of the pointer, as reported by the browser.</param>
    /// <param name="button">Which pointer button a press or a release concerns.</param>
    /// <param name="deltaY">Wheel movement in the adapter's shared sign convention (up is positive), for a wheel event.</param>
    /// <param name="target">
    /// The component the pointer is on when the DOM element that fired already knows it (a link view's
    /// <c>mouseenter</c>); left <see langword="null"/> the surface resolves it from the position.
    /// </param>
    /// <param name="modifiers">The modifier keys held while the event happened.</param>
    /// <remarks>
    /// While <see cref="WorkflowInput.IsSuspended"/> is set (a menu is open) the route keeps the pointer target,
    /// so moving onto the menu does not clear the one the menu acts on.
    /// </remarks>
    public async Task RoutePointerAsync(
        SurfacePointerKind kind, double clientX, double clientY,
        WfInput.MouseButton button = WfInput.MouseButton.None, double deltaY = 0, IWorkflowComponent? target = null,
        WfInput.InputModifiers modifiers = WfInput.InputModifiers.None)
    {
        // 路由按树取用（Core 只保留一处）：本家不持有实例，换树自然换路由
        if (_input is not { } input)
        {
            return;
        }

        if (await ToCanvasLocalAsync(clientX, clientY) is not { } local)
        {
            return;
        }

        var x = local[0];
        var y = local[1];
        target ??= input.Tree.HitTestVisibleLinks(x, y, input.HitRadius);

        // 租借、路由与归还都在翻译器里；这里在 Route 返回后只读路由维护的悬停连线。
        _ = kind switch
        {
            SurfacePointerKind.Entered => RazorInputMapper.Entered(
                input, x, y, 0, _surfaceRoot, target, modifiers),
            SurfacePointerKind.Exited => RazorInputMapper.Exited(
                input, x, y, 0, _surfaceRoot, target, modifiers),
            SurfacePointerKind.Pressed => RazorInputMapper.Pressed(
                input, x, y, 0, _surfaceRoot, target, button, 1, modifiers),
            SurfacePointerKind.Released => RazorInputMapper.Released(
                input, x, y, 0, _surfaceRoot, target, button, 1, modifiers),
            SurfacePointerKind.Wheel => RazorInputMapper.Wheel(
                input, x, y, 0, _surfaceRoot, target, 0d, deltaY, modifiers),
            _ => RazorInputMapper.Moved(
                input, x, y, 0, _surfaceRoot, target, modifiers),
        };

        // 悬停到连线上就把焦点收到表面根：Delete 才有路由，而「悬停（不点）就能删」是契约。
        // preventScroll 是本家对那一次「焦点把画布卷进视口」的防护 —— 不用它，鼠标碰到线画布就跳一段。
        if (input.HoveredLink is not null)
        {
            await _surfaceRoot.FocusAsync(preventScroll: true);
        }
    }

    /// <summary>
    /// Answers the JavaScript that is about to start one of the surface's own gestures (canvas pan):
    /// routes the press through <see cref="WorkflowInput"/> and hands back whether a subscriber refused it.
    /// </summary>
    /// <param name="localX">Canvas-local x of the press.</param>
    /// <param name="localY">Canvas-local y of the press.</param>
    /// <param name="button">The browser's <c>MouseEvent.button</c> number.</param>
    /// <param name="modifiers">The Core modifier bitmask (the browser's flags map onto it one for one).</param>
    /// <param name="targetId">The node or slot id under the press, or <see langword="null"/> over empty canvas or a link.</param>
    /// <returns><see langword="true"/> when a subscriber set <see cref="WorkflowEventHandle.PreventDefault"/>.</returns>
    [JSInvokable]
    public bool RequestPressVerdict(double localX, double localY, int button, int modifiers, string? targetId)
        => Tree is { } tree
           && RoutePress(tree, ResolveComponentTarget(targetId, tree), localX, localY, button, modifiers);

    /// <summary>
    /// Answers the JavaScript's Ctrl + wheel before it zooms: routes the wheel through <see cref="WorkflowInput"/>
    /// and hands back whether a subscriber refused this notch.
    /// </summary>
    /// <param name="localX">Canvas-local x of the pointer.</param>
    /// <param name="localY">Canvas-local y of the pointer.</param>
    /// <param name="deltaY">Wheel movement in the adapter's shared sign convention (up, zoom-in, is positive).</param>
    /// <param name="modifiers">The Core modifier bitmask.</param>
    /// <param name="targetId">The node or slot id under the pointer, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when a subscriber set <see cref="WorkflowEventHandle.PreventDefault"/>.</returns>
    [JSInvokable]
    public bool RequestWheelVerdict(double localX, double localY, double deltaY, int modifiers, string? targetId)
    {
        if (Tree is not { } tree)
        {
            return false;
        }

        var input = WorkflowInput.For(tree);
        var target = ResolveComponentTarget(targetId, tree)
                     ?? tree.HitTestVisibleLinks(localX, localY, input.HitRadius);
        var handle = RazorInputMapper.Wheel(
            input, localX, localY, 0, null, target, 0d, deltaY, modifiers);
        // 归还发生在 Route 的 finally，句柄的否决位到下一次同种租借才清 —— 这里读到的就是这次裁决。
        return handle.PreventDefault;
    }

    /// <summary>
    /// Answers the plain wheel the JavaScript has already suppressed: routes it through
    /// <see cref="WorkflowInput"/> and, when no subscriber refused this notch, applies the surface's default
    /// scroll itself — both axes. The page's scroll container must never scroll the workflow surface, so the
    /// adapter owns the wheel outright — this is the one place the default scroll happens.
    /// </summary>
    /// <param name="localX">Canvas-local x of the pointer.</param>
    /// <param name="localY">Canvas-local y of the pointer.</param>
    /// <param name="deltaX">Horizontal wheel movement, positive towards the right, in pixels.</param>
    /// <param name="deltaY">Vertical wheel movement in the adapter's shared sign convention (up is positive), in pixels.</param>
    /// <param name="modifiers">The Core modifier bitmask.</param>
    /// <param name="targetId">The node or slot id under the pointer, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when a subscriber set <see cref="WorkflowEventHandle.PreventDefault"/>.</returns>
    [JSInvokable]
    public bool RequestWheelScroll(double localX, double localY, double deltaX, double deltaY, int modifiers, string? targetId)
    {
        if (Tree is not { } tree)
        {
            return false;
        }

        var input = WorkflowInput.For(tree);
        var target = ResolveComponentTarget(targetId, tree)
                     ?? tree.HitTestVisibleLinks(localX, localY, input.HitRadius);
        var handle = RazorInputMapper.Wheel(
            input, localX, localY, 0, null, target, deltaX, deltaY, modifiers);

        if (handle.PreventDefault)
        {
            return true;
        }

        // 没被拦下：平台的滚动已经由 JS 同步 preventDefault 掉了，默认滚只有这里能补。
        // 两轴都转过去 —— JS 明明把 -deltaX/-deltaY 都送来了，从前这里写死 x 轴 0，纯横滚（deltaX≠0、
        // deltaY=0）于是变成 ScrollBy(0,0) 什么也不做（N3）。零增量那一轴由 ScrollBy 自己保证不动。
        _surfaceScroller?.ScrollBy(deltaX, deltaY);
        return false;
    }

    /// <summary>
    /// Records which node or slot the pointer is hovering, as reported by JavaScript (only when the hit
    /// changes). The move route resolves its target from this, so a node's or slot's own relay hears the
    /// hover; only when nothing is under the pointer does it fall back to the shared link-curve hit test.
    /// </summary>
    /// <param name="id">The hovered <c>data-veloxdev-node-id</c> / <c>-slot-id</c>, or <see langword="null"/>.</param>
    [JSInvokable]
    public void OnHoverTarget(string? id) => _hoverTarget = ResolveComponentTarget(id, Tree);

    // 这一笔按下建一次句柄：订阅者在树上置 PreventDefault，本家的手势（平移/拖拽/连线/缩放）就不执行 ——
    // 与六家原生适配器读句柄同一契约，只是这里裁决要跨一次 JS↔.NET 往返。
    private static bool RoutePress(
        ITreeComponent tree, IWorkflowComponent? target, double x, double y,
        int button, int modifiers)
    {
        var input = WorkflowInput.For(tree);
        target ??= tree.HitTestVisibleLinks(x, y, input.HitRadius);
        var handle = RazorInputMapper.Pressed(input, x, y, 0, null, target, button, 1, modifiers);
        // 句柄在租借时清零、归还时不清，所以 Route 返回后读到的正是这一笔的裁决。
        return handle.PreventDefault;
    }

    // 落在节点/插槽上的按下由组件自己路由 —— Blazor 没有隧道相，表面的起手（JS mousedown）比组件晚，
    // 句柄只能由组件这一侧取。返回订阅者是否否决了这一笔。
    internal static bool RouteComponentPress(
        ITreeComponent tree, IWorkflowComponent target, double x, double y, int button, int modifiers)
        => RoutePress(tree, target, x, y, button, modifiers);

    // JS 回传的 data-veloxdev-node-id / -slot-id 换回组件；认不到（空白、连线、已换树）返回 null。
    private static IWorkflowComponent? ResolveComponentTarget(string? id, ITreeComponent? tree)
    {
        if (tree is null || string.IsNullOrEmpty(id))
        {
            return null;
        }

        if (WorkflowRuntimeIds.TryFind<INodeComponent>(id, out var node) && node is not null)
        {
            return node;
        }

        if (WorkflowRuntimeIds.TryFind<ISlotComponent>(id, out var slot) && slot is not null)
        {
            return slot;
        }

        return null;
    }

    // 视口坐标 → canvas-local：容器是纯平移，所以换算整个交给 JS（与槽口锚点测量同一公式）。
    // 模块未加载（IsEnabled 关掉）时没有可转发的位置，直接放弃。
    private async Task<double[]?> ToCanvasLocalAsync(double clientX, double clientY)
    {
        if (_module is null || string.IsNullOrWhiteSpace(ScrollViewerId))
        {
            return null;
        }

        try
        {
            return await _module.InvokeAsync<double[]?>("toCanvasLocal", ScrollViewerId, clientX, clientY);
        }
        catch
        {
            return null;
        }
    }

    // 把最新视口快照广播给轻量覆盖层消费者（网格装饰器），它们无需拖着节点/连线内容子树就能重渲染。见 SurfaceViewportFeed。
    private readonly SurfaceViewportFeed _feed = new();

    // 表面的根元素（见 .razor 的 tabindex）：悬停到连线上时把焦点收到它，Delete 才有路由
    private ElementReference _surfaceRoot;

    private double ContentWidth => Math.Max(1, _canvasW - _offsetX);
    private double ContentHeight => Math.Max(1, _canvasH - _offsetY);

    /// <summary>
    /// Solid canvas background plus the grid CSS variables. The grid itself is a separate
    /// JS-positioned layer (see veloxdev.workflow.js), so the canvas carries no grid gradients and
    /// no size — the canvas host owns the size and is managed only by JS. Blazor re-renders of this
    /// style string therefore can never disturb the grid or shrink the canvas.
    /// </summary>
    private string CanvasBackgroundStyle
    {
        get
        {
            var spacing = Math.Max(8, GridSpacing);
            // JS 网格绘制器会从这个自定义属性读回网格间距，所以它必须可解析 —— 固定不变、用 '.'，与区域设置无关。
            return $"background-color:{Background};" +
                   $"--veloxdev-gs:{spacing.ToString("0.#", CultureInfo.InvariantCulture)}px;" +
                   $"--veloxdev-gc:{GridColor};--veloxdev-mgc:{MajorGridColor};--veloxdev-ac:{AxisColor};";
        }
    }

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        base.OnParametersSet();

        // 宿主重新下发参数（可能改了配色/尺寸/树）：放行一次渲染。
        _renderRequested = true;

        // 预留标尺带：世界 0 位于内容边界（标尺右/下方），网格线与标尺刻度因此和节点锚点对齐。只增不减，与 JS 侧经 OnSurfaceScroll 上报的边界扩展一致（向左/上平移只增大偏移）。
        _offsetX = Math.Max(_offsetX, RulerThickness);
        _offsetY = Math.Max(_offsetY, RulerThickness);

        if (!ReferenceEquals(_subscribedTreeModel, Tree))
        {
            _canvasSizeDirty = true;
        }

        SyncTreeSubscriptions();
        WireLinkMenu();
        CaptureViewportRestore();

        if (Tree is not null)
        {
            var (w, h) = ComputeCanvasSize();
            _canvasW = Math.Max(_canvasW, w + _offsetX);
            _canvasH = Math.Max(_canvasH, h + _offsetY);
            _viewport = BuildViewport();
        }
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);

        if (firstRender && IsEnabled)
        {
            try
            {
                _module = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/VeloxDev.Razor/veloxdev.workflow.js");
                // 子孙行为共用这一份导入；表面收尾时释放一次。
                _sharedModule.SetModule(_module);

                _dotNetRef = DotNetObjectReference.Create(this);
                var layout = Tree?.Layout;
                var contentX = layout?.ActualOffset.Horizontal ?? 0;
                var contentY = layout?.ActualOffset.Vertical ?? 0;
                // 恢复随初始表面一起进来，而不是后续调用，所以第一次上报就带着已保存位置而非原点。
                _handle = await _module.InvokeAsync<IJSObjectReference>("initSurface",
                    _scroller, _canvasHost, _dotNetRef, _canvasW, _canvasH, contentX, contentY, _offsetX, _offsetY,
                    _hasPendingRestore ? _pendingScrollX : 0, _hasPendingRestore ? _pendingScrollY : 0);
                _hasPendingRestore = false;

                if (ZoomEnabled)
                {
                    _wheelHandle = await _module.InvokeAsync<IJSObjectReference>("initWheelZoom", _scroller, _dotNetRef);
                }

                // 普通滚轮整笔归适配器：JS 在滚轮事件里**同步** preventDefault（平台的滚动容器一次都不许滚画布），
                // 再把这一笔交给 RequestWheelScroll 定夺 —— 没被拦下时默认竖滚由适配器补上。与 Ctrl+滚轮那条
                // 缩放路互斥（两边都按 ctrlKey 分流），一笔物理滚轮因此只路由一次。
                _scrollHandle = await _module.InvokeAsync<IJSObjectReference>("initWheelScroll", _scroller, _dotNetRef);
            }
            catch
            {
                // 导入失败时不留下永远等模块的子孙。
                _sharedModule.SetUnavailable();
                throw;
            }
        }
        else if (firstRender)
        {
            // 表面未启用：子孙若各自启用则回退到自己的导入（与共享前一致）。
            _sharedModule.SetUnavailable();
        }
        else if (_hasPendingRestore && IsEnabled && _module is not null && !string.IsNullOrWhiteSpace(ScrollViewerId))
        {
            // 表面已激活后才换进来的树：滚动归 JS，所以恢复是一次 JS 调用。无需延迟 —— 模块已初始化、DOM 已布局。
            _hasPendingRestore = false;
            await _module.InvokeVoidAsync("scrollToPosition", ScrollViewerId, _pendingScrollX, _pendingScrollY);
        }
    }

    /// <summary>
    /// JS wheel callback. The argument is the signed wheel delta-y accumulated by the coalescing
    /// wheel handler: a human fast-flick sends several wheel events inside one SignalR round-trip, so
    /// the JS sums their deltas and we apply the NET count of notches here as compounding 1.1× steps
    /// in a SINGLE call. Each step captures the same world pivot and collapses nodes about it, but
    /// only the FINAL state is pushed to the DOM (one atomic <c>applyZoomSurface</c>), so a burst can
    /// never paint an intermediate stale frame and no notches are lost. Positive delta = zoom in.
    /// </summary>
    [JSInvokable]
    public async Task OnWheelZoom(int wheelDelta, double scrollX, double scrollY, double viewportW, double viewportH, double reachW, double reachH)
    {
        if (Tree is null)
        {
            return;
        }

        var layout = Tree.Layout;

        if (layout.ZoomCenter == ZoomCenter.ViewportCenter)
        {
            // 一次缩放事务：激活期间所有逐节点几何写入者（包装元素 SyncPosition、尺寸重渲染、树重渲染）让位 —— 下面的原子 applyZoomSurface 是该手势唯一的几何权威，浏览器不会出现中间帧把折叠节点画在旧的平移/滚动上（缩放闪烁）。
            using var _zoomScope = WorkflowGeometryScope.Zoom();
            var previousScale = layout.Scale.Horizontal;

            // 整段连发只捕获一次视口中心下方的世界点 —— 滚动状态在唯一一次最终应用前不变，同一枢轴在每个复合步都成立。
            // scrollX/Y、viewportW/H、reachW/H 由 JS 滚轮处理器在连发开始时从 DOM 实时捕获（eff = DOM 滚动 − JS 边界预留）。
            // 快速第二次连发因此绕视口正下方的精确世界点缩放，绝不靠上次上报的滚动 —— 它一个往返的滞后曾把偏心偏移当成真相烘进去（深度缩放不可恢复的漂移）。
            var (wx, wy) = WorkflowSurfaceMath.WorldAtViewportCenter(scrollX, scrollY, viewportW, viewportH, layout);
            layout.CollapsePivot = new Anchor(wx, wy, 0);

            var notches = Math.Abs(wheelDelta) / 120d;
            var count = (int)Math.Max(1, Math.Round(notches));
            // 滚轮向上到达时 wheelDelta 为正（JS 处理器取反浏览器的 deltaY）且为放大：Scale 是折叠因子，放大要除以 1/1.1。
            var factor = wheelDelta > 0 ? 1 / 1.1 : 1.1;

            for (var i = 0; i < count; i++)
            {
                var next = Math.Max(0.1, Math.Min(10, layout.Scale.Horizontal * factor));
                layout.Scale = new Scale(next, next);
            }

            // 深度放大把负向内容折叠到 w/Scale、越过固定 NegativeOffset，把左/上内容推出可达的 DOM 宿主。
            // 现在扩大覆盖（单调，只有正向内容时无事），下面的 contentW/H、夹取与原子 applyZoomSurface 就会同帧读到新的 ActualOffset/ActualSize。
            WorkflowSurfaceMath.EnsureNegativeCover(Tree);

            // 比例低于 1 时画布内容随放大自动延伸（ActualSize = world / scale），夹取还可能增大 NegativeOffset（内容右/下移）。把新偏移与新范围连同下面的滚动原子地推给 DOM；先照 XAML 几家那样按变化后的模型范围算滚动。
            // 内容宽 = 模型 ActualSize（连线层），但不小于 DOM 宿主当前可达内容（reachW，由 JS 滚轮处理器实时读），这样边缘平移扩过的宿主不会被夹得比用户已滚到的还短。夹取上限是有效滚动范围（内容 − 视口），与我们扩展后 JS 宿主将暴露的一致。
            var contentW = Math.Max(1, Math.Max(layout.ActualSize.Width, reachW));
            var contentH = Math.Max(1, Math.Max(layout.ActualSize.Height, reachH));
            var (tx0, ty0) = WorkflowSurfaceMath.PivotCenterScroll(wx, wy, layout, viewportW, viewportH);
            _ = WorkflowSurfaceMath.ClampScrollOffset(tx0, Math.Max(0, contentW - viewportW), layout, horizontal: true);
            _ = WorkflowSurfaceMath.ClampScrollOffset(ty0, Math.Max(0, contentH - viewportH), layout, horizontal: false);

            // 夹取可能增大了 NegativeOffset、移动了内容 —— 按新偏移/比例/范围重推滚动，枢轴才正好落在视口中心（第一趟 PivotCenterScroll 用的是夹取前的偏移）。
            var (tx, ty) = WorkflowSurfaceMath.PivotCenterScroll(wx, wy, layout, viewportW, viewportH);
            tx = Math.Max(0, tx);
            ty = Math.Max(0, ty);

            // 一次原子 JS 步骤：把内容重平移到新 ActualOffset、扩展宿主让滚动范围覆盖（可能自动延伸的）模型内容，再滚动 —— 全在一个同步块里，浏览器按一帧绘制，世界不会出现「旧平移 + 新滚动」的中间帧（旧的左右闪烁）。生效空间长度：JS 会补回自己的边界预留。
            // 节点几何并入同一原子块：Scale 改变后每个节点折叠后的 Anchor/Size getter（world / scale）已正确，把它们编组过去，JS 同步重摆现有池化包装元素、并持续重申（surfaceZoomState 落定循环）直到异步的 .NET 逐节点渲染收敛 —— 陈旧渲染不会画出哪怕一帧旧折叠值。
            // 等待这一次原子应用，DOM（平移 + 宿主扩展 + 滚动 + 节点/连线几何）在本次连发返回前完全盖好，下一次连发的实时 DOM 读取因此是落定的最终态，绝不是半应用的中间态。
            if (_module is not null && !string.IsNullOrWhiteSpace(ScrollViewerId))
            {
                // 连线曲线也由后端按新的折叠锚点算好控制点，JS 只负责把控制点写进 SVG。
                var linkGeometry = BuildZoomLinkGeometry(previousScale, layout.Scale.Horizontal);
                await _module.InvokeVoidAsync("applyZoomSurface",
                    ScrollViewerId,
                    layout.ActualOffset.Horizontal, layout.ActualOffset.Vertical,
                    contentW, contentH,
                    tx, ty,
                    NodeZoomGeometry(),
                    linkGeometry);
            }
        }
        else
        {
            var notches = Math.Abs(wheelDelta) / 120d;
            var count = (int)Math.Max(1, Math.Round(notches));
            // 滚轮向上（wheelDelta 为正）放大：Scale 是折叠因子，放大要除以 1/1.1。
            var factor = wheelDelta > 0 ? 1 / 1.1 : 1.1;
            for (var i = 0; i < count; i++)
            {
                var next = Math.Max(0.1, Math.Min(10, layout.Scale.Horizontal * factor));
                layout.Scale = new Scale(next, next);
            }
        }
    }

    // 连线视图统一的控制点拉出量（模板与完整 Demo 的 LinkView 都用 40）。
    private const double LinkPullMinimum = 40d;

    // 把一组连线的几何在后端算成控制点交给 JS：每项 [linkId, x0,y0,x1,y1,x2,y2,x3,y3]。
    // 端口方向与拉出量都由 Core LinkCurve.LinkCurvePoints 决定，JS 不再自己算曲线。
    private static string[][]? BuildLinkGeometry(
        IEnumerable<ILinkComponent>? links,
        double scaleFactor,
        IReadOnlyDictionary<ISlotComponent, (double X, double Y)>? overrides)
    {
        if (links is null) return null;

        var packets = new List<string[]>();
        foreach (var link in links)
        {
            if (link?.Sender is null || link.Receiver is null) continue;
            if (!TryLinkEndpoint(link.Sender, scaleFactor, overrides, out var sx, out var sy)) continue;
            if (!TryLinkEndpoint(link.Receiver, scaleFactor, overrides, out var ex, out var ey)) continue;

            var points = LinkCurve.LinkCurvePoints(link, sx, sy, ex, ey, LinkPullMinimum);
            if (points.Length < 4) continue;
            var finite = true;
            for (var i = 0; i < 4; i++)
            {
                if (!double.IsFinite(points[i].X) || !double.IsFinite(points[i].Y))
                {
                    finite = false;
                    break;
                }
            }
            if (!finite) continue;

            packets.Add(
            [
                WorkflowRuntimeIds.Get(link),
                Invariant(points[0].X), Invariant(points[0].Y),
                Invariant(points[1].X), Invariant(points[1].Y),
                Invariant(points[2].X), Invariant(points[2].Y),
                Invariant(points[3].X), Invariant(points[3].Y),
            ]);
        }

        return packets.Count == 0 ? null : packets.ToArray();
    }

    private static bool TryLinkEndpoint(
        ISlotComponent slot, double scaleFactor,
        IReadOnlyDictionary<ISlotComponent, (double X, double Y)>? overrides,
        out double x, out double y)
    {
        if (overrides is not null && overrides.TryGetValue(slot, out var overridden))
        {
            x = overridden.X;
            y = overridden.Y;
            return double.IsFinite(x) && double.IsFinite(y);
        }

        var anchor = slot.Anchor;
        x = anchor.Horizontal * scaleFactor;
        y = anchor.Vertical * scaleFactor;
        return double.IsFinite(x) && double.IsFinite(y);
    }

    private static string Invariant(double value)
        => value.ToString("0.####", CultureInfo.InvariantCulture);

    // 拖拽/插槽测量后，只重算与某个节点相连的连线；measuredSlots 覆盖被测节点的最新插槽中心。
    internal static string[][]? BuildLinkGeometryForNode(
        INodeComponent? node,
        IReadOnlyDictionary<ISlotComponent, (double X, double Y)>? overrides = null)
    {
        if (node?.Parent?.Links is not { } links) return null;
        var touched = new List<ILinkComponent>();
        foreach (var link in links)
        {
            if (link is null) continue;
            if (ReferenceEquals(link.Sender?.Parent, node) || ReferenceEquals(link.Receiver?.Parent, node))
            {
                touched.Add(link);
            }
        }
        return BuildLinkGeometry(touched, 1d, overrides);
    }

    // 缩放后槽位尚未重测，先用旧画布局部锚点按 scale 比例预测新坐标。
    private string[][]? BuildZoomLinkGeometry(double previousScale, double nextScale)
    {
        if (Tree?.Links is not { } links) return null;
        var scaleFactor = previousScale > 0d && nextScale > 0d
                          && double.IsFinite(previousScale) && double.IsFinite(nextScale)
            ? previousScale / nextScale
            : 1d;
        var all = new List<ILinkComponent>();
        foreach (var link in links)
        {
            if (link is not null) all.Add(link);
        }
        if (Tree.VirtualLink is { } virtualLink) all.Add(virtualLink);
        return BuildLinkGeometry(all, scaleFactor, null);
    }

    internal void PushLinkGeometryForNode(INodeComponent? node)
        => PushLinkGeometryPackets(BuildLinkGeometryForNode(node));

    internal void PushLinkGeometry(ILinkComponent? link)
    {
        if (link is null)
        {
            return;
        }
        PushLinkGeometryPackets(BuildLinkGeometry(new List<ILinkComponent> { link }, 1d, null));
    }

    private void PushLinkGeometryPackets(string[][]? packets)
    {
        if (packets is null || _module is null || string.IsNullOrWhiteSpace(ScrollViewerId))
        {
            return;
        }
        _ = _module.InvokeVoidAsync("applyLinkGeometry", ScrollViewerId, packets);
    }

    /// <summary>
    /// Marshals each node's collapsed geometry (world / scale) so JS can reposition the pooled
    /// wrappers synchronously inside <c>applyZoomSurface</c> — the same browser frame as the scroll.
    /// The node's <c>Anchor</c>/<c>Size</c> getters already return collapsed (post-scale) values once
    /// <see cref="CanvasLayout.Scale"/> is set, so this needs no per-node scale bookkeeping here.
    /// Marshaled as a <c>string[][]</c> (JS interop handles double[] cleanly but the wrapper contract
    /// is stringly-typed like the slot-layout batches); the target element is resolved by the
    /// <c>data-veloxdev-node-id</c> each wrapper renders, so no DOM-order assumption is needed.
    /// </summary>
    private string[][]? NodeZoomGeometry()
    {
        // 编组树里所有节点：宿主可能把全部 Tree.Nodes 都物化（完整 Demo 的 ViewPool 绑 tree.Nodes，
        // 不是 VisibleItems），只发可见集会漏掉未进 VisibleItems 的包装元素，缩放帧里它们停在旧
        // 几何，异步重渲染再移动节点时连线端点就与节点错位。不存在的包装元素由 JS 按 id 跳过。
        if (Tree?.Nodes is null) return null;

        var nodes = Tree.Nodes.ToArray();
        var batch = new List<string[]>(nodes.Length);
        foreach (var node in nodes)
        {
            if (node is null) continue;
            var id = WorkflowRuntimeIds.Get(node);
            var anchor = node.Anchor;
            var size = node.Size;
            if (size.Width <= 0d || size.Height <= 0d) continue;
            batch.Add(
            [
                id,
                anchor.Horizontal.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                anchor.Vertical.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                size.Width.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                size.Height.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            ]);
        }

        return batch.Count == 0 ? null : batch.ToArray();
    }

    [JSInvokable]
    public void OnSurfaceScroll(double scrollLeft, double scrollTop, double viewportW, double viewportH, double canvasW, double canvasH, double offsetX, double offsetY)
    {
        _scrollLeft = scrollLeft;
        _scrollTop = scrollTop;
        _viewportW = Math.Max(1, viewportW);
        _viewportH = Math.Max(1, viewportH);

        // 让 .NET 侧画布尺寸与内容平移跟 JS 侧自动扩展（只增）保持同步，后续重渲染不会把已在边缘扩展过的画布缩回去，也不会在用户平移中重置左/上偏移。
        var grew = false;
        if (canvasW > _canvasW)
        {
            _canvasW = canvasW;
            grew = true;
        }

        if (canvasH > _canvasH)
        {
            _canvasH = canvasH;
            grew = true;
        }

        if (offsetX > _offsetX)
        {
            _offsetX = offsetX;
            grew = true;
        }

        if (offsetY > _offsetY)
        {
            _offsetY = offsetY;
            grew = true;
        }

        if (Tree is not null)
        {
            var layout = Tree.Layout;
            var contentX = layout?.ActualOffset.Horizontal ?? 0;
            var contentY = layout?.ActualOffset.Vertical ?? 0;
            // 规范（上报）坐标系 —— 与 XAML 几家一致：预留标尺内缩与左/上越界增长都只是视觉平移，所以这里上报的 world-left 是 scroll − (ActualOffset + 越界量)。装饰器为刻度再加回标尺预留。
            var effX = contentX + Math.Max(0, _offsetX - RulerThickness);
            var effY = contentY + Math.Max(0, _offsetY - RulerThickness);

            // 让虚拟化可见区修正与预留标尺带保持一致，标尺下方的节点才不会提前一个标尺厚度被剔除。
            Tree.SetVirtualizeInset(left: RulerThickness, top: RulerThickness);

            // 视口记账交给共享的 SurfaceMetricsPush：视口尺寸、画布局部位置与持久化位置由一处写入。
            // 这里构造的快照只为 PushViewport 服务；覆盖层（网格/小地图）由 JS 量出的可用区自行定位，
            // 因为 RenderFragment 拿不到组件实例，无法走 PushGrid / PushMinimap。
            var metrics = SurfaceMetrics.Create(
                scrollLeft, scrollTop, effX, effY,
                _viewportW, _viewportH,
                Math.Max(1, _viewportW), Math.Max(1, _viewportH),
                RulerThickness, 0d, 0d, 0d);
            try
            {
                SurfaceMetricsPush.PushViewport(metrics, Tree);
            }
            catch
            {
                // 尽力而为的视口记账；有些树可能不支持。
            }

            _viewport = BuildViewport();

            // 轻量覆盖层（网格装饰器）经 feed 更新，纯滚动不动节点/连线内容子树。画布宿主/网格/坐标轴归 JS，网格不再依赖重渲染。只有画布增长（边缘扩展）会改变连线层尺寸（SurfaceCanvas 上下文），所以只有那时才重渲染整个表面。
            _feed.Publish(_viewport);
            // 缩略图画在节点/世界内容之上，所以必须用物理可见世界矩形（含边缘平移）—— 而不是规范（排除标尺）的那个。
            var physX = WorkflowSurfaceMath.ToCanvasLocal(scrollLeft, _offsetX + contentX);
            var physY = WorkflowSurfaceMath.ToCanvasLocal(scrollTop, _offsetY + contentY);
            PushMinimapViewport(physX, physY);
            PushSurfaceLayout(contentX, contentY);
            if (grew)
            {
                RequestRender();
            }
        }
    }

    /// <summary>
    /// Pushes the current viewport canvas-local rect to the minimap's JS, which moves the viewport-block
    /// indicator directly (no .NET re-render). No-op when no minimap has registered that scroller id.
    /// </summary>
    private void PushMinimapViewport(double localX, double localY)
    {
        if (_minimapViewportSinks > 0
            && _module is not null
            && !string.IsNullOrWhiteSpace(ScrollViewerId))
        {
            _ = _module.InvokeVoidAsync("setMinimapViewport",
                ScrollViewerId, localX, localY, _viewportW, _viewportH);
        }
    }

    // 小地图初始化完成后登记：此后才值得每帧推视口块。登记时立刻补推一次当前视口，
    // 免得「小地图晚于首次滚动挂载」时块停在原点。
    internal void RegisterMinimapViewport()
    {
        Interlocked.Increment(ref _minimapViewportSinks);
        if (Tree?.Layout is { } layout)
        {
            var physX = WorkflowSurfaceMath.ToCanvasLocal(_scrollLeft, _offsetX + layout.ActualOffset.Horizontal);
            var physY = WorkflowSurfaceMath.ToCanvasLocal(_scrollTop, _offsetY + layout.ActualOffset.Vertical);
            PushMinimapViewport(physX, physY);
        }
    }

    internal void UnregisterMinimapViewport() => Interlocked.Decrement(ref _minimapViewportSinks);

    /// <summary>
    /// Pushes the content translate (layout.ActualOffset) to JS so the grid/axis layers can align
    /// with world 0. The JS already tracks the edge-expansion offset (offsets.x/y); this supplies
    /// the layout offset on top. Only pushed when it changes (rare).
    /// </summary>
    private void PushSurfaceLayout(double contentX, double contentY)
    {
        if (_module is not null
            && !string.IsNullOrWhiteSpace(ScrollViewerId)
            && (Math.Abs(contentX - _lastContentX) > double.Epsilon
                || Math.Abs(contentY - _lastContentY) > double.Epsilon))
        {
            _lastContentX = contentX;
            _lastContentY = contentY;
            _ = _module.InvokeVoidAsync("setSurfaceLayout", ScrollViewerId, contentX, contentY);
        }
    }

    private (double W, double H) ComputeCanvasSize()
    {
        var layout = Tree?.Layout;
        double w = layout?.ActualSize.Width ?? 0;
        double h = layout?.ActualSize.Height ?? 0;

        if (Tree?.Nodes is not null)
        {
            // 只在集合或几何变化后重扫；纯滚动/结构渲染复用上次的最大右下角。
            if (_canvasSizeDirty || Tree.Nodes.Count != _canvasSizeCount)
            {
                double maxX = 0, maxY = 0;
                // 节点的几何 getter 可能改动集合：先快照，扫描只读自己的副本。
                foreach (var node in Tree.Nodes.ToArray())
                {
                    maxX = Math.Max(maxX, node.Anchor.Horizontal + node.Size.Width);
                    maxY = Math.Max(maxY, node.Anchor.Vertical + node.Size.Height);
                }

                _canvasMaxX = maxX;
                _canvasMaxY = maxY;
                _canvasSizeCount = Tree.Nodes.Count;
                _canvasSizeDirty = false;
            }

            w = Math.Max(w, Math.Max(_canvasMaxX + 200, _viewportW + 600));
            h = Math.Max(h, Math.Max(_canvasMaxY + 200, _viewportH + 600));
        }
        else
        {
            w = Math.Max(w, Math.Max(_canvasMaxX + 200, _viewportW + 600));
            h = Math.Max(h, Math.Max(_canvasMaxY + 200, _viewportH + 600));
        }

        return (w, h);
    }

    private SurfaceViewport BuildViewport()
        => new(
            Tree ?? throw new InvalidOperationException("WorkflowSurfaceBehavior requires a Tree."),
            _scrollLeft,
            _scrollTop,
            _viewportW,
            _viewportH,
            EffectiveContentX,
            EffectiveContentY);

    /// <summary>Effective world origin in the canonical frame: ActualOffset + any left/top overscroll
    /// growth beyond the reserved ruler (which is a visual translate, like the XAML adapters).</summary>
    private double EffectiveContentX => (Tree?.Layout?.ActualOffset.Horizontal ?? 0) + Math.Max(0, _offsetX - RulerThickness);
    private double EffectiveContentY => (Tree?.Layout?.ActualOffset.Vertical ?? 0) + Math.Max(0, _offsetY - RulerThickness);

    // 树刚换过且不是上一棵：把存档视口换算成本家的滚动目标。
    // 本家的滚动空间比别的家多一段「超出 ruler 预留的平移」（见 OnSurfaceScroll 的 effX/effY），
    // 恢复必须加上同一个量，否则位置会差出 ruler 那一段。
    private void CaptureViewportRestore()
    {
        if (ReferenceEquals(Tree, _lastRestoreTree)) return;

        _lastRestoreTree = Tree;
        _hasPendingRestore = false;

        if (Tree is null || !WorkflowSurfaceMath.HasViewportRestore(Tree.Layout)) return;

        var layout = Tree.Layout;
        // 存档位置是画布局部坐标，Core 负责换回滚动坐标；本家还要补上「超出标尺预留」的 JS 越界量，
        // 因为那段平移只存在于 DOM 边缘扩展里，模型 ActualOffset 不含它。
        var restore = WorkflowSurfaceMath.ViewportRestoreScroll(layout);
        _pendingScrollX = restore.Horizontal + Math.Max(0, _offsetX - RulerThickness);
        _pendingScrollY = restore.Vertical + Math.Max(0, _offsetY - RulerThickness);
        _hasPendingRestore = true;
    }

    /// <summary>
    /// Centers a world point, growing the DOM canvas when the target is outside the current scroll range.
    /// </summary>
    /// <remarks>
    /// The model grows first (<see cref="WorkflowSurfaceMath.ClampScrollOffset"/>, exact 1:1), then one JS call
    /// applies the new offset/extent and the scroll together — otherwise the browser would clamp the scroll to
    /// the old extent and the point would stop at the edge instead of the center.
    /// </remarks>
    private async Task CenterOnAsync(double localX, double localY)
    {
        var module = _module;
        var id = ScrollViewerId;
        if (module is null || string.IsNullOrWhiteSpace(id) || Tree?.Layout is not { } layout) return;

        var (desiredX, desiredY) = WorkflowSurfaceMath.CenterScroll(localX, localY, _viewportW, _viewportH, layout);
        var maxH = Math.Max(0d, _canvasW - _viewportW - _offsetX);
        var maxV = Math.Max(0d, _canvasH - _viewportH - _offsetY);

        var clampedX = WorkflowSurfaceMath.ClampScrollOffset(desiredX, maxH, layout, horizontal: true);
        var clampedY = WorkflowSurfaceMath.ClampScrollOffset(desiredY, maxV, layout, horizontal: false);
        if (clampedX != desiredX || clampedY != desiredY)
        {
            // 负向增长改 ActualOffset，正向增长改 ActualSize；按新布局重算目标和内容范围，再一次性下发给 DOM。
            (desiredX, desiredY) = WorkflowSurfaceMath.CenterScroll(localX, localY, _viewportW, _viewportH, layout);
        }

        await module.InvokeVoidAsync("applySurfaceNavigation", id,
            layout.ActualOffset.Horizontal, layout.ActualOffset.Vertical,
            Math.Max(1d, layout.ActualSize.Width), Math.Max(1d, layout.ActualSize.Height),
            Math.Max(0d, desiredX), Math.Max(0d, desiredY));
    }

    // 画布滚动的中立请求。收的是**滚轮增量**（正 = 远离用户），换算成本家（DOM）的步长 ——
    // 浏览器把滚轮增量报成像素（line/page 模式已由 JS 归一），所以一格就是一格像素，与原生一致。
    private sealed class RazorViewportRestoreHost(WorkflowSurfaceBehavior owner) : ISurfaceViewportRestoreHost
    {
        public bool IsRestoreEnabled => owner._module is not null && !string.IsNullOrWhiteSpace(owner.ScrollViewerId);

        public double HorizontalMaximum => Math.Max(0d, owner._canvasW - owner._viewportW - owner._offsetX);

        public double VerticalMaximum => Math.Max(0d, owner._canvasH - owner._viewportH - owner._offsetY);

        public void ApplyOffset(double horizontalOffset, double verticalOffset)
        {
            owner._scrollLeft = horizontalOffset;
            owner._scrollTop = verticalOffset;
            if (owner._module is { } module && !string.IsNullOrWhiteSpace(owner.ScrollViewerId))
            {
                _ = module.InvokeVoidAsync("scrollToPosition", owner.ScrollViewerId, horizontalOffset, verticalOffset);
            }
        }

        public void DeferRestore(Action restore)
            => _ = owner.InvokeAsync(() =>
            {
                restore();
                owner.StateHasChanged();
            });
    }

    private sealed class SurfaceScroller : IWorkflowSurfaceScroller, IWorkflowSurfaceNavigator
    {
        private readonly WorkflowSurfaceBehavior owner;

        public SurfaceScroller(WorkflowSurfaceBehavior owner) => this.owner = owner;

        public void ScrollBy(double wheelDeltaX, double wheelDeltaY)
        {
            var module = owner._module;
            var id = owner.ScrollViewerId;
            if (module is null || string.IsNullOrWhiteSpace(id))
            {
                return;
            }

            // 横轴正 = 向右，偏移同向取加；纵轴正 = 远离用户 = 视口上移，偏移取减 —— 两轴的「正」不是同一个物理方向。
            // 滚动容器是 DOM，只能过 JS 滚它。
            _ = module.InvokeVoidAsync("scrollSurfaceBy", id, wheelDeltaX, -wheelDeltaY);
        }

        public void CenterOn(double localX, double localY) => _ = owner.CenterOnAsync(localX, localY);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // 先摘模型订阅，拆 JS 句柄期间不再有回调进来要求重渲染。
        UnsubscribeTree();

        // 菜单还开着就收尾：先放开输入路由的挂起，别把它留在那儿。
        if (MenuLink is not null) MenuLink = null;

        UnsubscribeMenuHub();

        if (_handle is not null)
        {
            try
            {
                await _handle.InvokeVoidAsync("dispose");
            }
            catch
            {
            }

            try
            {
                await _handle.DisposeAsync();
            }
            catch
            {
            }
        }

        if (_wheelHandle is not null)
        {
            try
            {
                await _wheelHandle.InvokeVoidAsync("dispose");
            }
            catch
            {
            }

            try
            {
                await _wheelHandle.DisposeAsync();
            }
            catch
            {
            }
        }

        if (_scrollHandle is not null)
        {
            try
            {
                await _scrollHandle.InvokeVoidAsync("dispose");
            }
            catch
            {
            }

            try
            {
                await _scrollHandle.DisposeAsync();
            }
            catch
            {
            }
        }

        _dotNetRef?.Dispose();
        // 模块由表面唯一持有：共享句柄释放它（子孙只借用，不释放）。
        await _sharedModule.DisposeAsync();
    }
}
