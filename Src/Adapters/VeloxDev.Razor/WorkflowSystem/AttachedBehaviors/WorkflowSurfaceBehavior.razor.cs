using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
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
    /// <summary>Creates the surface and assigns it a unique frame epoch.</summary>
    public WorkflowSurfaceBehavior()
    {
        _epoch = Interlocked.Increment(ref _epochCounter);
    }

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
    private SurfaceViewport _viewport = null!;
    private bool _surfacePanActive;

    // JS 回报的 DOM 事实（窗口/滚动条/标尺带），SurfaceMetrics 只在这里按 Core 公式组装。
    private double _surfaceWidth;
    private double _surfaceHeight;
    private double _verticalScrollBar;
    private double _horizontalScrollBar;
    private double _measuredRulerBand;
    private bool _hasMeasuredRulerBand;

    // 固定视觉标尺预留：世界 0 位于画布内 RulerReserve 处（内容/网格/轴平移 = 预留 + ActualOffset）。
    internal double RulerReserve => Math.Max(0d, RulerThickness);

    // 帧代号与单调帧号：JS 只接受当前表面的帧，并丢弃不新于已应用帧号的输入。
    private static int _epochCounter;
    private readonly int _epoch;
    private long _frameId;

    // 视口恢复状态机（Core）：换树时捕获一次；首次帧直接落在存档位置，不先画原点。
    private readonly SurfaceViewportRestoreCore _restore = new();

    // 节点卡片设计宽度（模板经 WorkflowNodeDragBehavior.DesignWidth 登记）：后端据此把 cardScale 算进节点帧，
    // JS 不再从 DOM 读设计宽度。
    private readonly ConcurrentDictionary<INodeComponent, double> _designWidths =
        new(ReferenceEqualityComparer.Instance);

    // 每个节点最近一次节点几何帧的帧号：槽位测量批次带着帧号回来，比它旧的就说明节点已经被更新的帧挪过。
    private readonly ConcurrentDictionary<INodeComponent, long> _nodeFrameIds =
        new(ReferenceEqualityComparer.Instance);

    // 已挂载的插槽布局行为（按节点登记）：手势测得起点或拖拽帧带来的实测槽位，经同一条测量流水线写回。
    private readonly ConcurrentDictionary<INodeComponent, WorkflowSlotLayoutBehavior> _slotLayouts =
        new(ReferenceEqualityComparer.Instance);

    // 每个槽位锚点最近一次实测时的折叠缩放：异步测量落后于连续缩放时，连线帧按各端点自己的缩放换算，
    // 而不是把全部槽位都当成上一格缩放测得的。弱表避免已删除槽位留在表面上。
    private readonly ConditionalWeakTable<ISlotComponent, SlotAnchorScaleCell> _slotAnchorScales = new();

    private sealed class SlotAnchorScaleCell
    {
        public double Scale;
    }

    /// <summary>The surface instance epoch stamped on every frame and measurement batch.</summary>
    internal int Epoch => _epoch;

    // 当前折叠缩放：槽位实测写回时记下它，连线几何按「实测缩放 / 当前缩放」预测未重测端点。
    private double CurrentScale
    {
        get
        {
            var scale = Tree?.Layout?.Scale.Horizontal ?? 1d;
            return double.IsFinite(scale) && scale > 0d ? scale : 1d;
        }
    }

    // 记下槽位锚点所在的折叠缩放（测量/手势实测在同一当前缩放下完成）。弱表，槽位释放即回收。
    internal void RecordSlotAnchorScale(ISlotComponent? slot)
        => RecordSlotAnchorScale(slot, CurrentScale);

    private void RecordSlotAnchorScale(ISlotComponent? slot, double scale)
    {
        if (slot is null || !double.IsFinite(scale) || scale <= 0d)
        {
            return;
        }

        _slotAnchorScales.GetOrCreateValue(slot).Scale = scale;
    }

    // 缩放时把每个槽位锚点从各自最近实测缩放折叠到新缩放。这一步先改模型再成帧：
    // 后端帧与模型保持一致，晚到的 Blazor 连线模板重渲染读到的也是当前尺度，而不是旧的槽位锚点。
    private void PredictSlotAnchors(ITreeComponent tree, double previousScale, double nextScale)
    {
        if (!double.IsFinite(nextScale) || nextScale <= 0d || !double.IsFinite(previousScale) || previousScale <= 0d)
        {
            return;
        }

        foreach (var node in tree.Nodes.ToArray())
        {
            if (node?.Slots is not { } slots)
            {
                continue;
            }

            foreach (var slot in slots.ToArray())
            {
                if (slot is null)
                {
                    continue;
                }

                var anchor = slot.Anchor;
                if (!double.IsFinite(anchor.Horizontal) || !double.IsFinite(anchor.Vertical))
                {
                    continue;
                }

                var measured = SlotAnchorScaleOf(slot);
                var factor = (measured > 0d ? measured : previousScale) / nextScale;
                var predicted = new Anchor(anchor.Horizontal * factor, anchor.Vertical * factor, anchor.Layer);
                if (anchor.Horizontal != predicted.Horizontal || anchor.Vertical != predicted.Vertical)
                {
                    slot.Anchor = predicted;
                }

                RecordSlotAnchorScale(slot, nextScale);
            }
        }
    }

    private double SlotAnchorScaleOf(ISlotComponent slot)
        => _slotAnchorScales.TryGetValue(slot, out var cell) && double.IsFinite(cell.Scale) && cell.Scale > 0d
            ? cell.Scale
            : 0d;

    // Core 滚动器与视口宿主（读 Layout 每次现取，换树复用）。滚动/平移/越界扩展/居中全部经 SurfaceScrollerCore。
    private SurfaceScrollerCore? _scrollerCore;
    private RazorViewportRestoreHost? _restoreHost;

    // 宿主 ApplyOffset 在平移/滚轮/居中等调用者内部只改状态；调用者随后亲自构建并下发一帧。
    private bool _suppressHostApply;
    private bool _hasInitialized;

    // 上一次真正渲染出去的画布内容范围：范围变化才请求结构重渲染（更新连线层尺寸）。
    private double _renderedExtentWidth = -1d;
    private double _renderedExtentHeight = -1d;

    // 最近一次构建的帧（无头测试断言帧内容与边界无操作）。
    internal WorkflowSurfaceFrame? LastBuiltFrame { get; private set; }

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

    // 挂在输入路由上的画布滚动口：Core SurfaceScrollerCore 负责换算/夹取/越界，本类拥有它、宿主拿它去滚。
    private WorkflowSurfaceComposition? _surface;

    // 连线右键菜单：条目由宿主以 LinkMenu 传入，接线全在这里 —— 订输入面、弹出、挂起指针跟踪。
    private WorkflowInput? _input;
    private EventHandler<WfInput.PointerPressedEventArgs>? _menuPressed;
    private EventHandler<ILinkComponent>? _menuLinkRemoved;
    private int _menuLeft;
    private int _menuTop;

    // 悬停连线时焦点只收一次，直到悬停目标离开连线才复位。
    private ILinkComponent? _hoverFocusedLink;

    // 无头测试钩子：FocusAsync 只在悬停连线变化时发起。
    internal int HoverFocusRequestCount { get; private set; }

    // 浏览器指针事件不携带可用的 click 计数时，由表面合成双击计数（与其他适配器同契约）。
    private readonly WorkflowClickTracker _clickTracker = new();

    // 表面自带手势（平移/拖拽/连线）在 Core 输入路由上的指针捕获所有权：宿主已捕获时不抢。
    private readonly object _surfaceCaptureOwner = new();
    private bool _ownsInputCapture;

    // 渲染闸门：只有结构变化才重建内容子树。纯位置变化（拖拽的每帧 Anchor）由节点包装元素经
    // JS 重定位、连线视图订着端点自绘，表面不重建 —— 这是本家最大的服务端开销。
    // volatile：虚拟化 tick 在后台线程置位，渲染线程消费。
    private volatile bool _renderRequested = true;

    // 首帧之后 IsEnabled / ZoomEnabled 参数变化的重同步状态。
    private bool _firstRenderDone;
    private bool _enabledDirty;
    private bool _zoomSettingDirty;
    private bool _lastIsEnabled;
    private bool _lastZoomEnabled;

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
        // 收起菜单就是这次 Escape 取消的「当前步骤」，不再往下走预设（否则同一按还会清空组选）。
        if (e.Key == "Escape" && MenuLink is not null)
        {
            CloseLinkMenu();
            return;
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

    // 右键落在表面上：屏幕坐标只有 DOM 事件知道（先记下），再由 JS 一次返回画布局部坐标与 DOM 命中
    // 目标（节点/插槽 id 与图层），最后喂进输入路由 —— 认不到节点/插槽才回退共享的连线曲线命中；
    // 空白画布不给菜单，节点/插槽自己的输入订阅者照常收到这次右键按下。
    private async Task OnSurfaceContextMenu(MouseEventArgs e)
    {
        // 客户端坐标取整后写出去：整数字符串没有小数点，区域设置就碰不到它。
        _menuLeft = (int)Math.Round(e.ClientX);
        _menuTop = (int)Math.Round(e.ClientY);

        var modifiers = RazorInputMapper.ModifiersOf(e.CtrlKey, e.ShiftKey, e.AltKey, e.MetaKey);
        var hit = await ResolvePointerHitAsync(e.ClientX, e.ClientY);
        await RouteContextMenuAsync(e.ClientX, e.ClientY, hit, modifiers);
    }

    // 右键路由的共享落点：有 DOM 命中就用命中目标与局部坐标，否则退回 RoutePointerAsync。
    internal async Task RouteContextMenuAsync(
        double clientX, double clientY, PointerHitResult? hit, WfInput.InputModifiers modifiers)
    {
        if (hit is not null)
        {
            var target = ResolveComponentTarget(hit.TargetId, Tree);
            var clickCount = _clickTracker.Next(hit.LocalX, hit.LocalY, (int)WfInput.MouseButton.Right);
            await RoutePointerLocalAsync(SurfacePointerKind.Pressed, hit.LocalX, hit.LocalY,
                WfInput.MouseButton.Right, 0d, target, modifiers, hit.Layer, clickCount);
            return;
        }

        if (_input is null || await ToCanvasLocalAsync(clientX, clientY) is not { } local)
        {
            return;
        }

        var count = _clickTracker.Next(local[0], local[1], (int)WfInput.MouseButton.Right);
        await RoutePointerLocalAsync(SurfacePointerKind.Pressed, local[0], local[1],
            WfInput.MouseButton.Right, 0d, null, modifiers, 0, count);
    }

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
        _nodeFrameIds.TryRemove(node, out _);
        _slotLayouts.TryRemove(node, out _);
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
        // 拖拽中的节点位置与连线实时更新（Anchor/Size 变化）。缩放时表面已用后端帧同步盖上折叠后的
        // 节点几何与连线（applySurfaceFrame），这里若重渲染整棵树，会用往返回来的旧值重建节点/连线层，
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
        _scrollerCore ??= new SurfaceScrollerCore(new RazorSurfaceScrollHost(this));
        _restoreHost ??= new RazorViewportRestoreHost(this);

        var input = Tree is { } tree ? WorkflowInput.For(tree) : null;
        if (ReferenceEquals(input, _input)) return;

        if (_input is not null)
        {
            UnsubscribeMenuHub();
            // 菜单还开着就换树：先放开旧路由的挂起，别把它留在那儿。
            if (MenuLink is not null) MenuLink = null;
        }

        _input = input;
        if (input is null) return;

        // 画布滚动归适配器（见 RequestWheelScroll）：订阅方被拦下之后从这里滚，不必知道这家的滚动容器是 DOM。
        _surface ??= new WorkflowSurfaceComposition(
            _scrollerCore,
            new RazorSurfaceNavigator(this),
            new DelegateSurfaceMetricsSource(BuildSurfaceMetrics),
            _restoreHost);
        input.Scroller = _surface;
        input.Navigator = _surface;
        input.ScrollHost = _scrollerCore.Host;
        input.EnableEscapePreset();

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
        ReleaseSurfaceCapture(input, notifyExit: false);
        _hoverFocusedLink = null;
        if (ReferenceEquals(input.Scroller, _surface))
        {
            input.Scroller = null;
            input.Navigator = null;
            input.ScrollHost = null;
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
    /// reports into the canvas-local space the link curves are published in. The surface's own pointer events
    /// arrive through <see cref="OnPointerInput"/> with local coordinates already computed; this entry stays
    /// for hosts and link views that only hold viewport coordinates.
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
    /// <param name="layer">Source layer for the routed position; zero when the caller has no visual layer.</param>
    /// <remarks>
    /// While <see cref="WorkflowInput.IsSuspended"/> is set (a menu is open) the route keeps the pointer target,
    /// so moving onto the menu does not clear the one the menu acts on.
    /// </remarks>
    public async Task RoutePointerAsync(
        SurfacePointerKind kind, double clientX, double clientY,
        WfInput.MouseButton button = WfInput.MouseButton.None, double deltaY = 0, IWorkflowComponent? target = null,
        WfInput.InputModifiers modifiers = WfInput.InputModifiers.None, int layer = 0)
    {
        // 路由按树取用（Core 只保留一处）：本家不持有实例，换树自然换路由
        if (_input is null)
        {
            return;
        }

        if (await ToCanvasLocalAsync(clientX, clientY) is not { } local)
        {
            return;
        }

        await RoutePointerLocalAsync(kind, local[0], local[1], button, deltaY, target, modifiers, layer);
    }

    // 画布局部坐标的指针路由：目标先认节点/插槽（来自 packet 的 DOM 命中 id），认不到才回退共享连线曲线命中。
    private async Task RoutePointerLocalAsync(
        SurfacePointerKind kind, double x, double y,
        WfInput.MouseButton button = WfInput.MouseButton.None, double deltaY = 0, IWorkflowComponent? target = null,
        WfInput.InputModifiers modifiers = WfInput.InputModifiers.None, int layer = 0, int clickCount = 1)
    {
        if (_input is not { } input)
        {
            return;
        }

        target ??= input.Tree.HitTestVisibleLinks(x, y, input.HitRadius);

        // 租借、路由与归还都在翻译器里；这里在 Route 返回后只读路由维护的悬停连线。
        _ = kind switch
        {
            SurfacePointerKind.Entered => RazorInputMapper.Entered(
                input, x, y, layer, _surfaceRoot, target, modifiers),
            SurfacePointerKind.Exited => RazorInputMapper.Exited(
                input, x, y, layer, _surfaceRoot, target, modifiers),
            SurfacePointerKind.Pressed => RazorInputMapper.Pressed(
                input, x, y, layer, _surfaceRoot, target, button, clickCount, modifiers),
            SurfacePointerKind.Released => RazorInputMapper.Released(
                input, x, y, layer, _surfaceRoot, target, button, clickCount, modifiers),
            SurfacePointerKind.Wheel => RazorInputMapper.Wheel(
                input, x, y, layer, _surfaceRoot, target, 0d, deltaY, modifiers),
            _ => RazorInputMapper.Moved(
                input, x, y, layer, _surfaceRoot, target, modifiers),
        };

        await FocusHoveredLinkAsync(input);
    }

    /// <summary>
    /// Routes one typed browser pointer packet (move, release, entered/exited hover lifecycle, capture
    /// gained/lost) into <see cref="WorkflowInput"/>. Local coordinates, target id, layer, button and
    /// modifiers come from the packet, so a move needs no <c>toCanvasLocal</c> interop call.
    /// </summary>
    /// <param name="packet">The pointer packet built by JavaScript.</param>
    [JSInvokable]
    public async Task OnPointerInput(PointerInputPacket? packet)
    {
        if (packet is null || packet.FromMinimap || Tree is not { } tree || _input is not { } input)
        {
            return;
        }

        if (packet.Epoch != 0 && packet.Epoch != _epoch)
        {
            return;
        }

        switch (packet.Kind)
        {
            case SurfacePointerKind.CaptureGained:
                AcquireSurfaceCapture(input);
                return;
            case SurfacePointerKind.CaptureLost:
                ReleaseSurfaceCapture(input, notifyExit: true);
                await FocusHoveredLinkAsync(input);
                return;
        }

        var target = ResolveComponentTarget(packet.TargetId, tree);
        if (target is null && packet.Kind == SurfacePointerKind.Exited)
        {
            // 离开表面/目标时没有 DOM 命中 id：退出路由交给输入路由当前跟踪的目标（可能是连线）。
            target = input.PointerTarget;
        }
        else if (target is null && packet.Kind != SurfacePointerKind.Exited)
        {
            target = tree.HitTestVisibleLinks(packet.LocalX, packet.LocalY, input.HitRadius);
        }

        if (packet.Kind == SurfacePointerKind.Released)
        {
            // 松手先放开表面自己的捕获，Release 才能按真实目标与按键路由，而不是被捕获吞成树级。
            ReleaseSurfaceCapture(input, notifyExit: false);
        }

        var modifiers = (WfInput.InputModifiers)packet.Modifiers;
        var layer = packet.Layer;
        var x = packet.LocalX;
        var y = packet.LocalY;
        _ = packet.Kind switch
        {
            SurfacePointerKind.Entered => RazorInputMapper.Entered(
                input, x, y, layer, _surfaceRoot, target, modifiers),
            SurfacePointerKind.Exited => RazorInputMapper.Exited(
                input, x, y, layer, _surfaceRoot, target, modifiers),
            SurfacePointerKind.Pressed => RazorInputMapper.Pressed(
                input, x, y, layer, _surfaceRoot, target, packet.Button, Math.Max(1, packet.ClickCount), packet.Modifiers),
            SurfacePointerKind.Released => RazorInputMapper.Released(
                input, x, y, layer, _surfaceRoot, target, packet.Button, Math.Max(1, packet.ClickCount), packet.Modifiers),
            SurfacePointerKind.Wheel => RazorInputMapper.Wheel(
                input, x, y, layer, _surfaceRoot, target, 0d, 0d, modifiers),
            _ => RazorInputMapper.Moved(
                input, x, y, layer, _surfaceRoot, target, modifiers),
        };

        await FocusHoveredLinkAsync(input);
    }

    // 悬停到连线上就把焦点收到表面根：Delete 才有路由，而「悬停（不点）就能删」是契约。
    // preventScroll 是多少次焦点都不让画布滚一段；只在悬停连线改变时收一次。
    private async Task FocusHoveredLinkAsync(WorkflowInput input)
    {
        if (ReferenceEquals(input.HoveredLink, _hoverFocusedLink))
        {
            return;
        }

        _hoverFocusedLink = input.HoveredLink;
        if (input.HoveredLink is null)
        {
            return;
        }

        HoverFocusRequestCount++;
        try
        {
            await _surfaceRoot.FocusAsync(preventScroll: true);
        }
        catch
        {
            // 极端情况下表面根尚未渲染出来：焦点留待下一次悬停变化。
        }
    }

    // 表面手势在浏览器里拿到指针捕获时，输入路由若空闲就一并捕获（宿主已有捕获时不抢）；丢失时释放。
    private void AcquireSurfaceCapture(WorkflowInput input)
    {
        if (_ownsInputCapture || input.IsPointerCaptured)
        {
            return;
        }

        try
        {
            input.CapturePointer(_surfaceCaptureOwner);
            _ownsInputCapture = true;
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void ReleaseSurfaceCapture(WorkflowInput input, bool notifyExit)
    {
        if (_ownsInputCapture)
        {
            input.ReleasePointerCapture(_surfaceCaptureOwner);
            _ownsInputCapture = false;
        }

        if (notifyExit && input.PointerTarget is { } previous)
        {
            RazorInputMapper.Exited(
                input, 0d, 0d, 0, _surfaceRoot, previous, WfInput.InputModifiers.None);
        }

        if (notifyExit)
        {
            _hoverFocusedLink = null;
        }
    }

    // 槽位连线松手时由插槽行为先放开表面捕获，再走通用 Release 路由。
    internal void ReleasePointerCaptureForGesture()
    {
        if (_input is { } input)
        {
            ReleaseSurfaceCapture(input, notifyExit: false);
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
           && RoutePress(tree, ResolveComponentTarget(targetId, tree), localX, localY, button, modifiers,
               _clickTracker.Next(localX, localY, button));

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
        => Tree is { } tree && IsWheelPrevented(tree, localX, localY, deltaY, modifiers, targetId);

    // 一笔滚轮的否决裁决：归还发生在 Route 的 finally，句柄的否决位到下一次同种租借才清 —— 这里读到的就是这次裁决。
    private static bool IsWheelPrevented(ITreeComponent tree, double localX, double localY, double deltaY, int modifiers, string? targetId)
    {
        var input = WorkflowInput.For(tree);
        var target = ResolveComponentTarget(targetId, tree)
                     ?? tree.HitTestVisibleLinks(localX, localY, input.HitRadius);
        var handle = RazorInputMapper.Wheel(
            input, localX, localY, 0, null, target, 0d, deltaY, modifiers);
        return handle.PreventDefault;
    }

    /// <summary>
    /// Answers the plain wheel the JavaScript has already suppressed: routes it through
    /// <see cref="WorkflowInput"/> and, when no subscriber refused this notch, applies the surface's default
    /// scroll through <see cref="SurfaceScrollerCore"/> — both axes — and returns the resulting frame so
    /// JS applies it in the same trip. The page's scroll container must never scroll the workflow surface,
    /// so the adapter owns the wheel outright — this is the one place the default scroll happens.
    /// </summary>
    /// <param name="localX">Canvas-local x of the pointer.</param>
    /// <param name="localY">Canvas-local y of the pointer.</param>
    /// <param name="deltaX">Horizontal wheel movement, positive towards the right, in pixels.</param>
    /// <param name="deltaY">Vertical wheel movement in the adapter's shared sign convention (up is positive), in pixels.</param>
    /// <param name="modifiers">The Core modifier bitmask.</param>
    /// <param name="targetId">The node or slot id under the pointer, or <see langword="null"/>.</param>
    /// <returns>
    /// A result carrying whether a subscriber refused the notch and, when not refused, the frame the
    /// default scroll produced so JS can apply it in the same trip.
    /// </returns>
    [JSInvokable]
    public WorkflowWheelScrollResult RequestWheelScroll(double localX, double localY, double deltaX, double deltaY, int modifiers, string? targetId)
    {
        if (Tree is not { } tree)
        {
            return new WorkflowWheelScrollResult { Prevented = false, Frame = null };
        }

        var input = WorkflowInput.For(tree);
        var target = ResolveComponentTarget(targetId, tree)
                     ?? tree.HitTestVisibleLinks(localX, localY, input.HitRadius);
        var handle = RazorInputMapper.Wheel(
            input, localX, localY, 0, null, target, deltaX, deltaY, modifiers);

        if (handle.PreventDefault)
        {
            return new WorkflowWheelScrollResult { Prevented = true, Frame = null };
        }

        // 没被拦下：平台的滚动已经由 JS 同步 preventDefault 掉了，默认滚只有这里能补（经 Core 滚动器，
        // 结果帧随返回值交回 JS 当场应用，少一跳 C#→JS 调用）。零增量那一轴由 ScrollBy 自己保证不动。
        return ApplyDefaultWheelScroll(deltaX, deltaY);
    }

    // 这一笔按下建一次句柄：订阅者在树上置 PreventDefault，本家的手势（平移/拖拽/连线/缩放）就不执行 ——
    // 与六家原生适配器读句柄同一契约，只是这里裁决要跨一次 JS↔.NET 往返。
    private static bool RoutePress(
        ITreeComponent tree, IWorkflowComponent? target, double x, double y,
        int button, int modifiers, int clickCount)
    {
        var input = WorkflowInput.For(tree);
        target ??= tree.HitTestVisibleLinks(x, y, input.HitRadius);
        var handle = RazorInputMapper.Pressed(input, x, y, 0, null, target, button, clickCount, modifiers);
        // 句柄在租借时清零、归还时不清，所以 Route 返回后读到的正是这一笔的裁决。
        return handle.PreventDefault;
    }

    // 落在节点/插槽上的按下由组件自己路由 —— Blazor 没有隧道相，表面的起手（JS mousedown）比组件晚，
    // 句柄只能由组件这一侧取。返回订阅者是否否决了这一笔。
    internal static bool RouteComponentPress(
        ITreeComponent tree, IWorkflowComponent target, double x, double y, int button, int modifiers,
        int clickCount = 1)
        => RoutePress(tree, target, x, y, button, modifiers, clickCount);

    // 槽位连线松手时由 JS 手势直接路由 Released：目标由 C# 解析（不是 Blazor 根的悬停目标），
    // 与七家适配器一样只路由一次；连接是否成立仍由 ReceiveConnection/Connecting 裁决。
    internal static WorkflowEventHandle RouteComponentRelease(
        ITreeComponent tree, IWorkflowComponent? target, double x, double y, int modifiers)
    {
        var input = WorkflowInput.For(tree);
        return RazorInputMapper.Released(
            input, x, y, 0, null, target, WfInput.MouseButton.Left, 1, (WfInput.InputModifiers)modifiers);
    }

    // JS 回传的 data-veloxdev-node-id / -slot-id 换回组件；认不到（空白、连线、已换树）返回 null。
    internal static IWorkflowComponent? ResolveComponentTarget(string? id, ITreeComponent? tree)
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

    // 右键路径的一次 JS 命中查询：同时带回 canvas-local 坐标与 DOM 节点/插槽 id、图层。
    private async Task<PointerHitResult?> ResolvePointerHitAsync(double clientX, double clientY)
    {
        if (_module is null || string.IsNullOrWhiteSpace(ScrollViewerId))
        {
            return null;
        }

        try
        {
            return await _module.InvokeAsync<PointerHitResult?>("resolvePointerHit", ScrollViewerId, clientX, clientY);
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

    private double ContentWidth => ComputeContentExtent().Width;
    private double ContentHeight => ComputeContentExtent().Height;

    /// <summary>
    /// Solid canvas background plus the grid CSS variables. The grid itself is a separate
    /// JS-positioned layer (see Scripts/veloxdev.workflow.ts), so the canvas carries no grid gradients and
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

        if (_firstRenderDone)
        {
            if (IsEnabled != _lastIsEnabled) _enabledDirty = true;
            if (ZoomEnabled != _lastZoomEnabled) _zoomSettingDirty = true;
        }

        _lastIsEnabled = IsEnabled;
        _lastZoomEnabled = ZoomEnabled;

        if (!ReferenceEquals(_subscribedTreeModel, Tree))
        {
            _canvasSizeDirty = true;
        }

        SyncTreeSubscriptions();
        WireLinkMenu();

        // 换树才捕获恢复目标；必须在任何视口写回之前完成。首次帧会直接落在该位置。
        _restore.Capture(Tree);
        if (_restore.HasPendingRestore)
        {
            _restore.Schedule(_restoreHost ??= new RazorViewportRestoreHost(this));
        }

        if (Tree is not null)
        {
            var extent = ComputeContentExtent();
            _renderedExtentWidth = extent.Width;
            _renderedExtentHeight = extent.Height;
            _viewport = BuildViewport();
        }
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);

        if (firstRender)
        {
            _firstRenderDone = true;
            _lastIsEnabled = IsEnabled;
            _lastZoomEnabled = ZoomEnabled;
            if (IsEnabled)
            {
                await InitializeSurfaceAsync(rethrowOnFailure: true);
            }
            else
            {
                // 表面未启用：子孙若各自启用则回退到自己的导入（与共享前一致）。
                _sharedModule.SetUnavailable();
            }

            return;
        }

        if (_enabledDirty)
        {
            _enabledDirty = false;
            if (IsEnabled && !_hasInitialized)
            {
                await InitializeSurfaceAsync();
            }
            else if (!IsEnabled && _hasInitialized)
            {
                await TeardownSurfaceAsync();
            }
        }

        if (_zoomSettingDirty)
        {
            _zoomSettingDirty = false;
            await SyncWheelZoomAsync();
        }

        if (_restore.HasPendingRestore && IsEnabled && _hasInitialized && _module is not null)
        {
            // 表面已激活后才换进来的树：由 Core 恢复视图，经宿主换成同一条帧路。
            _restore.Schedule(_restoreHost ??= new RazorViewportRestoreHost(this));
        }
    }

    // 表面激活：导入模块（复用已有引用）、读真实视口、按恢复目标构建首帧并绑定输入/滚轮监听。
    private async Task InitializeSurfaceAsync(bool rethrowOnFailure = false)
    {
        try
        {
            _module ??= await JS.InvokeAsync<IJSObjectReference>("import", "./_content/VeloxDev.Razor/veloxdev.workflow.js");
            _dotNetRef ??= DotNetObjectReference.Create(this);

            // 先问真实视口尺寸，首帧的内容范围/宿主尺寸就按真实视口算，不必先画一帧默认尺寸再改。
            var dimensions = await _module.InvokeAsync<Dictionary<string, double>>("getViewportSize", _scroller);
            if (dimensions is not null
                && dimensions.TryGetValue("w", out var measuredW)
                && dimensions.TryGetValue("h", out var measuredH))
            {
                _viewportW = Math.Max(1d, measuredW);
                _viewportH = Math.Max(1d, measuredH);
            }

            // 恢复目标随首帧一起应用（JS 端按真实滚动范围夹取并回报真实视口/滚动），不先画原点。
            var initialScrollX = 0d;
            var initialScrollY = 0d;
            if (_restore.TryGetPendingOffset(out var pendingX, out var pendingY))
            {
                initialScrollX = WorkflowSurfaceMath.ClampValue(pendingX, 0d, HorizontalMaximum);
                initialScrollY = WorkflowSurfaceMath.ClampValue(pendingY, 0d, VerticalMaximum);
            }

            _scrollLeft = initialScrollX;
            _scrollTop = initialScrollY;
            var initialGeometry = BuildContentGeometry(CurrentScale);
            var initialFrame = BuildFrame(
                scrollX: initialScrollX, scrollY: initialScrollY,
                nodes: initialGeometry.Nodes, links: initialGeometry.Links);
            foreach (var node in initialGeometry.NodeSnapshot)
            {
                if (node is not null) _nodeFrameIds[node] = initialFrame.FrameId;
            }
            UpdateViewportMetrics(initialScrollX, initialScrollY, _viewportW, _viewportH);

            _handle = await _module.InvokeAsync<IJSObjectReference>("initSurface",
                _scroller, _canvasHost, _dotNetRef, _epoch, RulerReserve, initialFrame);
            _hasInitialized = true;
            // 子孙行为的模块等待在表面首帧登记之后才放行：它们初始化时 JS 端的表面状态与首帧已经就位。
            _sharedModule.SetModule(_module);

            // 首帧视口尺寸来自 getViewportSize 预读；若 initSurface 的首次报告给出了不同尺寸，补发一帧。
            if (Math.Abs(initialFrame.ViewportWidth - _viewportW) > 0.5d
                || Math.Abs(initialFrame.ViewportHeight - _viewportH) > 0.5d)
            {
                var initialExtent = ComputeContentExtent();
                var refreshedGeometry = BuildContentGeometry(CurrentScale);
                var refreshed = BuildFrame(
                    scrollX: _scrollLeft, scrollY: _scrollTop,
                    contentWidth: initialExtent.Width, contentHeight: initialExtent.Height,
                    nodes: refreshedGeometry.Nodes, links: refreshedGeometry.Links);
                foreach (var node in refreshedGeometry.NodeSnapshot)
                {
                    if (node is not null) _nodeFrameIds[node] = refreshed.FrameId;
                }
                UpdateViewportMetrics(_scrollLeft, _scrollTop, _viewportW, _viewportH);
                await ApplyFrameAsync(refreshed);
                RequestRenderIfExtentChanged(initialExtent.Width, initialExtent.Height);
            }

            await SyncWheelZoomAsync();

            // 普通滚轮整笔归适配器：JS 在滚轮事件里**同步** preventDefault（平台的滚动容器一次都不许滚画布），
            // 再把这一笔交给 RequestWheelScroll 定夺 —— 被拦下时直接作废；没被拦下时返回默认滚动帧当场应用。
            if (_scrollHandle is null)
            {
                _scrollHandle = await _module.InvokeAsync<IJSObjectReference>("initWheelScroll", _scroller, _dotNetRef);
            }

            // initSurface 已 await 完首次视口报告；恢复目标若与首帧一致则 Core 这里不再写 DOM。
            _restore.Schedule(_restoreHost ??= new RazorViewportRestoreHost(this));
        }
        catch
        {
            // 导入失败时不留下永远等模块的子孙。
            _sharedModule.SetUnavailable();
            if (rethrowOnFailure)
            {
                throw;
            }
        }
    }

    // 表面停用：拆表面级监听与滚动/缩放句柄；共享模块保留给重新启用，由 DisposeAsync 统一释放。
    private async Task TeardownSurfaceAsync()
    {
        await DisposeHandleAsync(_handle);
        _handle = null;
        await DisposeHandleAsync(_wheelHandle);
        _wheelHandle = null;
        await DisposeHandleAsync(_scrollHandle);
        _scrollHandle = null;
        _hasInitialized = false;
        if (_input is { } input)
        {
            ReleaseSurfaceCapture(input, notifyExit: false);
        }
        _hoverFocusedLink = null;
    }

    private async Task SyncWheelZoomAsync()
    {
        if (!_hasInitialized || _module is null)
        {
            return;
        }

        if (ZoomEnabled && _wheelHandle is null)
        {
            _wheelHandle = await _module.InvokeAsync<IJSObjectReference>("initWheelZoom", _scroller, _dotNetRef);
        }
        else if (!ZoomEnabled && _wheelHandle is not null)
        {
            await DisposeHandleAsync(_wheelHandle);
            _wheelHandle = null;
        }
    }

    private static async Task DisposeHandleAsync(IJSObjectReference? handle)
    {
        if (handle is null)
        {
            return;
        }

        try
        {
            await handle.InvokeVoidAsync("dispose");
        }
        catch
        {
        }

        try
        {
            await handle.DisposeAsync();
        }
        catch
        {
        }
    }

    /// <summary>
    /// JS wheel callback. The argument is the signed wheel delta-y accumulated by the coalescing
    /// wheel handler: a human fast-flick sends several wheel events inside one SignalR round-trip, so
    /// the JS sums their deltas and we apply the NET count of notches here as compounding 1.1× steps
    /// in a SINGLE call. Both zoom modes commit one typed <see cref="WorkflowSurfaceFrame"/> covering
    /// translate, host extent, scroll, collapsed node geometry and final link paths. A notch that leaves
    /// the scale at its clamp bound is a no-op and sends no frame. Positive delta = zoom in.
    /// </summary>
    /// <param name="wheelDelta">Net wheel delta; positive means zoom in.</param>
    /// <param name="scrollX">Live DOM horizontal scroll (physical coordinates, includes the ruler reserve).</param>
    /// <param name="scrollY">Live DOM vertical scroll (physical coordinates, includes the ruler reserve).</param>
    /// <param name="viewportW">Live viewport width.</param>
    /// <param name="viewportH">Live viewport height.</param>
    /// <param name="reachW">Content extent the DOM host currently exposes, or zero when unknown.</param>
    /// <param name="reachH">Content extent the DOM host currently exposes, or zero when unknown.</param>
    [JSInvokable]
    public Task OnWheelZoom(int wheelDelta, double scrollX, double scrollY, double viewportW, double viewportH, double reachW, double reachH)
        => ZoomCoreAsync(wheelDelta, scrollX, scrollY, viewportW, viewportH, reachW, reachH);

    /// <summary>
    /// Answers one coalesced Ctrl+wheel burst in a single round trip: routes the wheel through
    /// <see cref="WorkflowInput"/> for the subscribers' verdict and, when nobody refused it, applies the
    /// accumulated zoom notches at the pointer's canvas-local position.
    /// </summary>
    /// <param name="wheelDelta">Accumulated wheel movement in the adapter's shared sign convention (up, zoom-in, is positive).</param>
    /// <param name="localX">Canvas-local x of the pointer when the burst started.</param>
    /// <param name="localY">Canvas-local y of the pointer when the burst started.</param>
    /// <param name="modifiers">The Core modifier bitmask.</param>
    /// <param name="targetId">The node or slot id under the pointer, or <see langword="null"/>.</param>
    /// <param name="scrollX">Current physical horizontal scroll of the scroll container.</param>
    /// <param name="scrollY">Current physical vertical scroll of the scroll container.</param>
    /// <param name="viewportW">Visible viewport width.</param>
    /// <param name="viewportH">Visible viewport height.</param>
    /// <param name="reachW">Host content width available to zoom.</param>
    /// <param name="reachH">Host content height available to zoom.</param>
    [JSInvokable]
    public async Task OnWheelZoomRequest(
        int wheelDelta, double localX, double localY, int modifiers, string? targetId,
        double scrollX, double scrollY, double viewportW, double viewportH, double reachW, double reachH)
    {
        if (Tree is not { } tree || wheelDelta == 0)
        {
            return;
        }

        // 每笔请求只裁决一次，对应订阅方的一次 PreventDefault 否决。
        if (IsWheelPrevented(tree, localX, localY, wheelDelta > 0 ? 120d : -120d, modifiers, targetId))
        {
            return;
        }

        await ZoomCoreAsync(wheelDelta, scrollX, scrollY, viewportW, viewportH, reachW, reachH);
    }

    private async Task ZoomCoreAsync(int wheelDelta, double scrollX, double scrollY, double viewportW, double viewportH, double reachW, double reachH)
    {
        if (Tree is null || wheelDelta == 0)
        {
            return;
        }

        var layout = Tree.Layout;
        var viewportWidth = Math.Max(1d, double.IsFinite(viewportW) ? viewportW : 1d);
        var viewportHeight = Math.Max(1d, double.IsFinite(viewportH) ? viewportH : 1d);
        _viewportW = viewportWidth;
        _viewportH = viewportHeight;

        var previousScale = layout.Scale.Horizontal;
        var notches = Math.Abs(wheelDelta) / 120d;
        var count = (int)Math.Max(1, Math.Round(notches));
        var nextScale = WorkflowSurfaceMath.NextZoomScale(previousScale, wheelDelta, count);

        // 到达 0.1/10 边界：Scale 不再变化 —— 这一格不写模型、不发帧。
        if (Math.Abs(nextScale - previousScale) <= 1e-12d)
        {
            return;
        }

        // 物理滚动（含固定标尺预留）与 Core 的无预留枢轴公式之间只差这个预留。
        var currentScrollX = Math.Max(0d, double.IsFinite(scrollX) ? scrollX : 0d);
        var currentScrollY = Math.Max(0d, double.IsFinite(scrollY) ? scrollY : 0d);

        double contentExtentW;
        double contentExtentH;
        double targetScrollX;
        double targetScrollY;

        // 一次缩放事务：激活期间逐节点几何写入者（包装元素 SyncPosition、尺寸重渲染）让位，下面的
        // applySurfaceFrame 是这一手势唯一的 DOM 几何权威。
        using (WorkflowGeometryScope.Zoom())
        {
            if (layout.ZoomCenter == ZoomCenter.ViewportCenter)
            {
                // 连发只捕获一次视口中心下方的世界点；scrollX/Y 是 JS 在连发开始时读的实时 DOM 滚动。
                var (wx, wy) = WorkflowSurfaceMath.WorldAtViewportCenter(
                    currentScrollX - RulerReserve, currentScrollY - RulerReserve,
                    viewportWidth, viewportHeight, layout);
                layout.CollapsePivot = new Anchor(wx, wy, 0);
                layout.Scale = new Scale(nextScale, nextScale);
                WorkflowSurfaceMath.EnsureNegativeCover(Tree);

                contentExtentW = ContentExtentWidthForZoom(reachW);
                contentExtentH = ContentExtentHeightForZoom(reachH);
                var maxX = HorizontalMaximumFor(contentExtentW);
                var maxY = VerticalMaximumFor(contentExtentH);

                var (baseX, baseY) = WorkflowSurfaceMath.PivotCenterScroll(wx, wy, layout, viewportWidth, viewportHeight);
                var desiredX = RulerReserve + baseX;
                var desiredY = RulerReserve + baseY;
                var clampedX = WorkflowSurfaceMath.ClampScrollOffset(desiredX, maxX, layout, horizontal: true);
                var clampedY = WorkflowSurfaceMath.ClampScrollOffset(desiredY, maxY, layout, horizontal: false);

                if (Math.Abs(clampedX - desiredX) > double.Epsilon || Math.Abs(clampedY - desiredY) > double.Epsilon)
                {
                    // 越界夹取改写了 Negative/PositiveOffset 或 ActualSize：按新布局和新范围重推枢轴目标。
                    contentExtentW = ContentExtentWidthForZoom(reachW);
                    contentExtentH = ContentExtentHeightForZoom(reachH);
                    maxX = HorizontalMaximumFor(contentExtentW);
                    maxY = HorizontalMaximumFor(contentExtentH);
                    (baseX, baseY) = WorkflowSurfaceMath.PivotCenterScroll(wx, wy, layout, viewportWidth, viewportHeight);
                    desiredX = RulerReserve + baseX;
                    desiredY = RulerReserve + baseY;
                }

                targetScrollX = WorkflowSurfaceMath.ClampValue(desiredX, 0d, maxX);
                targetScrollY = WorkflowSurfaceMath.ClampValue(desiredY, 0d, maxY);
            }
            else
            {
                // 世界原点缩放：同样把折叠后的节点/连线、新的宿主范围与平移一次成帧推给 DOM，不再等异步重渲染。
                layout.Scale = new Scale(nextScale, nextScale);
                WorkflowSurfaceMath.EnsureNegativeCover(Tree);

                contentExtentW = ContentExtentWidthForZoom(reachW);
                contentExtentH = ContentExtentHeightForZoom(reachH);
                var maxX = HorizontalMaximumFor(contentExtentW);
                var maxY = HorizontalMaximumFor(contentExtentH);
                targetScrollX = WorkflowSurfaceMath.ClampValue(currentScrollX, 0d, maxX);
                targetScrollY = WorkflowSurfaceMath.ClampValue(currentScrollY, 0d, maxY);
            }

            // 槽位尚未重测：模型先按各自实测缩放预测到新缩放，节点、连线与 Blazor 重渲染因此同帧同尺度。
            PredictSlotAnchors(Tree, previousScale, nextScale);

            _scrollLeft = targetScrollX;
            _scrollTop = targetScrollY;

            // 槽位锚点已折叠到 nextScale；仍带逐槽位缩放口径，供未参与预测的占位槽位回退。
            var (nodeSnapshot, nodes, links) = BuildContentGeometry(nextScale);

            var frame = BuildFrame(
                scrollX: targetScrollX, scrollY: targetScrollY,
                contentWidth: contentExtentW, contentHeight: contentExtentH,
                nodes: nodes, links: links);
            foreach (var node in nodeSnapshot)
            {
                if (node is not null) _nodeFrameIds[node] = frame.FrameId;
            }
            UpdateViewportMetrics(targetScrollX, targetScrollY, viewportWidth, viewportHeight);

            await ApplyFrameAsync(frame);
        }

        RequestRenderIfExtentChanged(contentExtentW, contentExtentH);
    }

    // 全量节点 + 连线几何：初始帧与缩放帧共用，让 JS 从首帧起就持有可预测的节点与连线控制点。
    private (
        INodeComponent?[] NodeSnapshot,
        IReadOnlyList<WorkflowNodeGeometry> Nodes,
        IReadOnlyList<WorkflowLinkGeometry> Links) BuildContentGeometry(double currentScale)
    {
        if (Tree is not { } tree)
        {
            return (Array.Empty<INodeComponent?>(), Array.Empty<WorkflowNodeGeometry>(), Array.Empty<WorkflowLinkGeometry>());
        }

        var nodeSnapshot = tree.Nodes.ToArray();
        var nodes = WorkflowSurfaceFrameBuilder.BuildNodes(
            nodeSnapshot, WorkflowRuntimeIds.Get, DesignWidthOf);
        var allLinks = new List<ILinkComponent>();
        foreach (var link in tree.Links)
        {
            if (link is not null) allLinks.Add(link);
        }
        if (tree.VirtualLink is { } virtualLink) allLinks.Add(virtualLink);
        var links = WorkflowSurfaceFrameBuilder.BuildLinks(
            allLinks, WorkflowRuntimeIds.Get,
            scaleFactor: 1d,
            slotScaleSelector: SlotAnchorScaleOf,
            currentScale: currentScale);
        return (nodeSnapshot, nodes, links);
    }

    // ── Frame construction ────────────────────────────────────────────────

    /// <summary>
    /// Builds one frame from the model. Scroll targets are optional (a partial frame leaves the viewport
    /// alone); nodes and links are optional lists that become the frame's geometry payload.
    /// </summary>
    private WorkflowSurfaceFrame BuildFrame(
        double? scrollX = null,
        double? scrollY = null,
        double? contentWidth = null,
        double? contentHeight = null,
        IReadOnlyList<WorkflowNodeGeometry>? nodes = null,
        IReadOnlyList<WorkflowLinkGeometry>? links = null,
        WorkflowNodeDragFrame? drag = null)
    {
        double width;
        double height;
        if (contentWidth is { } cw && contentHeight is { } ch)
        {
            width = cw;
            height = ch;
        }
        else
        {
            var extent = ComputeContentExtent();
            width = contentWidth ?? extent.Width;
            height = contentHeight ?? extent.Height;
        }

        _frameId++;
        var frame = WorkflowSurfaceFrameBuilder.BuildFrame(
            Tree, _viewportW, _viewportH, RulerReserve, width, height, scrollX, scrollY,
            _frameId, _epoch, nodes, links, drag);
        LastBuiltFrame = frame;
        return frame;
    }

    // 无头测试钩子：返回 C# 首帧（含待恢复视口目标），让测试能断言首帧不落在原点。
    internal WorkflowSurfaceFrame BuildInitialFrameForTest(double viewportWidth, double viewportHeight)
    {
        _viewportW = Math.Max(1d, viewportWidth);
        _viewportH = Math.Max(1d, viewportHeight);
        var scrollX = 0d;
        var scrollY = 0d;
        if (_restore.TryGetPendingOffset(out var pendingX, out var pendingY))
        {
            scrollX = WorkflowSurfaceMath.ClampValue(pendingX, 0d, HorizontalMaximum);
            scrollY = WorkflowSurfaceMath.ClampValue(pendingY, 0d, VerticalMaximum);
        }

        _scrollLeft = scrollX;
        _scrollTop = scrollY;
        return BuildFrame(scrollX: scrollX, scrollY: scrollY);
    }

    private Task ApplyFrameAsync(WorkflowSurfaceFrame frame)
    {
        var module = _module;
        var id = ScrollViewerId;
        if (module is null || string.IsNullOrWhiteSpace(id))
        {
            return Task.CompletedTask;
        }

        return module.InvokeVoidAsync("applySurfaceFrame", id, frame).AsTask();
    }

    // 宿主（Core 滚动器/恢复）改了目标偏移后：更新记账并下发一帧。调用者自己设了 _suppressHostApply 时由调用者负责。
    private void OnHostOffsetApplied()
    {
        if (_suppressHostApply)
        {
            return;
        }

        var extent = ComputeContentExtent();
        var frame = BuildFrame(
            scrollX: _scrollLeft, scrollY: _scrollTop,
            contentWidth: extent.Width, contentHeight: extent.Height);
        UpdateViewportMetrics(_scrollLeft, _scrollTop, _viewportW, _viewportH);
        RequestRenderIfExtentChanged(extent.Width, extent.Height);
        _ = ApplyFrameAsync(frame);
    }

    private void ApplyHostScroll(Action action)
    {
        var previous = _suppressHostApply;
        _suppressHostApply = true;
        try
        {
            action();
        }
        finally
        {
            _suppressHostApply = previous;
        }
    }

    private void RequestRenderIfExtentChanged(double contentWidth, double contentHeight)
    {
        if (Math.Abs(contentWidth - _renderedExtentWidth) > 0.5d
            || Math.Abs(contentHeight - _renderedExtentHeight) > 0.5d)
        {
            _renderedExtentWidth = contentWidth;
            _renderedExtentHeight = contentHeight;
            RequestRender();
        }
    }

    // ── Design widths & frame pushes ───────────────────────────────────────

    internal void RegisterDesignWidth(INodeComponent? node, double designWidth)
    {
        if (node is null)
        {
            return;
        }

        if (double.IsFinite(designWidth) && designWidth > 0d)
        {
            _designWidths[node] = designWidth;
        }
        else
        {
            _designWidths.TryRemove(node, out _);
        }
    }

    internal void UnregisterDesignWidth(INodeComponent? node)
    {
        if (node is not null)
        {
            _designWidths.TryRemove(node, out _);
        }
    }

    private double DesignWidthOf(INodeComponent node)
        => _designWidths.TryGetValue(node, out var width) ? width : 0d;

    // 拖拽中/拖拽结束的帧：被拖节点自身的权威折叠几何 + 与它相连的连线（measuredSlots 覆盖实测端点），
    // 并带手势元数据（会话号、接受与否、是否仍在拖）供 JS 校正或回滚本地乐观位置。
    internal WorkflowSurfaceFrame? BuildNodeDragFrame(
        INodeComponent? node,
        IReadOnlyDictionary<ISlotComponent, (double X, double Y)>? overrides = null,
        WorkflowNodeDragFrame? drag = null)
        => BuildNodeLinkFrame(node, overrides, includeNode: true, drag);

    internal WorkflowSurfaceFrame? BuildNodeLinkFrame(
        INodeComponent? node,
        IReadOnlyDictionary<ISlotComponent, (double X, double Y)>? overrides,
        bool includeNode,
        WorkflowNodeDragFrame? drag = null)
    {
        if (node is null)
        {
            return null;
        }

        List<WorkflowNodeGeometry>? nodes = null;
        if (includeNode
            && WorkflowSurfaceFrameBuilder.BuildNode(node, WorkflowRuntimeIds.Get(node), DesignWidthOf(node)) is { } geometry)
        {
            nodes = [geometry];
        }

        var touched = new List<ILinkComponent>();
        if (node.Parent?.Links is { } links)
        {
            foreach (var link in links)
            {
                if (link is null) continue;
                if (ReferenceEquals(link.Sender?.Parent, node) || ReferenceEquals(link.Receiver?.Parent, node))
                {
                    touched.Add(link);
                }
            }
        }

        var linkGeometry = WorkflowSurfaceFrameBuilder.BuildLinks(
            touched, WorkflowRuntimeIds.Get,
            slotOverrides: overrides,
            slotScaleSelector: SlotAnchorScaleOf,
            currentScale: CurrentScale);
        var frame = BuildFrame(nodes: nodes, links: linkGeometry, drag: drag);
        if (includeNode)
        {
            _nodeFrameIds[node] = frame.FrameId;
        }

        return frame;
    }

    // 插槽测量后只重算与某个节点相连的连线（不改节点几何）：走同一条帧路。
    internal void PushLinkGeometryForNode(INodeComponent? node)
    {
        var frame = BuildNodeLinkFrame(node, null, includeNode: false);
        if (frame?.Links is { Count: > 0 })
        {
            _ = ApplyFrameAsync(frame);
        }
    }

    // 构造只含一条连线几何的帧；连接手势直接把它作为返回值交给 JS，不再反向调用一次 applySurfaceFrame。
    internal WorkflowSurfaceFrame? BuildLinkFrame(ILinkComponent? link)
    {
        if (link is null)
        {
            return null;
        }

        var built = WorkflowSurfaceFrameBuilder.BuildLinks(
            new[] { link }, WorkflowRuntimeIds.Get,
            slotScaleSelector: SlotAnchorScaleOf,
            currentScale: CurrentScale);
        return built.Count == 0 ? null : BuildFrame(links: built);
    }

    internal void PushLinkGeometry(ILinkComponent? link)
    {
        if (BuildLinkFrame(link) is { } frame)
        {
            _ = ApplyFrameAsync(frame);
        }
    }

    // ── 槽位布局协作 ───────────────────────────────────────────────────────

    internal void RegisterSlotLayout(INodeComponent node, WorkflowSlotLayoutBehavior layout)
        => _slotLayouts[node] = layout;

    internal void UnregisterSlotLayout(INodeComponent node, WorkflowSlotLayoutBehavior layout)
    {
        if (_slotLayouts.TryGetValue(node, out var current) && ReferenceEquals(current, layout))
        {
            _slotLayouts.TryRemove(node, out _);
        }
    }

    internal long CurrentNodeFrameId(INodeComponent node)
        => _nodeFrameIds.TryGetValue(node, out var frameId) ? frameId : 0L;

    // 手势起点的实测画布局部坐标经测量流水线写回：已挂布局行为走 Core 的槽位写回与调度，未挂时退回同一坐标规则。
    internal bool WriteMeasuredSlotAnchor(ISlotComponent slot, double canvasLocalX, double canvasLocalY)
    {
        if (slot.Parent is { } node
            && _slotLayouts.TryGetValue(node, out var layout)
            && layout.ApplyMeasuredSlotPoint(slot, canvasLocalX, canvasLocalY))
        {
            return true;
        }

        var wrote = SlotMeasurementAnchor.ApplyMeasuredCanvasCenter(slot, canvasLocalX, canvasLocalY);
        if (wrote)
        {
            RecordSlotAnchorScale(slot);
        }

        return wrote;
    }

    // 拖拽帧已带着本节点的实测槽位：喂给布局流水线更新锚点（不再额外反向推一帧连线，拖拽帧自己已含连线）。
    internal void ApplyDragSlotMeasurement(INodeComponent? node, string[][]? measuredSlots, long frameId)
    {
        if (node is null
            || measuredSlots is not { Length: > 0 }
            || !_slotLayouts.TryGetValue(node, out var layout))
        {
            return;
        }

        var entries = new List<SlotMeasurementEntry>(measuredSlots.Length);
        foreach (var entry in measuredSlots)
        {
            if (entry.Length < 3) continue;
            if (!double.TryParse(entry[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !double.TryParse(entry[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
            {
                continue;
            }

            entries.Add(new SlotMeasurementEntry
            {
                SlotId = entry[0],
                CanvasLocalX = x,
                CanvasLocalY = y,
                IsMeasured = true,
                IsVisible = true,
            });
        }

        if (entries.Count == 0)
        {
            return;
        }

        layout.ApplyBatch(new SlotMeasurementBatch
        {
            Epoch = _epoch,
            FrameId = frameId,
            RequestId = 0,
            NodeId = WorkflowRuntimeIds.Get(node),
            ExpectedSlotCount = entries.Count,
            Slots = entries.ToArray(),
        }, pushLinkGeometry: false);
    }

    /// <summary>Applies a scroll or viewport report from JavaScript and refresh the authoritative viewport.</summary>
    /// <param name="scrollLeft">Horizontal scroll offset reported by the scroller.</param>
    /// <param name="scrollTop">Vertical scroll offset reported by the scroller.</param>
    /// <param name="viewportW">Visible viewport width.</param>
    /// <param name="viewportH">Visible viewport height.</param>
    [JSInvokable]
    public void OnSurfaceScroll(double scrollLeft, double scrollTop, double viewportW, double viewportH)
    {
        var viewportChanged = Math.Abs(viewportW - _viewportW) > 0.5d || Math.Abs(viewportH - _viewportH) > 0.5d;
        UpdateViewportMetrics(scrollLeft, scrollTop, viewportW, viewportH);

        if (Tree is null)
        {
            return;
        }

        var extent = ComputeContentExtent();
        RequestRenderIfExtentChanged(extent.Width, extent.Height);

        if (viewportChanged && _hasInitialized)
        {
            // 窗口/面板尺寸变化：宿主范围与最小内容都按新视口重算，走同一条帧路推回 DOM。
            var frame = BuildFrame(
                scrollX: _scrollLeft, scrollY: _scrollTop,
                contentWidth: extent.Width, contentHeight: extent.Height);
            _ = ApplyFrameAsync(frame);
        }
    }

    /// <summary>
    /// Returns a frame carrying the current viewport and scroll state without changing it, so JS can
    /// reconcile an optimistic local scroll after a subscriber refused the wheel.
    /// </summary>
    /// <returns>The current authoritative frame, or <see langword="null"/> before the surface is ready.</returns>
    [JSInvokable]
    public WorkflowSurfaceFrame? CaptureSurfaceFrame()
    {
        if (Tree is null)
        {
            return null;
        }

        var extent = ComputeContentExtent();
        return BuildFrame(
            scrollX: _scrollLeft, scrollY: _scrollTop,
            contentWidth: extent.Width, contentHeight: extent.Height);
    }

    /// <summary>
    /// Applies a drag-pan scroll delta (positive advances the scroll offset, matching the pan gesture's
    /// sign) through the Core scroller and returns the resulting frame for the caller to apply.
    /// </summary>
    /// <param name="deltaX">Horizontal scroll-offset delta.</param>
    /// <param name="deltaY">Vertical scroll-offset delta.</param>
    /// <returns>The frame to apply, or <see langword="null"/> when nothing changed.</returns>
    [JSInvokable]
    public WorkflowSurfaceFrame? OnSurfacePan(double deltaX, double deltaY)
    {
        if (Tree is null || _scrollerCore is not { } scroller || (deltaX == 0d && deltaY == 0d))
        {
            return null;
        }

        ApplyHostScroll(() => scroller.PanBy(deltaX, deltaY));
        var extent = ComputeContentExtent();
        var frame = BuildFrame(
            scrollX: _scrollLeft, scrollY: _scrollTop,
            contentWidth: extent.Width, contentHeight: extent.Height);
        if (_surfacePanActive && Tree is { } tree)
        {
            tree.PrepareVirtualizePanPrefetch(_scrollLeft, _scrollTop, _viewportW, _viewportH);
        }
        UpdateViewportMetrics(_scrollLeft, _scrollTop, _viewportW, _viewportH);
        RequestRenderIfExtentChanged(extent.Width, extent.Height);
        return frame;
    }

    /// <summary>Marks the start of a canvas drag-pan sequence reported by JavaScript.</summary>
    [JSInvokable]
    public void OnSurfacePanBegin()
    {
        _surfacePanActive = true;
    }

    /// <summary>Marks the end of a canvas drag-pan sequence and releases its prefetch target.</summary>
    [JSInvokable]
    public void OnSurfacePanEnd()
    {
        _surfacePanActive = false;
        ClearPanPrefetch();
    }

    private void ClearPanPrefetch()
    {
        if (Tree is not { } tree)
        {
            return;
        }

        var viewport = tree.GetHelper().Viewport;
        if (!viewport.IsEmpty)
        {
            tree.ClearVirtualizePrefetch(viewport);
        }
    }

    // 普通滚轮未被拦截时的默认滚动：经 Core SurfaceScrollerCore（像素口径）算目标、扩展与夹取，
    // 把结果帧直接返回给 JS 当场应用（不再由 C# 反向调一次 JS）。
    private WorkflowWheelScrollResult ApplyDefaultWheelScroll(double deltaX, double deltaY)
    {
        if (Tree is null || _scrollerCore is not { } scroller)
        {
            return new WorkflowWheelScrollResult { Prevented = false, Frame = null };
        }

        ApplyHostScroll(() => scroller.ScrollBy(deltaX, deltaY));
        var extent = ComputeContentExtent();
        var frame = BuildFrame(
            scrollX: _scrollLeft, scrollY: _scrollTop,
            contentWidth: extent.Width, contentHeight: extent.Height);
        UpdateViewportMetrics(_scrollLeft, _scrollTop, _viewportW, _viewportH);
        RequestRenderIfExtentChanged(extent.Width, extent.Height);
        return new WorkflowWheelScrollResult { Prevented = false, Frame = frame };
    }

    /// <summary>
    /// Receives the DOM facts measured by JavaScript: full surface size, scrollbar thicknesses and ruler
    /// band thickness. The surface constructs <see cref="SurfaceMetrics"/> from them in C# and publishes it
    /// with the viewport snapshot to the overlay feed.
    /// </summary>
    /// <param name="surfaceWidth">Scroll container <c>offsetWidth</c>, including the vertical scrollbar.</param>
    /// <param name="surfaceHeight">Scroll container <c>offsetHeight</c>, including the horizontal scrollbar.</param>
    /// <param name="verticalScrollBar">Vertical scrollbar thickness (<c>offsetWidth − clientWidth</c>).</param>
    /// <param name="horizontalScrollBar">Horizontal scrollbar thickness (<c>offsetHeight − clientHeight</c>).</param>
    /// <param name="rulerBand">Ruler band thickness read from the grid decorator's DOM.</param>
    [JSInvokable]
    public void OnSurfaceMetricsMeasured(
        double surfaceWidth, double surfaceHeight,
        double verticalScrollBar, double horizontalScrollBar, double rulerBand)
    {
        if (double.IsFinite(surfaceWidth) && surfaceWidth > 0d) _surfaceWidth = surfaceWidth;
        if (double.IsFinite(surfaceHeight) && surfaceHeight > 0d) _surfaceHeight = surfaceHeight;
        if (double.IsFinite(verticalScrollBar)) _verticalScrollBar = Math.Max(0d, verticalScrollBar);
        if (double.IsFinite(horizontalScrollBar)) _horizontalScrollBar = Math.Max(0d, horizontalScrollBar);
        if (double.IsFinite(rulerBand) && rulerBand >= 0d)
        {
            _measuredRulerBand = rulerBand;
            _hasMeasuredRulerBand = true;
        }

        if (Tree is not null)
        {
            UpdateViewportMetrics(_scrollLeft, _scrollTop, _viewportW, _viewportH);
        }
    }

    /// <summary>
    /// Applies a minimap navigation target (logical scroll offset without the visual ruler reserve) through
    /// the surface's frame path, so model overscroll and viewport persistence stay in C#.
    /// </summary>
    internal void ApplyMinimapScroll(double logicalX, double logicalY)
    {
        if (Tree is null)
        {
            return;
        }

        var reserve = RulerReserve;
        var targetX = WorkflowSurfaceMath.ClampValue(logicalX + reserve, 0d, HorizontalMaximum);
        var targetY = WorkflowSurfaceMath.ClampValue(logicalY + reserve, 0d, VerticalMaximum);
        if (Math.Abs(targetX - _scrollLeft) <= 0.01d && Math.Abs(targetY - _scrollTop) <= 0.01d)
        {
            return;
        }

        _scrollLeft = targetX;
        _scrollTop = targetY;
        OnHostOffsetApplied();
    }

    /// <summary>
    /// Builds the Core <see cref="SurfaceMetrics"/> snapshot from the cached viewport and the DOM facts
    /// reported by JavaScript. Available-area subtraction stays in Core.
    /// </summary>
    private SurfaceMetrics BuildSurfaceMetrics()
    {
        var layout = Tree?.Layout;
        var contentX = layout?.ActualOffset.Horizontal ?? 0d;
        var contentY = layout?.ActualOffset.Vertical ?? 0d;
        var viewportW = Math.Max(1d, _viewportW);
        var viewportH = Math.Max(1d, _viewportH);
        var surfaceW = _surfaceWidth > 0d ? _surfaceWidth : viewportW;
        var surfaceH = _surfaceHeight > 0d ? _surfaceHeight : viewportH;
        var rulerBand = _hasMeasuredRulerBand ? _measuredRulerBand : RulerThickness;

        return SurfaceMetrics.Create(
            _scrollLeft, _scrollTop, contentX, contentY,
            viewportW, viewportH,
            surfaceW, surfaceH,
            rulerBand, _verticalScrollBar, _horizontalScrollBar, 0d);
    }

    /// <summary>
    /// Updates the canonical viewport bookkeeping and publishes metrics to overlays. Content offsets are
    /// the model's <see cref="CanvasLayout.ActualOffset"/> (overscroll growth lives there now); the fixed
    /// ruler reserve is visual and folded into the frame's translate, not into the reported content offset.
    /// </summary>
    private void UpdateViewportMetrics(double scrollLeft, double scrollTop, double viewportW, double viewportH)
    {
        _scrollLeft = scrollLeft;
        _scrollTop = scrollTop;
        _viewportW = Math.Max(1d, viewportW);
        _viewportH = Math.Max(1d, viewportH);

        if (Tree is null)
        {
            return;
        }

        Tree.SetVirtualizeInset(left: RulerThickness, top: RulerThickness);

        var metrics = BuildSurfaceMetrics();
        try
        {
            SurfaceMetricsPush.PushViewport(metrics, Tree);
        }
        catch
        {
            // 尽力而为的视口记账；有些树可能不支持。
        }

        _viewport = BuildViewport();
        _feed.Publish(_viewport, metrics);
    }

    private (double Width, double Height) ComputeContentExtent()
    {
        if (Tree is null)
        {
            return (1600d, 1200d);
        }

        if (Tree.Nodes is { } nodes)
        {
            // 只在集合或几何变化后重扫；纯滚动/结构渲染复用上次的最大右下角。
            if (_canvasSizeDirty || nodes.Count != _canvasSizeCount)
            {
                double maxX = 0, maxY = 0;
                // 节点的几何 getter 可能改动集合：先快照，扫描只读自己的副本。
                foreach (var node in nodes.ToArray())
                {
                    maxX = Math.Max(maxX, node.Anchor.Horizontal + node.Size.Width);
                    maxY = Math.Max(maxY, node.Anchor.Vertical + node.Size.Height);
                }

                _canvasMaxX = maxX;
                _canvasMaxY = maxY;
                _canvasSizeCount = nodes.Count;
                _canvasSizeDirty = false;
            }
        }

        return WorkflowSurfaceFrameBuilder.ComputeContentExtent(
            Tree.Layout, _canvasMaxX, _canvasMaxY, _viewportW, _viewportH);
    }

    // 缩放时内容范围还要覆盖 DOM 宿主已暴露的内容（reachW/H），避免宿主被夹得比用户已滚到的还短。
    private double ContentExtentWidthForZoom(double reachW)
    {
        var (width, _) = ComputeContentExtent();
        return Math.Max(1d, Math.Max(width, double.IsFinite(reachW) ? Math.Max(0d, reachW) : 0d));
    }

    private double ContentExtentHeightForZoom(double reachH)
    {
        var (_, height) = ComputeContentExtent();
        return Math.Max(1d, Math.Max(height, double.IsFinite(reachH) ? Math.Max(0d, reachH) : 0d));
    }

    private double HorizontalMaximumFor(double contentExtent)
        => Math.Max(0d, RulerReserve + contentExtent - Math.Max(1d, _viewportW));

    private double VerticalMaximumFor(double contentExtent)
        => Math.Max(0d, RulerReserve + contentExtent - Math.Max(1d, _viewportH));

    internal double HorizontalMaximum => HorizontalMaximumFor(ComputeContentExtent().Width);

    internal double VerticalMaximum => VerticalMaximumFor(ComputeContentExtent().Height);

    private SurfaceViewport BuildViewport()
        => new(
            Tree ?? throw new InvalidOperationException("WorkflowSurfaceBehavior requires a Tree."),
            _scrollLeft,
            _scrollTop,
            _viewportW,
            _viewportH,
            Tree.Layout?.ActualOffset.Horizontal ?? 0d,
            Tree.Layout?.ActualOffset.Vertical ?? 0d);

    /// <summary>
    /// Centers a canvas-local point through <see cref="SurfaceScrollerCore.CenterOn(double, double, double, double)"/>
    /// (passing the fixed ruler reserve as the scroll origin), then applies the resulting frame.
    /// </summary>
    private async Task CenterOnAsync(double localX, double localY)
    {
        if (Tree?.Layout is null || _scrollerCore is not { } scroller)
        {
            return;
        }

        ApplyHostScroll(() => scroller.CenterOn(localX, localY, RulerReserve, RulerReserve));
        var extent = ComputeContentExtent();
        var frame = BuildFrame(
            scrollX: _scrollLeft, scrollY: _scrollTop,
            contentWidth: extent.Width, contentHeight: extent.Height);
        UpdateViewportMetrics(_scrollLeft, _scrollTop, _viewportW, _viewportH);
        RequestRenderIfExtentChanged(extent.Width, extent.Height);
        await ApplyFrameAsync(frame);
    }

    // Core 滚动器驱动的滚动宿主：偏移/上限读模型与缓存的视口，写入只改目标并由调用者成帧下发。
    private sealed class RazorSurfaceScrollHost(WorkflowSurfaceBehavior owner)
        : ISurfaceScrollHost, ISurfaceScrollHostOffsetGrid
    {
        public CanvasLayout? Layout => owner.Tree?.Layout;

        // 浏览器 scrollLeft/scrollTop 以整数 CSS 像素落位；overflow 管线按网格对齐目标，视口增量才与 DOM 一致。
        public double HorizontalOffsetStep => 1d;

        public double VerticalOffsetStep => 1d;

        public double ViewportWidth => Math.Max(1d, owner._viewportW);

        public double ViewportHeight => Math.Max(1d, owner._viewportH);

        public double HorizontalOffset => owner._scrollLeft;

        public double VerticalOffset => owner._scrollTop;

        public double HorizontalMaximum => owner.HorizontalMaximum;

        public double VerticalMaximum => owner.VerticalMaximum;

        // 浏览器把滚轮增量报成像素（line/page 已由 JS 归一）：一格 = 一格像素，与元素原生滚动一致。
        public SurfaceWheelProfile WheelProfile
            => SurfaceWheelProfile.FromPixels(SurfaceScrollerCore.DefaultWheelDelta, SurfaceScrollerCore.DefaultWheelDelta);

        public void ApplyOffset(double? horizontalOffset, double? verticalOffset)
        {
            if (horizontalOffset is { } x) owner._scrollLeft = Math.Max(0d, x);
            if (verticalOffset is { } y) owner._scrollTop = Math.Max(0d, y);
            owner.OnHostOffsetApplied();
        }

        public void ExpandCanvas()
        {
            // 画布范围由模型 ActualSize 同步推导，没有平台侧懒范围需要兑现。
        }
    }

    // 视口恢复宿主：把 Core 的恢复目标交给同一条帧路；与首帧一致时不重复写 DOM。
    private sealed class RazorViewportRestoreHost(WorkflowSurfaceBehavior owner) : ISurfaceViewportRestoreHost
    {
        public bool IsRestoreEnabled
            => owner._module is not null && owner._hasInitialized && !string.IsNullOrWhiteSpace(owner.ScrollViewerId);

        public double HorizontalMaximum => owner.HorizontalMaximum;

        public double VerticalMaximum => owner.VerticalMaximum;

        public void ApplyOffset(double horizontalOffset, double verticalOffset)
        {
            var targetX = Math.Max(0d, horizontalOffset);
            var targetY = Math.Max(0d, verticalOffset);
            if (Math.Abs(targetX - owner._scrollLeft) <= 0.01d && Math.Abs(targetY - owner._scrollTop) <= 0.01d)
            {
                return;
            }

            owner._scrollLeft = targetX;
            owner._scrollTop = targetY;
            owner.OnHostOffsetApplied();
        }

        public void DeferRestore(Action restore) => _ = owner.InvokeAsync(restore);
    }

    // 输入路由的导航口：把 IWorkflowSurfaceNavigator 的调用折进本类的 Core 居中 + 成帧路。
    private sealed class RazorSurfaceNavigator(WorkflowSurfaceBehavior owner) : IWorkflowSurfaceNavigator
    {
        public void CenterOn(double localX, double localY) => _ = owner.CenterOnAsync(localX, localY);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_surfacePanActive)
        {
            _surfacePanActive = false;
            ClearPanPrefetch();
        }

        // 先摘模型订阅，拆 JS 句柄期间不再有回调进来要求重渲染。
        UnsubscribeTree();

        // 菜单还开着就收尾：先放开输入路由的挂起，别把它留在那儿。
        if (MenuLink is not null) MenuLink = null;

        UnsubscribeMenuHub();

        await DisposeHandleAsync(_handle);
        _handle = null;
        await DisposeHandleAsync(_wheelHandle);
        _wheelHandle = null;
        await DisposeHandleAsync(_scrollHandle);
        _scrollHandle = null;
        _hasInitialized = false;

        _dotNetRef?.Dispose();
        // 模块由表面唯一持有：共享句柄释放它（子孙只借用，不释放）。
        await _sharedModule.DisposeAsync();
    }
}
