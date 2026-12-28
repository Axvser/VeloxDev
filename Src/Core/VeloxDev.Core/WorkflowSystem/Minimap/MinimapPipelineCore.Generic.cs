using System.Collections.Specialized;
using System.ComponentModel;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// The platform-neutral minimap state machine: it owns tree subscription, change tracking, dirty-flag
/// debouncing, content and viewport mapping, placement, viewport-block drag math, and the renderer call.
/// Adapters derive from it once and expose the closed type under the name their users see.
/// </summary>
/// <typeparam name="TSurface">The platform drawing surface.</typeparam>
/// <typeparam name="TRenderer">The platform renderer implementation.</typeparam>
/// <typeparam name="TViewport">The platform viewport implementation.</typeparam>
/// <typeparam name="TInput">The platform input implementation.</typeparam>
/// <remarks>
/// <para>
/// Node, link and viewport changes only set the dirty flag and raise <see cref="RenderRequested"/>; the
/// mapping and placement work runs once on the next <see cref="Render"/> or <see cref="Refresh"/>. That is
/// the debounce: a burst of property changes costs one mapping pass.
/// </para>
/// <para>
/// Tree notifications may arrive from any thread. The pipeline itself is not thread-safe: the adapter must
/// marshal <see cref="Invalidate"/> and render calls to the host thread, as it does for the surface.
/// </para>
/// </remarks>
public class MinimapPipelineCore<TSurface, TRenderer, TViewport, TInput>
    : MinimapHostCore<TSurface, TRenderer, TViewport, TInput>, IDisposable
    where TRenderer : class, IMinimapRenderer<TSurface>
    where TViewport : class, IMinimapViewportHost
    where TInput : class, IMinimapInputHost
{
    private readonly HashSet<INodeComponent> subscribedNodes = [];
    private readonly HashSet<ILinkComponent> subscribedLinks = [];
    // 单个节点变化的缓存：索引与节点顺序只在完整重建时换，单节点路径据此原地改写一项。
    private readonly HashSet<int> dirtyNodeIndices = [];
    private List<(double X, double Y, double W, double H)>? nodeRects;
    private Dictionary<INodeComponent, int>? nodeIndices;
    private List<INodeComponent>? nodeOrder;
    private List<WorkflowBounds>? nodeBounds;
    private List<WorkflowBounds>? mappedNodeBounds;
    private bool nodesDirty;
    private bool selectionDirty;
    private WorkflowSelection? observedSelection;
    private ITreeComponent? tree;
    private MinimapDrawContext? drawContext;
    private MinimapMetrics metrics;
    private bool dirty = true;
    private bool viewportDirty;
    private bool dragging;
    // 小地图拖拽期间把落点视口作为预取目标：每次指针移动更新目标并同步重算可见集，释放时清掉。
    private ITreeComponent? prefetchTree;
    private Viewport prefetchBaseViewport;
    private Viewport prefetchTargetViewport;
    private bool hasPrefetchTarget;
    private bool disposed;

    /// <summary>Composes the pipeline from its platform layers.</summary>
    /// <param name="renderer">The layer that draws one minimap pass.</param>
    /// <param name="viewport">The layer that reports and applies scroll state.</param>
    /// <param name="input">The layer that reports pointer state and owns capture.</param>
    /// <param name="metrics">The initial sizing and placement inputs; defaults to <see cref="MinimapMetrics.Default"/>.</param>
    /// <exception cref="ArgumentNullException">A required layer is <see langword="null"/>.</exception>
    public MinimapPipelineCore(
        TRenderer renderer,
        TViewport viewport,
        TInput input,
        MinimapMetrics? metrics = null)
        : base(renderer, viewport, input)
    {
        this.metrics = metrics ?? MinimapMetrics.Default;
    }

    /// <summary>Raised when a change made the cached geometry stale; the adapter translates it into its invalidate call.</summary>
    public event EventHandler? RenderRequested;

    /// <summary>Gets or sets the sizing and placement inputs; assigning a new value marks the geometry stale.</summary>
    public MinimapMetrics Metrics
    {
        get => metrics;
        set
        {
            if (metrics.Equals(value))
            {
                return;
            }

            metrics = value;
            dirty = true;
        }
    }

    /// <summary>Gets or sets whether a render pass draws anything. Hit-testing and drag math still work while hidden.</summary>
    public bool IsVisible { get; set; } = true;

    /// <summary>Gets or sets the tree the minimap renders; assigning unsubscribes the previous tree and subscribes the new one.</summary>
    public ITreeComponent? Tree
    {
        get => tree;
        set
        {
            if (ReferenceEquals(tree, value))
            {
                return;
            }

            EndPrefetch();
            UnsubscribeFromTree();
            tree = value;
            SubscribeToTree();
            Invalidate();
        }
    }

    /// <summary>Gets whether the cached mapping is stale and will be recomputed on the next <see cref="Refresh"/>.</summary>
    /// <remarks>A single-node or full invalidation reports <see langword="true"/>; a viewport-only invalidation does not, because the node mapping stays valid.</remarks>
    public bool IsDirty => dirty || nodesDirty || selectionDirty;

    /// <summary>Gets whether the viewport block is currently being dragged.</summary>
    public bool IsDragging => dragging;

    /// <summary>Gets the canvas-local bounds covering every node from the last mapping pass.</summary>
    public WorkflowBounds ContentBounds { get; private set; }

    /// <summary>Gets the canvas-local viewport rectangle from the last mapping pass.</summary>
    public WorkflowBounds ViewportBounds { get; private set; }

    /// <summary>Gets the geometry of the last mapping pass, or <see langword="null"/> when there is nothing to draw.</summary>
    public MinimapDrawContext? DrawContext => drawContext;

    /// <summary>Gets the number of node views currently tracked for change notifications.</summary>
    public int SubscribedNodeCount => subscribedNodes.Count;

    /// <summary>Gets the number of link views currently tracked for change notifications.</summary>
    public int SubscribedLinkCount => subscribedLinks.Count;

    /// <summary>
    /// Gets the placed minimap rectangle for the current <see cref="Metrics"/>: its top-right corner sits at
    /// the available corner, and its size is clamped to the free area and the minimum size.
    /// </summary>
    public WorkflowBounds MinimapRect
    {
        get => Metrics.Available.GetRect(Metrics.Width, Metrics.Height, Metrics.MinSize);
    }

    /// <summary>Marks the cached geometry stale and asks the adapter to schedule a render.</summary>
    public void Invalidate()
    {
        if (disposed)
        {
            return;
        }

        dirty = true;
        RenderRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Marks only the viewport rectangle stale and asks the adapter to schedule a render.
    /// </summary>
    /// <remarks>
    /// A scroll offset moves the viewport block but does not move, add or resize a node. Calling this instead of
    /// <see cref="Invalidate"/> keeps the cached node mapping and recomputes only the viewport rectangle, so a
    /// scroll tick no longer allocates one list per node.
    /// </remarks>
    public void InvalidateViewport()
    {
        if (disposed)
        {
            return;
        }

        viewportDirty = true;
        RenderRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Marks one node's cached rectangle stale and asks the adapter to schedule a render.
    /// </summary>
    /// <remarks>
    /// A node that moves or resizes changes one cached entry and the content bounds; every other node mapping is
    /// reused. When the node is unknown to the current mapping, when the cached content bounds are empty, or when a
    /// full rebuild is already pending, this falls back to <see cref="Invalidate"/> so the result is identical to a
    /// full refresh.
    /// </remarks>
    /// <param name="node">The node whose <see cref="INodeComponent.Anchor"/> or <see cref="INodeComponent.Size"/> changed.</param>
    public void InvalidateNode(INodeComponent node)
    {
        if (disposed)
        {
            return;
        }

        if (dirty || drawContext is null || nodeIndices is null || !nodeIndices.TryGetValue(node, out var index))
        {
            Invalidate();
            return;
        }

        dirtyNodeIndices.Add(index);
        nodesDirty = true;
        RenderRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Recomputes the cached mapping and viewport when any of them is stale; otherwise does nothing.</summary>
    public void Refresh()
    {
        if (disposed)
        {
            return;
        }

        if (dirty)
        {
            dirty = false;
            viewportDirty = false;
            nodesDirty = false;
            selectionDirty = false;
            dirtyNodeIndices.Clear();
            drawContext = BuildDrawContext();
            return;
        }

        if (selectionDirty)
        {
            selectionDirty = false;
            if (drawContext is not null)
            {
                UpdateSelection(drawContext);
            }
            else
            {
                dirty = true;
            }
        }

        if (nodesDirty)
        {
            nodesDirty = false;
            UpdateNodes();
        }

        if (!viewportDirty)
        {
            return;
        }

        viewportDirty = false;
        if (drawContext is not null)
        {
            UpdateViewport(drawContext);
        }
    }

    /// <summary>Refreshes the cached mapping and hands it to the renderer layer when the minimap is visible and has content.</summary>
    /// <param name="surface">The platform drawing surface for this pass.</param>
    public void Render(TSurface surface)
    {
        if (disposed || !IsVisible)
        {
            return;
        }

        Refresh();
        if (drawContext is null)
        {
            return;
        }

        Renderer.Render(surface, drawContext);
    }

    /// <summary>Tests whether an overlay-local point lies inside the interactive minimap rectangle.</summary>
    /// <param name="x">The overlay-local x coordinate.</param>
    /// <param name="y">The overlay-local y coordinate.</param>
    /// <returns><see langword="true"/> when the point is inside the minimap.</returns>
    public bool HitTest(double x, double y) => Contains(InteractionRect(), x, y);

    /// <summary>
    /// Starts a drag when the pointer is pressed inside the interactive rectangle: it centers the viewport on
    /// the pressed point, marks the drag active, and captures the pointer.
    /// </summary>
    /// <returns><see langword="true"/> when the press started a drag on the minimap.</returns>
    public bool PointerPressed()
    {
        if (disposed || dragging || !Input.IsPressed)
        {
            return false;
        }

        var (x, y) = Input.PointerPosition;
        if (!HitTest(x, y))
        {
            return false;
        }

        Refresh();
        NavigateTo(x, y);
        if (!Input.Capture())
        {
            // 捕获失败仍已完成这次跳转，但不能把预取目标留给一个收不到释放事件的拖拽。
            EndPrefetch();
            return true;
        }

        dragging = true;
        return true;
    }

    /// <summary>Navigates to the current pointer position while a drag is active; otherwise does nothing.</summary>
    public void PointerMoved()
    {
        if (disposed || !dragging)
        {
            return;
        }

        var (x, y) = Input.PointerPosition;
        NavigateTo(x, y);
    }

    /// <summary>Ends an active drag and releases the pointer.</summary>
    public void PointerReleased()
    {
        if (!dragging)
        {
            return;
        }

        dragging = false;
        EndPrefetch();
        Input.Release();
    }

    /// <summary>Ends an active drag without asking for capture again; use it when the platform already lost capture.</summary>
    public void PointerCaptureLost()
    {
        if (!dragging)
        {
            return;
        }

        dragging = false;
        EndPrefetch();
        Input.Release();
    }

    /// <summary>Stops tracking the tree and releases every subscription.</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        EndPrefetch();
        UnsubscribeFromTree();
        tree = null;
        drawContext = null;
        nodeRects = null;
        nodeIndices = null;
        nodeOrder = null;
        nodeBounds = null;
        mappedNodeBounds = null;
        dirtyNodeIndices.Clear();
        nodesDirty = false;
    }

    private WorkflowBounds InteractionRect()
    {
        var clamp = Input.ClampRect;
        return clamp.IsEmpty ? MinimapRect : clamp;
    }

    private static bool Contains(WorkflowBounds rect, double x, double y)
        => !rect.IsEmpty && x >= rect.Left && x <= rect.Right && y >= rect.Top && y <= rect.Bottom;

    private MinimapDrawContext? BuildDrawContext()
    {
        if (tree?.Nodes is null)
        {
            ContentBounds = default;
            ViewportBounds = default;
            selectionDirty = false;
            nodeRects = null;
            nodeIndices = null;
            nodeOrder = null;
            nodeBounds = null;
            mappedNodeBounds = null;
            return null;
        }

        var count = tree.Nodes.Count;
        // 三份索引缓存跨完整重建复用：它们不挂在 context 上，重用不会让外部看到被改写的旧上下文。
        var rects = nodeRects ??= new List<(double X, double Y, double W, double H)>(count);
        var index = nodeIndices ??= new Dictionary<INodeComponent, int>(count, WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        var order = nodeOrder ??= new List<INodeComponent>(count);
        rects.Clear();
        index.Clear();
        order.Clear();
        if (rects.Capacity < count) rects.Capacity = count;
        if (order.Capacity < count) order.Capacity = count;

        foreach (var node in tree.Nodes)
        {
            index[node] = rects.Count;
            order.Add(node);
            rects.Add((node.Anchor.Horizontal, node.Anchor.Vertical, node.Size.Width, node.Size.Height));
        }

        ContentBounds = WorkflowBounds.FromNodes(rects);

        var placement = MinimapRect;
        var mmW = Math.Max(1, placement.Width);
        var mmH = Math.Max(1, placement.Height);
        var pad = Math.Max(0, Metrics.Padding);
        var (ox, oy, sc) = WorkflowSurfaceMath.MinimapFit(
            ContentBounds.Width, ContentBounds.Height, mmW - pad * 2, mmH - pad * 2, pad);

        // 视口换算与 WPF 旧实现一致：scroll − contentOffset 得到画布局部坐标。
        var (viewportBounds, mappedViewport) = BuildViewport(ox, oy, sc, mmW, mmH);
        ViewportBounds = viewportBounds;
        var (selectionBounds, mappedSelection) = BuildSelection(ox, oy, sc, mmW, mmH);

        var nodes = new List<WorkflowBounds>(count);
        var mapped = new List<WorkflowBounds>(count);
        for (var i = 0; i < count; i++)
        {
            nodes.Add(default);
            mapped.Add(default);
        }

        nodeRects = rects;
        nodeIndices = index;
        nodeOrder = order;
        nodeBounds = nodes;
        mappedNodeBounds = mapped;

        if (ContentBounds.IsEmpty)
        {
            return null;
        }

        var minThumb = Math.Max(0, Metrics.MinimumThumbSize);
        for (var i = 0; i < count; i++)
        {
            MapNode(i, ox, oy, sc, minThumb);
        }

        return new MinimapDrawContext
        {
            Tree = tree,
            ContentBounds = ContentBounds,
            ViewportBounds = viewportBounds,
            SelectionBounds = selectionBounds,
            MappedSelection = mappedSelection,
            Nodes = nodes,
            MappedNodes = mapped,
            MappedViewport = mappedViewport,
            MinimapWidth = mmW,
            MinimapHeight = mmH,
            Padding = pad,
            OriginX = ox,
            OriginY = oy,
            Scale = sc,
            NodeCornerRadius = Math.Max(0, Metrics.NodeCornerRadius),
            MinimapCornerRadius = Math.Max(0, Metrics.MinimapCornerRadius),
            AvailableRight = Metrics.Available.Right,
            AvailableTop = Metrics.Available.Top,
            AvailableBottom = Metrics.Available.Bottom,
            MinimapMargin = Metrics.Available.Margin,
        };
    }

    private (WorkflowBounds Bounds, WorkflowBounds Mapped) BuildSelection(
        double ox, double oy, double sc, double mmW, double mmH)
    {
        var selection = observedSelection;
        if (selection is null || selection.Count < 2) return (default, default);
        var pad = Metrics.SelectionFramePadding > 0d ? Metrics.SelectionFramePadding : 12d;
        var bounds = selection.GetBounds(pad);
        if (bounds.IsEmpty) return (default, default);
        var (mx, my, mw, mh) = WorkflowSurfaceMath.MinimapViewportRect(
            ox, oy, sc,
            bounds.Horizontal, bounds.Vertical, bounds.Width, bounds.Height,
            ContentBounds.Left, ContentBounds.Top, mmW, mmH, minRectSize: 1d);
        return (WorkflowBounds.FromNode(bounds.Horizontal, bounds.Vertical, bounds.Width, bounds.Height),
            WorkflowBounds.FromNode(mx, my, mw, mh));
    }

    private void UpdateSelection(MinimapDrawContext context)
    {
        var (bounds, mapped) = BuildSelection(
            context.OriginX, context.OriginY, context.Scale, context.MinimapWidth, context.MinimapHeight);
        context.ApplySelection(bounds, mapped);
    }

    private (WorkflowBounds Bounds, WorkflowBounds Mapped) BuildViewport(
        double ox, double oy, double sc, double mmW, double mmH)
    {
        var vw = Math.Max(1, Viewport.ViewportWidth);
        var vh = Math.Max(1, Viewport.ViewportHeight);
        var bounds = WorkflowBounds.FromNode(
            WorkflowSurfaceMath.ToCanvasLocal(Viewport.ScrollOffsetX, Viewport.ContentOffsetX),
            WorkflowSurfaceMath.ToCanvasLocal(Viewport.ScrollOffsetY, Viewport.ContentOffsetY),
            vw, vh);

        if (bounds.IsEmpty)
        {
            return (bounds, default);
        }

        var (vx, vy, vwid, vhei) = WorkflowSurfaceMath.MinimapViewportRect(
            ox, oy, sc,
            bounds.Left, bounds.Top, bounds.Width, bounds.Height,
            ContentBounds.Left, ContentBounds.Top, mmW, mmH, minRectSize: 2d);
        return (bounds, WorkflowBounds.FromNode(vx, vy, vwid, vhei));
    }

    // 只换视口：节点列表、缩放与放置全部沿用上一趟，并就地改写同一个 context，不再每帧新建。
    private void UpdateViewport(MinimapDrawContext context)
    {
        var (bounds, mapped) = BuildViewport(
            context.OriginX, context.OriginY, context.Scale, context.MinimapWidth, context.MinimapHeight);
        ViewportBounds = bounds;
        context.ApplyViewport(bounds, mapped);
    }

    // 单节点路径：只重算脏掉的几项；包围盒变了才退化成完整重建（缩放/原点跟着变，整张映射都得重算）。
    private void UpdateNodes()
    {
        if (dirtyNodeIndices.Count == 0)
        {
            return;
        }

        if (drawContext is null || nodeRects is null || nodeOrder is null || nodeBounds is null || mappedNodeBounds is null)
        {
            dirtyNodeIndices.Clear();
            drawContext = BuildDrawContext();
            return;
        }

        foreach (var index in dirtyNodeIndices)
        {
            if ((uint)index >= (uint)nodeRects.Count)
            {
                continue;
            }

            var node = nodeOrder[index];
            nodeRects[index] = (node.Anchor.Horizontal, node.Anchor.Vertical, node.Size.Width, node.Size.Height);
        }

        // 手写并集循环：FromNodes 接 IEnumerable，传 List 会把结构体枚举器装箱。
        var bounds = default(WorkflowBounds);
        var firstRect = true;
        for (var index = 0; index < nodeRects.Count; index++)
        {
            var (nx, ny, nw, nh) = nodeRects[index];
            var rect = WorkflowBounds.FromNode(nx, ny, nw, nh);
            bounds = firstRect ? rect : WorkflowBounds.Union(bounds, rect);
            firstRect = false;
        }

        if (!SameBounds(bounds, ContentBounds))
        {
            dirtyNodeIndices.Clear();
            drawContext = BuildDrawContext();
            return;
        }

        var context = drawContext;
        var minThumb = Math.Max(0, Metrics.MinimumThumbSize);
        foreach (var index in dirtyNodeIndices)
        {
            if ((uint)index >= (uint)nodeRects.Count)
            {
                continue;
            }

            MapNode(index, context.OriginX, context.OriginY, context.Scale, minThumb);
        }

        dirtyNodeIndices.Clear();
    }

    private void MapNode(int index, double ox, double oy, double sc, double minThumb)
    {
        var (nx, ny, nw, nh) = nodeRects![index];
        nodeBounds![index] = WorkflowBounds.FromNode(nx, ny, nw, nh);
        var (l, t) = WorkflowSurfaceMath.MinimapLocal(
            nx, ny, ContentBounds.Left, ContentBounds.Top, ox, oy, sc);
        mappedNodeBounds![index] = WorkflowBounds.FromNode(
            l, t,
            WorkflowSurfaceMath.MinThumbSize(nw, sc, minThumb),
            WorkflowSurfaceMath.MinThumbSize(nh, sc, minThumb));
    }

    private static bool SameBounds(WorkflowBounds a, WorkflowBounds b)
        => a.Left == b.Left && a.Top == b.Top && a.Width == b.Width && a.Height == b.Height;

    private void NavigateTo(double overlayX, double overlayY)
    {
        var context = drawContext;
        if (context is null || tree?.Layout is not { } layout)
        {
            return;
        }

        var rect = MinimapRect;
        var mmX = overlayX - rect.Left;
        var mmY = overlayY - rect.Top;
        if (context.Scale <= 0d)
        {
            return;
        }

        var (wcx, wcy) = WorkflowSurfaceMath.MinimapToCanvasLocal(
            mmX, mmY, context.OriginX, context.OriginY, context.Scale,
            ContentBounds.Left, ContentBounds.Top);
        var (scrollX, scrollY) = WorkflowSurfaceMath.MinimapToScroll(
            wcx, wcy, Viewport.ViewportWidth, Viewport.ViewportHeight,
            Viewport.ContentOffsetX, Viewport.ContentOffsetY);

        var maxH = Math.Max(0, Viewport.ScrollableWidth);
        var maxV = Math.Max(0, Viewport.ScrollableHeight);
        scrollX = WorkflowSurfaceMath.ClampScrollOffset(scrollX, maxH, layout, horizontal: true);
        scrollY = WorkflowSurfaceMath.ClampScrollOffset(scrollY, maxV, layout, horizontal: false);

        var appliedX = WorkflowSurfaceMath.ClampValue(scrollX, 0, maxH);
        var appliedY = WorkflowSurfaceMath.ClampValue(scrollY, 0, maxV);

        var baseViewport = CurrentPrefetchViewport();
        var targetX = WorkflowSurfaceMath.ToCanvasLocal(appliedX, Viewport.ContentOffsetX);
        var targetY = WorkflowSurfaceMath.ToCanvasLocal(appliedY, Viewport.ContentOffsetY);
        if (IsFinite(targetX) && IsFinite(targetY))
        {
            var targetViewport = new Viewport(targetX, targetY, baseViewport.Width, baseViewport.Height);
            if (targetViewport.Equals(baseViewport))
            {
                // 点在当前视口上不产生预取并集；同时清掉上一次遗留的落点目标。
                if (hasPrefetchTarget)
                {
                    prefetchTargetViewport = baseViewport;
                    EndPrefetch();
                }
            }
            else
            {
                tree.RequestVirtualizePrefetch(baseViewport, targetViewport);
                prefetchTree = tree;
                prefetchBaseViewport = baseViewport;
                prefetchTargetViewport = targetViewport;
                hasPrefetchTarget = true;
            }
        }

        Viewport.ApplyScroll(appliedX, appliedY);
    }

    private Viewport CurrentPrefetchViewport()
    {
        var width = Viewport.ViewportWidth;
        var height = Viewport.ViewportHeight;
        if (!IsFinite(width) || width <= 0d)
        {
            width = prefetchBaseViewport.Width;
        }

        if (!IsFinite(height) || height <= 0d)
        {
            height = prefetchBaseViewport.Height;
        }

        width = Math.Max(1d, width);
        height = Math.Max(1d, height);

        var scrollX = Viewport.ScrollOffsetX;
        var scrollY = Viewport.ScrollOffsetY;
        if (!IsFinite(scrollX) || !IsFinite(scrollY))
        {
            return prefetchBaseViewport.IsEmpty
                ? new Viewport(0d, 0d, width, height)
                : prefetchBaseViewport;
        }

        var localX = WorkflowSurfaceMath.ToCanvasLocal(scrollX, Viewport.ContentOffsetX);
        var localY = WorkflowSurfaceMath.ToCanvasLocal(scrollY, Viewport.ContentOffsetY);
        if (!IsFinite(localX) || !IsFinite(localY))
        {
            return prefetchBaseViewport.IsEmpty
                ? new Viewport(0d, 0d, width, height)
                : prefetchBaseViewport;
        }

        return new Viewport(localX, localY, width, height);
    }

    private static bool IsFinite(double value)
        => !double.IsNaN(value) && !double.IsInfinity(value);

    private void EndPrefetch()
    {
        if (!hasPrefetchTarget)
        {
            return;
        }

        hasPrefetchTarget = false;
        var activeTree = prefetchTree;
        prefetchTree = null;
        var landingViewport = prefetchTargetViewport.IsEmpty
            ? CurrentPrefetchViewport()
            : prefetchTargetViewport;
        prefetchTargetViewport = default;
        if (activeTree is not null)
        {
            // 用最后一次写入的落点做清除基准：平台滚动偏移可能下一帧才提交，读 CurrentPrefetchViewport 会拿到旧值。
            activeTree.ClearVirtualizePrefetch(landingViewport);
        }
    }

    // ── 树订阅 ────────────────────────────────────────────────────────────────

    private void SubscribeToTree()
    {
        if (tree is null)
        {
            return;
        }

        if (tree.Nodes is INotifyCollectionChanged nodes)
        {
            nodes.CollectionChanged += OnNodesChanged;
            foreach (var node in tree.Nodes)
            {
                SubscribeNode(node);
            }
        }

        if (tree.Links is INotifyCollectionChanged links)
        {
            links.CollectionChanged += OnLinksChanged;
            foreach (var link in tree.Links)
            {
                SubscribeLink(link);
            }
        }

        observedSelection = WorkflowSelection.For(tree);
        observedSelection.Changed += OnSelectionChanged;
        observedSelection.BoundsChanged += OnSelectionBoundsChanged;
        selectionDirty = true;
    }

    private void UnsubscribeFromTree()
    {
        if (tree is not null)
        {
            if (tree.Nodes is INotifyCollectionChanged nodes)
            {
                nodes.CollectionChanged -= OnNodesChanged;
            }

            if (tree.Links is INotifyCollectionChanged links)
            {
                links.CollectionChanged -= OnLinksChanged;
            }
        }

        foreach (var node in subscribedNodes)
        {
            if (node is INotifyPropertyChanged notifier)
            {
                notifier.PropertyChanged -= OnNodePropertyChanged;
            }
        }

        subscribedNodes.Clear();

        foreach (var link in subscribedLinks)
        {
            UnsubscribeLinkSlots(link);
        }

        subscribedLinks.Clear();

        if (observedSelection is not null)
        {
            observedSelection.Changed -= OnSelectionChanged;
            observedSelection.BoundsChanged -= OnSelectionBoundsChanged;
            observedSelection = null;
        }

        selectionDirty = false;
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (disposed) return;
        selectionDirty = true;
        RenderRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnSelectionBoundsChanged(object? sender, EventArgs e)
    {
        if (disposed) return;
        selectionDirty = true;
        RenderRequested?.Invoke(this, EventArgs.Empty);
    }

    private void SubscribeNode(INodeComponent node)
    {
        if (subscribedNodes.Add(node) && node is INotifyPropertyChanged notifier)
        {
            notifier.PropertyChanged += OnNodePropertyChanged;
        }
    }

    private void UnsubscribeNode(INodeComponent node)
    {
        if (subscribedNodes.Remove(node) && node is INotifyPropertyChanged notifier)
        {
            notifier.PropertyChanged -= OnNodePropertyChanged;
        }
    }

    private void SubscribeLink(ILinkComponent link)
    {
        if (!subscribedLinks.Add(link))
        {
            return;
        }

        if (link.Sender is INotifyPropertyChanged sender)
        {
            sender.PropertyChanged += OnSlotPropertyChanged;
        }

        if (link.Receiver is INotifyPropertyChanged receiver)
        {
            receiver.PropertyChanged += OnSlotPropertyChanged;
        }
    }

    private void UnsubscribeLink(ILinkComponent link)
    {
        if (subscribedLinks.Remove(link))
        {
            UnsubscribeLinkSlots(link);
        }
    }

    private void UnsubscribeLinkSlots(ILinkComponent link)
    {
        if (link.Sender is INotifyPropertyChanged sender)
        {
            sender.PropertyChanged -= OnSlotPropertyChanged;
        }

        if (link.Receiver is INotifyPropertyChanged receiver)
        {
            receiver.PropertyChanged -= OnSlotPropertyChanged;
        }
    }

    private void OnNodesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var node in subscribedNodes.ToArray())
            {
                UnsubscribeNode(node);
            }

            if (tree?.Nodes is not null)
            {
                foreach (var node in tree.Nodes)
                {
                    SubscribeNode(node);
                }
            }
        }
        else
        {
            if (e.NewItems is not null)
            {
                foreach (var item in e.NewItems)
                {
                    if (item is INodeComponent node)
                    {
                        SubscribeNode(node);
                    }
                }
            }

            if (e.OldItems is not null)
            {
                foreach (var item in e.OldItems)
                {
                    if (item is INodeComponent node)
                    {
                        UnsubscribeNode(node);
                    }
                }
            }
        }

        Invalidate();
    }

    private void OnLinksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var link in subscribedLinks.ToArray())
            {
                UnsubscribeLink(link);
            }

            if (tree?.Links is not null)
            {
                foreach (var link in tree.Links)
                {
                    SubscribeLink(link);
                }
            }
        }
        else
        {
            if (e.NewItems is not null)
            {
                foreach (var item in e.NewItems)
                {
                    if (item is ILinkComponent link)
                    {
                        SubscribeLink(link);
                    }
                }
            }

            if (e.OldItems is not null)
            {
                foreach (var item in e.OldItems)
                {
                    if (item is ILinkComponent link)
                    {
                        UnsubscribeLink(link);
                    }
                }
            }
        }

        Invalidate();
    }

    private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(INodeComponent.Anchor) or nameof(INodeComponent.Size))
        {
            if (sender is INodeComponent node)
            {
                InvalidateNode(node);
            }
            else
            {
                Invalidate();
            }
        }
    }

    private void OnSlotPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ISlotComponent.Anchor))
        {
            Invalidate();
        }
    }
}
