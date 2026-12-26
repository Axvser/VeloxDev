using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>
/// Minimap overlay that renders a thumbnail overview of all nodes plus the visible viewport
/// rectangle. Consumes a <see cref="SurfaceViewport"/> context and implements
/// <see cref="IWorkflowMinimapOverlay"/> for API parity with the XAML adapters.
///
/// The component renders a full-surface, click-through layer; the inner minimap box is placed at
/// the content viewport's top-right corner (below the ruler band, left of the vertical scrollbar,
/// above the horizontal one) from the <see cref="SurfaceMetrics"/> snapshot published through
/// <see cref="SurfaceViewportFeed"/>.
///
/// Tree subscription, content/viewport mapping, placement, pointer navigation and the render context
/// live in the Core <see cref="MinimapPipelineCore{TSurface,TRenderer,TViewport,TInput}"/>; this component
/// supplies a marker renderer that hands the context to markup and the <see cref="DrawMinimap"/>
/// fragment. Live viewport changes subscribe to the feed, map the viewport block in Core and push exact
/// x/y/w/h attributes to JavaScript (which only writes SVG attributes). Pointer input arrives as typed
/// <see cref="PointerInputPacket"/> packets, drives the Core pipeline, and applies navigation scroll
/// through the surface's frame path, so overscroll is written into <see cref="CanvasLayout.NegativeOffset"/> /
/// <see cref="CanvasLayout.PositiveOffset"/> like every other adapter.
/// </summary>
public partial class WorkflowMinimapOverlay : ComponentBase, IWorkflowMinimapOverlay, IAsyncDisposable
{
    [Inject]
    private IJSRuntime JS { get; set; } = null!;

    /// <summary>Gets or sets the surface viewport context pushed by <see cref="WorkflowSurfaceBehavior"/>.</summary>
    [Parameter]
    public SurfaceViewport? Viewport { get; set; }

    /// <summary>Gets or sets the minimap width in pixels.</summary>
    [Parameter]
    public double Width { get; set; } = 180;

    /// <summary>Gets or sets the minimap height in pixels.</summary>
    [Parameter]
    public double Height { get; set; } = 120;

    /// <summary>Gets or sets the minimap background color.</summary>
    [Parameter]
    public string Background { get; set; } = "rgba(30,30,30,0.2)";

    /// <summary>Gets or sets the minimap border color.</summary>
    [Parameter]
    public string BorderColor { get; set; } = "rgba(148,163,184,0.863)";

    /// <summary>Gets or sets the node fill color.</summary>
    [Parameter]
    public string NodeFill { get; set; } = "rgba(56,189,248,0.863)";

    /// <summary>Gets or sets the node corner radius in pixels.</summary>
    [Parameter]
    public double NodeRadius { get; set; } = 2;

    /// <summary>
    /// Gets or sets the viewport indicator fill color. Defaults to a subtle white fill
    /// (<c>#28FFFFFF</c>), matching the WPF/Avalonia/MAUI/WinUI adapters. Item templates and
    /// trimmed demos override this to <c>transparent</c> so their indicator renders as an
    /// outline only.
    /// </summary>
    [Parameter]
    public string ViewportFill { get; set; } = "rgba(255,255,255,0.15)";

    /// <summary>Gets or sets the viewport indicator stroke color.</summary>
    [Parameter]
    public string ViewportStroke { get; set; } = "rgba(255,255,255,0.941)";

    /// <summary>Gets or sets the viewport indicator stroke width.</summary>
    [Parameter]
    public double ViewportStrokeWidth { get; set; } = 1.5;

    /// <summary>Gets or sets the group selection frame fill color.</summary>
    [Parameter]
    public string SelectionFill { get; set; } = "#144FC1FF";

    /// <summary>Gets or sets the group selection frame stroke color.</summary>
    [Parameter]
    public string SelectionStroke { get; set; } = "#CC4FC1FF";

    /// <summary>Gets or sets the group selection frame stroke width.</summary>
    [Parameter]
    public double SelectionStrokeThickness { get; set; } = 1.5;

    /// <summary>Gets or sets the inner padding around the mapped content in pixels.</summary>
    [Parameter]
    public double Padding { get; set; } = 6;

    /// <summary>Gets or sets the id of the surface scroll container that navigation should scroll.</summary>
    [Parameter]
    public string? ScrollViewerId { get; set; }

    /// <summary>
    /// Gets or sets extra minimap content rendered after the default nodes and viewport block.
    /// </summary>
    /// <remarks>
    /// Blazor components cannot override a base component's render tree, so this render fragment is the
    /// equivalent of the <c>DrawMinimap</c> override the class-based adapters expose.
    /// </remarks>
    [Parameter]
    public RenderFragment<MinimapDrawContext>? DrawMinimap { get; set; }

    /// <summary>Gets the live viewport/metrics feed pushed by the surface.</summary>
    [CascadingParameter]
    public SurfaceViewportFeed? ViewportFeed { get; set; }

    /// <inheritdoc />
    public double ScrollOffsetX { get; set; }

    /// <inheritdoc />
    public double ScrollOffsetY { get; set; }

    /// <inheritdoc />
    public double ContentOffsetX { get; set; }

    /// <inheritdoc />
    public double ContentOffsetY { get; set; }

    private double _rulerBand;

    /// <inheritdoc />
    public double RulerBand => _rulerBand;

    /// <inheritdoc />
    public double ViewportWidth { get; set; }

    /// <inheritdoc />
    public double ViewportHeight { get; set; }

    /// <inheritdoc />
    public ITreeComponent? WorkflowTree { get; set; }

    private bool _isMinimapVisible = true;

    /// <inheritdoc />
    public bool IsMinimapVisible
    {
        get => _isMinimapVisible;
        set
        {
            if (_isMinimapVisible == value)
            {
                return;
            }

            _isMinimapVisible = value;
            _pipeline.IsVisible = value;
            // 隐藏/显示会摘掉再插回 <svg> 子树，旧的 JS 元素引用随之失效：换一代图层并重新登记注入。
            _jsLayerReady = false;
            _layerDirty = true;
            _layerGeneration++;
            _viewportRectDirty = true;
            if (_module is not null)
            {
                _reinitMinimap = true;
            }
        }
    }

    /// <summary>Gets or sets the gap in pixels kept between the minimap and the available corner.</summary>
    [Parameter]
    public double MinimapMargin { get; set; } = 12;

    /// <inheritdoc />
    public double AvailableRight { get; set; }

    /// <inheritdoc />
    public double AvailableTop { get; set; }

    /// <inheritdoc />
    public double AvailableBottom { get; set; }

    private ElementReference _element;
    private IJSObjectReference? _module;
    private DotNetObjectReference<WorkflowMinimapOverlay>? _dotNetRef;
    private IJSObjectReference? _handle;
    private bool _ownsModule;

    // 表面级共享的模块句柄：小地图不再自 import 一次。
    [CascadingParameter]
    private WorkflowJsModuleHandle? SharedModule { get; set; }

    // 表面本身（级联）：小地图登记后表面才逐帧推视口块，没挂小地图时省掉这次 interop。
    [CascadingParameter]
    private WorkflowSurfaceBehavior? Surface { get; set; }

    // Core 状态下这层只保留渲染期快照与 JS 握手：订阅、缓存、映射、放置都在 MinimapPipelineCore。
    private readonly RazorMinimapViewportHost _viewportHost;
    private readonly RazorMinimapInputHost _inputHost;
    private readonly MarkerMinimapRenderer _renderer;
    private readonly MinimapPipelineCore<WorkflowMinimapOverlay, MarkerMinimapRenderer, RazorMinimapViewportHost, RazorMinimapInputHost> _pipeline;

    private MinimapDrawContext? _drawContext;
    private IReadOnlyList<WorkflowBounds>? _mappedNodes;

    // 节点矩形层：首次渲染后 DOM 归 JS 管（setMinimapNodeRect / applyMinimapNodeRects），
    // 16ms throttle 只推变化项，不再重跑 O(节点数) 的渲染树。_layerNodes 用引用比较识别增删/换树，
    // _layerMapped 保留上一趟几何用于逐项 diff；两者只在层重建时分配。
    private INodeComponent[] _layerNodes = [];
    private WorkflowBounds[] _layerMapped = [];
    private readonly List<int> _dirtyIndices = new();
    private int _layerGeneration;
    private bool _layerDirty = true;
    private bool _jsLayerReady;

    private double _rectLeft;
    private double _rectTop;
    private double _rectWidth = 180;
    private double _rectHeight = 120;
    private double _rectRight;
    private double _overlayWidth;
    private bool _areaMeasured;

    // JS 回报的滚动上限；Core 的 viewport 契约是同步读，而 DOM 只能异步问，所以这里缓存最近一次读数。
    private double _scrollableWidth;
    private double _scrollableHeight;

    private double _lastWidth = 180;
    private double _lastHeight = 120;
    private double _lastMargin = 12;

    private const double MinimapMinSize = 20;

    // 树内容变化由 Core 的 RenderRequested 通知；这里只做 16ms 去抖 + 编组到渲染器上下文。
    // 去抖用「一个待处理标记 + 一次 Task.Delay」，不再每个脏事件新建并取消一个 CTS。
    private int _rebuildScheduled;
    private bool _suppressRenderRequested;
    private volatile bool _disposed;

    // 视口块矩形是否待推（首次 init、映射重算、显示恢复或元素重登记时置位）。
    private bool _viewportRectDirty = true;
    private bool _reinitMinimap;

    // 无头测试钩子：最近一次推进 JS 的视口块矩形与管线视图。
    internal WorkflowBounds? LastPushedMinimapViewport { get; private set; }

    internal MinimapDrawContext? DrawContextForTest => _drawContext;

    internal bool IsDraggingForTest => _pipeline.IsDragging;

    /// <summary>Creates the overlay and its Core pipeline.</summary>
    public WorkflowMinimapOverlay()
    {
        _viewportHost = new RazorMinimapViewportHost(this);
        _inputHost = new RazorMinimapInputHost();
        _renderer = new MarkerMinimapRenderer(this);
        _pipeline = new MinimapPipelineCore<WorkflowMinimapOverlay, MarkerMinimapRenderer, RazorMinimapViewportHost, RazorMinimapInputHost>(
            _renderer, _viewportHost, _inputHost);
        _pipeline.RenderRequested += OnPipelineRenderRequested;
    }

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        base.OnInitialized();

        if (ViewportFeed is not null)
        {
            ViewportFeed.Changed += OnFeedChanged;
        }
    }

    // CSS style 属性内无单位长度无效（浏览器会丢弃，元素塌成 0×0）。这些值喂给内联 width/height 样式，下面 SVG 的 width/height 属性也接受 px 后缀。
    // 固定不变并用 '.' 分隔：它们喂给 style 与 SVG 长度属性，逗号小数文化会序列化出浏览器解析不了的值。
    private string RectWidthCss => Css(_rectWidth) + "px";
    private string RectHeightCss => Css(_rectHeight) + "px";

    // 首次测量回来之前内层盒子藏起来：可用区还是 0 时矩形落在原点，先画出来会闪一下再跳到右上角。
    // 没有滚动容器 id 时无法测量，沿用旧的贴角落位置。
    private string RectTopCss => (_areaMeasured ? Css(_rectTop) : "8") + "px";
    private string RectRightCss => (_areaMeasured ? Css(_rectRight) : "8") + "px";
    private string InnerVisibilityCss =>
        _areaMeasured || string.IsNullOrWhiteSpace(ScrollViewerId) ? "visible" : "hidden";

    private static string Css(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
    private string NodeRadiusCss => Css(NodeRadius);
    private string ViewportStrokeWidthCss => ViewportStrokeWidth.ToString("0.#", CultureInfo.InvariantCulture);
    private string SelectionStrokeWidthCss => SelectionStrokeThickness.ToString("0.#", CultureInfo.InvariantCulture);

    // 渲染片段拿到的上下文；为空时用放置尺寸拼一个空上下文，与旧实现的 EmptyContext 同形。
    private MinimapDrawContext DrawContext => _drawContext ?? EmptyContext();

    private IReadOnlyList<WorkflowBounds>? MappedNodes => _mappedNodes;

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        base.OnParametersSet();

        var recompute = false;
        if (Viewport is { } vp)
        {
            ScrollOffsetX = vp.ScrollLeft;
            ScrollOffsetY = vp.ScrollTop;
            ContentOffsetX = vp.ContentOffsetX;
            ContentOffsetY = vp.ContentOffsetY;
            ViewportWidth = vp.ViewportWidth;
            ViewportHeight = vp.ViewportHeight;

            if (!ReferenceEquals(_pipeline.Tree, vp.Tree))
            {
                _suppressRenderRequested = true;
                try
                {
                    _pipeline.Tree = vp.Tree;
                }
                finally
                {
                    _suppressRenderRequested = false;
                }

                WorkflowTree = vp.Tree;
                recompute = true;
            }
            else
            {
                WorkflowTree = vp.Tree;
            }
        }
        else if (_pipeline.Tree is not null)
        {
            _suppressRenderRequested = true;
            try
            {
                _pipeline.Tree = null;
            }
            finally
            {
                _suppressRenderRequested = false;
            }

            WorkflowTree = null;
            recompute = true;
        }

        if (Math.Abs(Width - _lastWidth) > double.Epsilon
            || Math.Abs(Height - _lastHeight) > double.Epsilon
            || Math.Abs(MinimapMargin - _lastMargin) > double.Epsilon)
        {
            _lastWidth = Width;
            _lastHeight = Height;
            _lastMargin = MinimapMargin;
            recompute = true;
        }

        ApplyMetrics();

        // 内容适配映射只取决于节点边界 + 缩略图尺寸，绝不取决于滚动；滚动由 JS 移动视口块处理。
        if (recompute || _pipeline.IsDirty)
        {
            Recompute();
        }
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);

        if (string.IsNullOrWhiteSpace(ScrollViewerId))
        {
            return;
        }

        if (firstRender)
        {
            _module = await ResolveModuleAsync();
        }

        if ((firstRender || _reinitMinimap) && _module is not null)
        {
            if (IsMinimapVisible && Viewport is not null)
            {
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

                    _handle = null;
                }

                _reinitMinimap = false;
                _dotNetRef ??= DotNetObjectReference.Create(this);
                _handle = await _module.InvokeAsync<IJSObjectReference>("initMinimap", _element, ScrollViewerId, _dotNetRef);
                _jsLayerReady = false;
                _layerDirty = true;
                _viewportRectDirty = true;
            }
            else
            {
                _reinitMinimap = false;
            }
        }

        // 节点层刚（重）渲染过：按 DOM 顺序把新 rect / 视口块交给 JS 登记，之后只按索引改属性。
        if (_layerDirty && _module is not null && IsMinimapVisible)
        {
            _layerDirty = false;
            _jsLayerReady = true;
            _ = _module.InvokeVoidAsync("refreshMinimapNodes", ScrollViewerId);
            _viewportRectDirty = true;
        }

        if (_viewportRectDirty && _module is not null && IsMinimapVisible)
        {
            PushViewportRect();
        }
    }

    // 表面视口/度量实时变化：更新本地视口与可用区；视图只变就只重算视口块，不重建节点映射。
    private void OnFeedChanged(SurfaceViewport vp)
    {
        if (_disposed)
        {
            return;
        }

        ScrollOffsetX = vp.ScrollLeft;
        ScrollOffsetY = vp.ScrollTop;
        ContentOffsetX = vp.ContentOffsetX;
        ContentOffsetY = vp.ContentOffsetY;
        ViewportWidth = vp.ViewportWidth;
        ViewportHeight = vp.ViewportHeight;
        if (ViewportFeed?.CurrentMetrics is { } metrics)
        {
            ApplySurfaceMetrics(metrics);
        }

        ApplyMetrics();
        if (_pipeline.IsDirty || _drawContext is null)
        {
            Recompute();
            _ = InvokeAsync(StateHasChanged);
            return;
        }

        RefreshViewportOnly();
    }

    // metrics 由表面在 C# 组装（可用区减法在 Core）；PushMinimap 写视口/可用区/树，MinimapMargin 仍是组件参数。
    private void ApplySurfaceMetrics(SurfaceMetrics metrics)
    {
        var margin = MinimapMargin;
        SurfaceMetricsPush.PushMinimap(metrics, this, Viewport?.Tree ?? WorkflowTree);
        MinimapMargin = margin;

        _rulerBand = Math.Max(0d, metrics.RulerBand);
        if (metrics.SurfaceWidth > 0d)
        {
            _overlayWidth = metrics.SurfaceWidth;
        }

        _areaMeasured = true;
    }

    // 只刷新视口块：Core 的节点映射缓存复用，C# 把新的 MappedViewport 写进上下文并推给 JS。
    private void RefreshViewportOnly()
    {
        _suppressRenderRequested = true;
        try
        {
            _pipeline.InvalidateViewport();
            _pipeline.Refresh();
        }
        finally
        {
            _suppressRenderRequested = false;
        }

        _drawContext = _pipeline.DrawContext;
        _mappedNodes = _drawContext?.MappedNodes;
        _viewportRectDirty = true;
        if (_module is not null && IsMinimapVisible)
        {
            PushViewportRect();
        }
    }

    // 把小地图管线算出的 MappedViewport 精确 x/y/w/h 推给 JS，JS 只写 SVG 属性。
    private void PushViewportRect()
    {
        var mapped = _pipeline.DrawContext?.MappedViewport ?? default;
        if (mapped.IsEmpty)
        {
            return;
        }

        LastPushedMinimapViewport = mapped;
        if (_module is null || string.IsNullOrWhiteSpace(ScrollViewerId))
        {
            return;
        }

        _viewportRectDirty = false;
        _ = _module.InvokeVoidAsync(
            "setMinimapViewportRect", ScrollViewerId, mapped.Left, mapped.Top, mapped.Width, mapped.Height);
    }

    /// <summary>
    /// Receives one typed minimap pointer packet built by <c>initMinimap</c>: press, drag move, release,
    /// or capture loss. Drives the Core <see cref="MinimapPipelineCore{TSurface,TRenderer,TViewport,TInput}"/>,
    /// whose <c>NavigateTo</c> applies scroll through the surface frame path.
    /// </summary>
    /// <param name="packet">The pointer packet in overlay-local coordinates.</param>
    /// <returns>Whether a press started a minimap drag.</returns>
    [JSInvokable]
    public bool OnMinimapPointerInput(PointerInputPacket? packet)
    {
        if (_disposed || packet is null)
        {
            return false;
        }

        switch (packet.Kind)
        {
            case SurfacePointerKind.Pressed:
                _inputHost.PointerPosition = (packet.LocalX, packet.LocalY);
                _inputHost.IsPressed = true;
                var started = _pipeline.PointerPressed();
                _inputHost.IsPressed = false;
                return started;
            case SurfacePointerKind.Moved:
                if (!_pipeline.IsDragging)
                {
                    return false;
                }

                _inputHost.PointerPosition = (packet.LocalX, packet.LocalY);
                _pipeline.PointerMoved();
                return true;
            case SurfacePointerKind.Released:
                _inputHost.PointerPosition = (packet.LocalX, packet.LocalY);
                _inputHost.IsPressed = false;
                if (_pipeline.IsDragging)
                {
                    _pipeline.PointerReleased();
                }

                return false;
            case SurfacePointerKind.CaptureLost:
                _inputHost.IsPressed = false;
                _pipeline.PointerCaptureLost();
                return false;
            default:
                return false;
        }
    }

    // 表面已导入就借用（不释放），否则自己导入并负责释放。
    private async ValueTask<IJSObjectReference?> ResolveModuleAsync()
    {
        if (SharedModule is { } shared)
        {
            var module = await shared.Ready;
            if (module is not null)
            {
                return module;
            }
        }

        _ownsModule = true;
        return await JS.InvokeAsync<IJSObjectReference>("import", "./_content/VeloxDev.Razor/veloxdev.workflow.js");
    }

    /// <summary>
    /// Receives the free corner measured by JavaScript: <paramref name="availableRight"/> excludes the
    /// vertical scrollbar, <paramref name="availableTop"/> is the horizontal ruler band height, and
    /// <paramref name="availableBottom"/> excludes the horizontal scrollbar;
    /// <paramref name="overlayWidth"/> is the full-surface layer's width, used to express the inner
    /// box's <c>right</c> offset.
    /// </summary>
    [JSInvokable]
    public void OnMinimapAreaMeasured(double availableRight, double availableTop, double availableBottom, double overlayWidth)
    {
        if (_disposed)
        {
            return;
        }

        AvailableRight = Math.Max(0, availableRight);
        AvailableTop = Math.Max(0, availableTop);
        AvailableBottom = Math.Max(0, availableBottom);
        _overlayWidth = Math.Max(0, overlayWidth);
        _areaMeasured = true;

        // 可用区变了，矩形可能被夹小 —— 放置与映射都按新矩形重算，再让标记按新位置渲染。
        ApplyMetrics();
        Recompute();
        _ = InvokeAsync(StateHasChanged);
    }

    /// <summary>
    /// Receives the surface's current scroll range from JavaScript. The Core
    /// <see cref="IMinimapViewportHost"/> reads it synchronously; the DOM can only be asked
    /// asynchronously, so the last reported value is kept here.
    /// </summary>
    /// <param name="maximumX">The maximum horizontal scroll offset.</param>
    /// <param name="maximumY">The maximum vertical scroll offset.</param>
    [JSInvokable]
    public void OnMinimapScrollRange(double maximumX, double maximumY)
    {
        _scrollableWidth = Math.Max(0, maximumX);
        _scrollableHeight = Math.Max(0, maximumY);
    }

    // ── 管线同步 ────────────────────────────────────────────────────────────

    private void ApplyMetrics()
    {
        _pipeline.Metrics = new MinimapMetrics
        {
            Width = Math.Max(0, Width),
            Height = Math.Max(0, Height),
            MinSize = MinimapMinSize,
            Padding = Math.Max(0, Padding),
            NodeCornerRadius = Math.Max(0, NodeRadius),
            // 旧实现的 DrawContext 未设置框圆角（CSS 边框负责外观），保持 0 以免改变自定义片段的可见结果。
            MinimapCornerRadius = 0d,
            // Razor 旧实现缩略图下限是 1px（Jalium 同），与其余几家的 2px 不同，保持本家现状。
            MinimumThumbSize = 1d,
            Available = new SurfaceAvailableArea
            {
                Right = AvailableRight,
                Top = AvailableTop,
                Bottom = AvailableBottom,
                Margin = MinimapMargin,
            },
        };
        _pipeline.IsVisible = IsMinimapVisible;
    }

    // 让 Core 重算映射并把上下文交给标记渲染器；无论有无内容都刷新放置矩形与视口块。
    private void Recompute()
    {
        _pipeline.Render(this);
        _drawContext = _pipeline.DrawContext;
        _mappedNodes = _drawContext?.MappedNodes;
        UpdatePlacement();
        UpdateNodeLayer();
        _viewportRectDirty = true;
        PushViewportRect();
    }

    // 节点层的三档路径：换树/增删 → 整层重建；同批节点 → 只挑几何变了的项推给 JS；
    // 没有 JS 层（未传 ScrollViewerId 或模块未就绪）→ 退回整层重渲染，保证视觉同步。
    private void UpdateNodeLayer()
    {
        var mapped = _mappedNodes;
        var order = _drawContext?.Tree?.Nodes;
        if (mapped is null || order is null || mapped.Count == 0)
        {
            if (_layerNodes.Length != 0)
            {
                _layerNodes = [];
                _layerMapped = [];
                _dirtyIndices.Clear();
                _layerGeneration++;
                _layerDirty = true;
                _jsLayerReady = false;
            }

            return;
        }

        if (_layerNodes.Length != order.Count || _layerMapped.Length != mapped.Count)
        {
            RebuildNodeLayer(order, mapped);
            return;
        }

        for (var i = 0; i < order.Count; i++)
        {
            if (!ReferenceEquals(_layerNodes[i], order[i]))
            {
                RebuildNodeLayer(order, mapped);
                return;
            }
        }

        _dirtyIndices.Clear();
        for (var i = 0; i < mapped.Count; i++)
        {
            var next = mapped[i];
            var last = _layerMapped[i];
            if (next.Left != last.Left || next.Top != last.Top
                || next.Width != last.Width || next.Height != last.Height)
            {
                _dirtyIndices.Add(i);
                _layerMapped[i] = next;
            }
        }

        if (_dirtyIndices.Count == 0)
        {
            return;
        }

        if (_jsLayerReady && _module is not null && !string.IsNullOrWhiteSpace(ScrollViewerId))
        {
            PushNodeRects();
            return;
        }

        _layerGeneration++;
        _layerDirty = true;
    }

    private void RebuildNodeLayer(IReadOnlyList<INodeComponent> order, IReadOnlyList<WorkflowBounds> mapped)
    {
        if (_layerNodes.Length != order.Count)
        {
            _layerNodes = new INodeComponent[order.Count];
        }

        for (var i = 0; i < order.Count; i++)
        {
            _layerNodes[i] = order[i];
        }

        if (_layerMapped.Length != mapped.Count)
        {
            _layerMapped = new WorkflowBounds[mapped.Count];
        }

        for (var i = 0; i < mapped.Count; i++)
        {
            _layerMapped[i] = mapped[i];
        }

        _dirtyIndices.Clear();
        _layerGeneration++;
        _layerDirty = true;
        _jsLayerReady = false;
    }

    // 单节点走 setMinimapNodeRect，多项走一次带索引数组的批调用；两者都不重建渲染树。
    private void PushNodeRects()
    {
        var mapped = _mappedNodes;
        var module = _module;
        if (mapped is null || module is null)
        {
            return;
        }

        var count = _dirtyIndices.Count;
        if (count == 1)
        {
            var index = _dirtyIndices[0];
            var rect = mapped[index];
            _ = module.InvokeVoidAsync(
                "setMinimapNodeRect", ScrollViewerId, index, rect.Left, rect.Top, rect.Width, rect.Height);
            return;
        }

        var indices = new int[count];
        var xs = new double[count];
        var ys = new double[count];
        var ws = new double[count];
        var hs = new double[count];
        for (var i = 0; i < count; i++)
        {
            var index = _dirtyIndices[i];
            var rect = mapped[index];
            indices[i] = index;
            xs[i] = rect.Left;
            ys[i] = rect.Top;
            ws[i] = rect.Width;
            hs[i] = rect.Height;
        }

        _ = module.InvokeVoidAsync("applyMinimapNodeRects", ScrollViewerId, indices, xs, ys, ws, hs);
    }

    // 可用区 → 小地图矩形。首次测量前 Available* 为 0，Core 退回原点 + 请求尺寸；内层盒子此时隐藏。
    private void UpdatePlacement()
    {
        var bounds = _pipeline.MinimapRect;
        _rectLeft = bounds.Left;
        _rectTop = bounds.Top;
        _rectWidth = Math.Max(1, bounds.Width);
        _rectHeight = Math.Max(1, bounds.Height);
        // 内层盒子用 top/right 定位；right 相对整块浮层（宽度 = 表面宽）来说。
        _rectRight = Math.Max(0, _overlayWidth - (_rectLeft + _rectWidth));
    }

    private MinimapDrawContext EmptyContext()
        => new()
        {
            MinimapWidth = _rectWidth,
            MinimapHeight = _rectHeight,
            Padding = Math.Max(0, Padding),
            AvailableRight = AvailableRight,
            AvailableTop = AvailableTop,
            AvailableBottom = AvailableBottom,
            MinimapMargin = MinimapMargin,
        };

    // Core 的 RenderRequested 可能从任意线程来；一个待处理标记 + 一次 16ms 延时把连续脏事件
    // 合并成一次重算，不再每个脏事件分配并取消一个 CTS。
    private void OnPipelineRenderRequested(object? sender, EventArgs e)
    {
        if (_suppressRenderRequested || _disposed)
        {
            return;
        }

        if (Interlocked.Exchange(ref _rebuildScheduled, 1) != 0)
        {
            return;
        }

        _ = RebuildAfterThrottleAsync();
    }

    private async Task RebuildAfterThrottleAsync()
    {
        await Task.Delay(16);
        Interlocked.Exchange(ref _rebuildScheduled, 0);
        if (_disposed)
        {
            return;
        }

        await InvokeAsync(() =>
        {
            if (_disposed)
            {
                return;
            }

            Recompute();
            StateHasChanged();
        });
    }

    // 标记渲染器：Blazor 没有可绘制的表面，真正绘制由标记读取这份上下文完成。
    private void OnMinimapRendered(MinimapDrawContext context) => _drawContext = context;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        _pipeline.RenderRequested -= OnPipelineRenderRequested;
        _pipeline.Dispose();
        if (ViewportFeed is not null)
        {
            ViewportFeed.Changed -= OnFeedChanged;
        }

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

        _dotNetRef?.Dispose();
        if (_ownsModule && _module is not null)
        {
            try
            {
                await _module.DisposeAsync();
            }
            catch
            {
            }
        }
    }

    /// <summary>Hands every pipeline pass to the component's markup instead of a drawing surface.</summary>
    private sealed class MarkerMinimapRenderer : IMinimapRenderer<WorkflowMinimapOverlay>
    {
        private readonly WorkflowMinimapOverlay owner;

        public MarkerMinimapRenderer(WorkflowMinimapOverlay owner) => this.owner = owner;

        /// <inheritdoc />
        public void Render(WorkflowMinimapOverlay surface, MinimapDrawContext context)
            => owner.OnMinimapRendered(context);
    }

    // 与当前小地图共享同一滚动容器的表面；不匹配时退回独立小地图路径。
    private WorkflowSurfaceBehavior? BoundSurface
        => Surface is { } surface
           && string.Equals(surface.ScrollViewerId, ScrollViewerId, StringComparison.Ordinal)
            ? surface
            : null;

    // Core 的滚动读写口。视口在画布局部/逻辑滚动坐标里报告：物理滚动减去固定标尺预留，
    // 这样 Core 的 scroll − contentOffset 才得到真实世界视口矩形；滚动上限优先取表面模型。
    private sealed class RazorMinimapViewportHost : IMinimapViewportHost
    {
        private readonly WorkflowMinimapOverlay owner;

        public RazorMinimapViewportHost(WorkflowMinimapOverlay owner) => this.owner = owner;

        private double Reserve => owner.BoundSurface?.RulerReserve ?? 0d;

        public double ScrollOffsetX => owner.ScrollOffsetX - Reserve;

        public double ScrollOffsetY => owner.ScrollOffsetY - Reserve;

        public double ContentOffsetX => owner.ContentOffsetX;

        public double ContentOffsetY => owner.ContentOffsetY;

        public double ViewportWidth => owner.ViewportWidth;

        public double ViewportHeight => owner.ViewportHeight;

        public double ScrollableWidth
            => owner.BoundSurface is { } surface
                ? Math.Max(0d, surface.HorizontalMaximum - surface.RulerReserve)
                : owner._scrollableWidth;

        public double ScrollableHeight
            => owner.BoundSurface is { } surface
                ? Math.Max(0d, surface.VerticalMaximum - surface.RulerReserve)
                : owner._scrollableHeight;

        public void ApplyScroll(double x, double y)
        {
            // 经表面帧路落地：模型越界偏移、视口记账与 DOM 帧一致。独立小地图才退回直接滚。
            if (owner.BoundSurface is { } surface && surface.Tree is not null)
            {
                surface.ApplyMinimapScroll(x, y);
                return;
            }

            if (owner._module is null || string.IsNullOrWhiteSpace(owner.ScrollViewerId))
            {
                return;
            }

            _ = owner._module.InvokeVoidAsync("scrollToPosition", owner.ScrollViewerId, x, y);
        }
    }

    // Core 管线读写的指针状态；JS 在浏览器端握有指针捕获，这里同步 IsCaptured。
    private sealed class RazorMinimapInputHost : IMinimapInputHost
    {
        public (double X, double Y) PointerPosition { get; set; }

        public bool IsPressed { get; set; }

        public bool IsCaptured { get; private set; }

        public WorkflowBounds ClampRect { get; set; }

        public bool Capture()
        {
            IsCaptured = true;
            return true;
        }

        public void Release() => IsCaptured = false;
    }
}
