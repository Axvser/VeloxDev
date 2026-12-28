using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>Attaches spatial indexing and virtualization to a workflow tree, driven by its viewport.</summary>
public static class WorkflowSpatialEx
{
    private static readonly ConditionalWeakTable<object, WorkflowSpatialManager> SpatialManagers = new();
    private static readonly ConditionalWeakTable<object, object> Observables = new();
    // 重入守卫 + 跨线程最新值：同一线程的嵌套调用沿用「外层趟赢」；别的线程的调用只更新 Pending，
    // 由持有者跑完再补一趟。直接丢弃跨线程调用会让可见集停在旧 viewport。
    private static readonly ConditionalWeakTable<object, VirtualizeState> VirtualizeStates = new();
    // Per-tree visible-region correction: an external surface can account for a floating ruler /
    // scale band that overlays a strip of the canvas (top/left by default) whose thickness the
    // Viewport does not know about. The inset is applied ONLY to the virtualization query bounds
    // (never to the authoritative Viewport property or to rendering), so nodes near the ruler's
    // inner-facing edge are not culled a ruler-thickness too early.
    private static readonly ConditionalWeakTable<object, VirtualizeInsets> Insets = new();
    private static readonly ConditionalWeakTable<object, VirtualizationPrefetchState> PrefetchStates = new();
    // 两张 CWT 的首次启用是 check-then-act；inset 的四个 double 是一组状态。各用一把门串起来。
    private static readonly object MapGate = new();
    private static readonly object InsetGate = new();

    /// <summary>
    /// Enables spatial virtualization for the specified workflow tree view model by creating or retrieving a spatial
    /// hash map with the given cell size.
    /// </summary>
    /// 
    /// <remarks>
    /// If a spatial hash map has already been created for the specified workflow tree view model,
    /// the existing map is returned instead of creating a new one.
    /// </remarks>
    /// 
    /// <param name="tree">
    /// The workflow tree view model for which to enable virtualization. This parameter cannot be null.
    /// </param>
    /// 
    /// <param name="cellSize">
    /// The size of each cell in the spatial hash map, which determines the granularity of virtualization. Must be a
    /// positive value.
    /// </param>
    /// 
    /// <param name="observable">
    /// The observable collection that will be used to track the visible nodes and links.
    /// </param>
    public static int EnableMap<T>(this ITreeComponent tree, double cellSize, T observable)
        where T : Collection<IWorkflowComponent>, INotifyCollectionChanged
    {
        if (cellSize <= 0)
        {
            return -1;
        }

        lock (MapGate)
        {
            if (SpatialManagers.TryGetValue(tree, out _) && Observables.TryGetValue(tree, out _))
            {
                return 0;
            }

            var manager = new WorkflowSpatialManager(tree, cellSize);
            SpatialManagers.Add(tree, manager);
            try
            {
                Observables.Add(tree, observable);
                observable.Clear();
                observable.Add(tree.VirtualLink);
            }
            catch
            {
                // 两个表必须同进同退：只留下 manager 的话，下一次 EnableMap 会在 Add 上永久失败。
                Observables.Remove(tree);
                SpatialManagers.Remove(tree);
                manager.Dispose();
                throw;
            }

            return 1;
        }
    }

    /// <summary>
    /// Updates the specified observable collection to reflect the nodes and links visible within the given viewport of
    /// the workflow tree, adding or removing items as necessary to match the current visible state.
    /// </summary>
    /// 
    /// <remarks>
    /// This method is intended for use in scenarios where large workflow trees require efficient UI
    /// virtualization. It ensures that only the nodes and links visible in the current viewport are present in the
    /// observable collection, optimizing performance and memory usage. The observable collection is updated in-place,
    /// and callers should ensure that it is properly bound to any UI components that depend on its contents.
    /// </remarks>
    /// 
    /// <param name="tree">
    /// The workflow tree view model that provides the spatial context and link mapping for virtualization.
    /// </param>
    /// 
    /// <param name="viewport">
    /// The viewport defining the visible area of the workflow tree. Determines which nodes and links should be present
    /// in the observable collection. A viewport with zero or negative width or height is a no-op.
    /// </param>
    ///
    /// <exception cref="ArgumentNullException">
    /// Thrown if the spatial map has not been enabled for the workflow tree.
    /// Use <see cref="EnableMap{T}(ITreeComponent, double, T)"/> to enable spatial indexing first.
    /// </exception>
    ///
    public static void Virtualize(this ITreeComponent tree, Viewport viewport)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0)
            return;

        var state = VirtualizeStates.GetValue(tree, static _ => new VirtualizeState());
        var threadId = Environment.CurrentManagedThreadId;

        lock (state)
        {
            // 同线程嵌套：外层趟已经会算到最终状态。
            if (state.OwnerThreadId == threadId) return;

            if (state.OwnerThreadId != 0)
            {
                // 别的线程正在跑：只留最新一次，由持有者补跑。
                state.Pending = viewport;
                return;
            }

            state.OwnerThreadId = threadId;
        }

        try
        {
            var current = viewport;
            while (true)
            {
                VirtualizeCore(tree, current);

                lock (state)
                {
                    if (state.Pending is not { } pending)
                    {
                        state.OwnerThreadId = 0;
                        return;
                    }

                    current = pending;
                    state.Pending = null;
                }
            }
        }
        catch
        {
            lock (state)
            {
                state.OwnerThreadId = 0;
                state.Pending = null;
            }
            throw;
        }
    }

    private static void VirtualizeCore(ITreeComponent tree, Viewport viewport)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0)
            return;

        if (!SpatialManagers.TryGetValue(tree, out var manager) ||
            !Observables.TryGetValue(tree, out var collection) ||
            collection is not Collection<IWorkflowComponent> observable)
        {
            throw new ArgumentNullException(
                "The workflow must first successfully enable the spatial map before it can be virtualized.");
        }

        // Visible-region correction: inflate the query bounds by the externally set inset (e.g. the
        // floating ruler band thickness on an edge) WITHOUT touching the authoritative Viewport
        // property or any rendering — nodes near the ruler's inner-facing edge are then only culled
        // once they leave the (corrected) visible region, not a ruler-thickness earlier.
        // 四个 double 是一组状态：SetVirtualizeInset 可能正在改另一组，锁内拷成局部量再算。
        double insetLeft = 0d, insetTop = 0d, insetRight = 0d, insetBottom = 0d;
        lock (InsetGate)
        {
            if (Insets.TryGetValue(tree, out var inset) && inset is not null)
            {
                insetLeft = inset.Left;
                insetTop = inset.Top;
                insetRight = inset.Right;
                insetBottom = inset.Bottom;
            }
        }

        var prefetch = PrefetchStates.TryGetValue(tree, out var prefetchState)
            ? prefetchState.Current
            : VirtualizationPrefetchSnapshot.Empty;
        var range = prefetch.Range;
        var expandLeft = Math.Max(0d, insetLeft) + range;
        var expandTop = Math.Max(0d, insetTop) + range;
        var expandRight = Math.Max(0d, insetRight) + range;
        var expandBottom = Math.Max(0d, insetBottom) + range;

        // 每趟都发生，缓冲按树复用：重建集合/迭代器的分配比可见集本身还贵。
        var scratch = manager.Scratch;

        // 1-3. Query each region separately and merge the results. Prefetch regions can be far apart
        // (current viewport vs. a minimap landing target), so they must not be unioned into one giant
        // bounding rectangle; only the items they actually contain are merged.
        var visibleNodes = scratch.VisibleNodes;
        var allAgentBounds = scratch.AllAgentBounds;
        var allPairs = scratch.AllPairs;
        visibleNodes.Clear();
        allAgentBounds.Clear();
        allPairs.Clear();

        CollectRegion(manager, scratch, Expand(viewport, expandLeft, expandTop, expandRight, expandBottom));

        if (prefetch.HasTarget)
        {
            if (!prefetch.BaseViewport.IsEmpty && !prefetch.BaseViewport.Equals(viewport))
            {
                CollectRegion(manager, scratch, Expand(
                    prefetch.BaseViewport, expandLeft, expandTop, expandRight, expandBottom));
            }

            if (!prefetch.TargetViewport.IsEmpty && !prefetch.TargetViewport.Equals(viewport))
            {
                CollectRegion(manager, scratch, Expand(
                    prefetch.TargetViewport, expandLeft, expandTop, expandRight, expandBottom));
            }
        }

        // 4. Build desired items: VirtualLink + all nodes + all links, in one pass
        var desiredItems = scratch.DesiredItems;
        var desiredSet = scratch.DesiredSet;
        desiredItems.Clear();
        desiredSet.Clear();
        desiredItems.Add(tree.VirtualLink);
        desiredSet.Add(tree.VirtualLink);

        foreach (var node in visibleNodes)
            AddDesiredItem(desiredItems, desiredSet, node);

        foreach (var pair in allAgentBounds)
        {
            if (manager.TryGetLink(pair, out var link))
                AddDesiredItem(desiredItems, desiredSet, link);
        }

        // 5. Remove stale items from observable（倒序按下标删，避免 OfType().ToArray() 快照）
        for (var index = observable.Count - 1; index >= 0; index--)
        {
            if (!desiredSet.Contains(observable[index]))
                observable.RemoveAt(index);
        }

        // 6. Add desired items (nodes + links, no deferral)
        //    existing 用默认比较器，与 ObservableCollection.Contains 的语义一致。
        var existing = scratch.ExistingItems;
        existing.Clear();
        for (var index = 0; index < observable.Count; index++)
            existing.Add(observable[index]);

        foreach (var item in desiredItems)
        {
            if (existing.Add(item))
                observable.Add(item);
        }
    }

    /// <summary>
    /// Removes the specified workflow tree from both spatial maps and observables.
    /// </summary>
    /// 
    /// <remarks>
    /// Use this method to efficiently clear a workflow tree from both spatial maps and observables.
    /// The return value can be used to determine which removals succeeded.
    /// </remarks>
    /// 
    /// <param name="tree">
    /// The workflow tree view model to be removed from spatial maps and observables. Cannot be null.
    /// </param>
    public static int ClearMap(this ITreeComponent tree)
    {
        var r1 = 2;
        var r2 = 8;

        lock (MapGate)
        {
            if (SpatialManagers.TryGetValue(tree, out var manager))
            {
                manager.Dispose();
                r1 = SpatialManagers.Remove(tree) ? 1 : 2;
            }

            if (Observables.TryGetValue(tree, out var _observable) && _observable is Collection<IWorkflowComponent> observable)
            {
                observable.Remove(tree.VirtualLink);
                r2 = Observables.Remove(tree) ? 4 : 8;
            }

            // 外挂状态跟着树一起清：否则重新 EnableMap 的树会继承旧的 inset 与重入状态。
            lock (InsetGate) Insets.Remove(tree);
            VirtualizeStates.Remove(tree);
            PrefetchStates.Remove(tree);
        }

        return r1 | r2;
    }

    /// <summary>
    /// Sets an external visible-region correction for virtualization: an amount to inflate the query
    /// bounds on each edge when computing which nodes are visible, so overlays that occupy a strip of
    /// the canvas (a floating ruler / scale band on the top/left edges) do not cause nodes to be culled
    /// early on the edge facing the canvas interior.
    ///
    /// The authoritative <see cref="Viewport"/> property is never changed and rendering is untouched;
    /// the inset is read only inside <see cref="Virtualize"/> when the visible set is computed. Callers
    /// (surfaces/adapters) should set it from the ruler band's actual thickness on the occupied edges.
    /// </summary>
    public static void SetVirtualizeInset(this ITreeComponent tree,
        double left = 0d, double top = 0d, double right = 0d, double bottom = 0d)
    {
        // Called on every surface pass, so keep it allocation-free and change-detecting: after the
        // first call the CWT entry persists (never re-inserted); when the four sides are unchanged
        // (the common case — a static ruler band) this does nothing but one cheap lookup + compares.
        left = Math.Max(0, left);
        top = Math.Max(0, top);
        right = Math.Max(0, right);
        bottom = Math.Max(0, bottom);

        lock (InsetGate)
        {
            if (!Insets.TryGetValue(tree, out var inset))
            {
                inset = new VirtualizeInsets { Left = left, Top = top, Right = right, Bottom = bottom };
                Insets.Add(tree, inset);
                return;
            }

            if (inset.Left == left && inset.Top == top && inset.Right == right && inset.Bottom == bottom)
            {
                return;
            }

            inset.Left = left;
            inset.Top = top;
            inset.Right = right;
            inset.Bottom = bottom;
        }
    }

    /// <summary>
    /// Sets the static prefetch range, in canvas units, added around every virtualization query region.
    /// </summary>
    /// <remarks>
    /// A range of zero disables the static expansion. Explicit pan/minimap prefetch targets still widen the
    /// specific regions requested through <see cref="RequestVirtualizePrefetch"/> and
    /// <see cref="PrepareVirtualizePanPrefetch"/>.
    /// </remarks>
    /// <param name="tree">The tree whose virtualization query is widened.</param>
    /// <param name="range">The distance added on each side; values below zero are treated as zero; zero disables it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    public static void SetVirtualizePrefetch(this ITreeComponent tree, double range)
    {
        if (tree is null)
            throw new ArgumentNullException(nameof(tree));

        var state = PrefetchStates.GetValue(tree, static _ => new VirtualizationPrefetchState());
        state.SetRange(range);
    }

    /// <summary>
    /// Marks a future viewport as a prefetch target and runs the prefetch pass synchronously.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The visible set covers both <paramref name="baseViewport"/> and <paramref name="targetViewport"/> so the
    /// currently displayed content stays materialized while the destination is prepared. The target stays active
    /// until <see cref="ClearVirtualizePrefetch"/> is called.
    /// </para>
    /// <para>
    /// Requests may arrive concurrently with frame-loop metadata updates; the latest metadata snapshot wins and a
    /// request made during an active pass runs one follow-up pass after the current one finishes.
    /// </para>
    /// </remarks>
    /// <param name="tree">The tree to virtualize.</param>
    /// <param name="baseViewport">The viewport currently displayed by the surface.</param>
    /// <param name="targetViewport">The viewport to pre-materialize.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    public static void RequestVirtualizePrefetch(
        this ITreeComponent tree,
        Viewport baseViewport,
        Viewport targetViewport)
    {
        if (tree is null)
            throw new ArgumentNullException(nameof(tree));

        if (!HasSpatialMap(tree))
            return;

        var state = PrefetchStates.GetValue(tree, static _ => new VirtualizationPrefetchState());
        state.RequestTarget(tree, baseViewport, targetViewport);
    }

    /// <summary>
    /// Sets a prefetch target without running a pass; the next virtualization pass includes it.
    /// </summary>
    /// <remarks>
    /// Used for continuous canvas pan updates where the caller updates the authoritative viewport immediately
    /// afterwards. The target stays active until <see cref="ClearVirtualizePrefetch"/> is called.
    /// </remarks>
    /// <param name="tree">The tree whose next pass should also cover the target.</param>
    /// <param name="targetViewport">The viewport to pre-materialize; an empty viewport clears the target.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    public static void SetVirtualizePrefetchTarget(this ITreeComponent tree, Viewport targetViewport)
    {
        if (tree is null)
            throw new ArgumentNullException(nameof(tree));

        if (!HasSpatialMap(tree))
            return;

        var state = PrefetchStates.GetValue(tree, static _ => new VirtualizationPrefetchState());
        state.SetTarget(targetViewport);
    }

    /// <summary>
    /// Updates the prefetch target for a canvas pan from the current scroll position and visible size.
    /// </summary>
    /// <remarks>
    /// The target is the current viewport shifted along the movement direction by
    /// <see cref="WorkflowSurfaceMath.PanPrefetchAheadFraction"/> of the viewport size. Call this before pushing
    /// the new viewport so the resulting pass covers both; no pass runs here.
    /// </remarks>
    /// <param name="tree">The tree whose pan prefetch target is updated.</param>
    /// <param name="scrollX">The new horizontal scroll offset.</param>
    /// <param name="scrollY">The new vertical scroll offset.</param>
    /// <param name="viewportWidth">The visible viewport width.</param>
    /// <param name="viewportHeight">The visible viewport height.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    public static void PrepareVirtualizePanPrefetch(
        this ITreeComponent tree,
        double scrollX,
        double scrollY,
        double viewportWidth,
        double viewportHeight)
    {
        if (tree is null)
            throw new ArgumentNullException(nameof(tree));

        if (!HasSpatialMap(tree)
            || !IsFinite(scrollX) || !IsFinite(scrollY)
            || !IsFinite(viewportWidth) || !IsFinite(viewportHeight)
            || viewportWidth <= 0d || viewportHeight <= 0d)
        {
            return;
        }

        var layout = tree.Layout;
        var current = new Viewport(
            WorkflowSurfaceMath.ToCanvasLocal(scrollX, layout.ActualOffset.Horizontal),
            WorkflowSurfaceMath.ToCanvasLocal(scrollY, layout.ActualOffset.Vertical),
            viewportWidth,
            viewportHeight);
        var state = PrefetchStates.GetValue(tree, static _ => new VirtualizationPrefetchState());
        state.SetTarget(WorkflowSurfaceMath.PanPrefetchViewport(current, tree.GetHelper().Viewport));
    }

    /// <summary>
    /// Clears the prefetch target and runs a pass for <paramref name="baseViewport"/> synchronously.
    /// </summary>
    /// <param name="tree">The tree whose prefetch target is cleared.</param>
    /// <param name="baseViewport">The viewport to keep materialized after the target is released.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    public static void ClearVirtualizePrefetch(this ITreeComponent tree, Viewport baseViewport)
    {
        if (tree is null)
            throw new ArgumentNullException(nameof(tree));

        if (!HasSpatialMap(tree))
            return;

        var state = PrefetchStates.GetValue(tree, static _ => new VirtualizationPrefetchState());
        state.ClearTarget(tree, baseViewport);
    }

    private static bool HasSpatialMap(ITreeComponent tree)
        => SpatialManagers.TryGetValue(tree, out _) && Observables.TryGetValue(tree, out _);

    private static bool IsFinite(double value)
        => !double.IsNaN(value) && !double.IsInfinity(value);

    private static Viewport Expand(
        Viewport viewport,
        double left,
        double top,
        double right,
        double bottom)
    {
        if (viewport.IsEmpty)
            return default;

        if (left <= 0d && top <= 0d && right <= 0d && bottom <= 0d)
            return viewport;

        return new Viewport(
            viewport.Horizontal - left,
            viewport.Vertical - top,
            viewport.Width + left + right,
            viewport.Height + top + bottom);
    }

    private static void CollectRegion(
        WorkflowSpatialManager manager,
        VirtualizationScratch scratch,
        Viewport query)
    {
        if (query.Width <= 0d || query.Height <= 0d)
            return;

        // Query AgentBounds
        // E.g. A visible → A↔B brought in → B↔C, B↔D, B↔E also included
        // so that when B becomes fully visible, all its connections are ready
        // without flicker.
        var agentBounds = manager.CollectAgentBounds(query, expansionDepth: 1);
        for (var index = 0; index < agentBounds.Count; index++)
        {
            var pair = agentBounds[index];
            scratch.VisibleNodes.Add(pair.NodeA);
            scratch.VisibleNodes.Add(pair.NodeB);
            if (scratch.AllPairs.Add(pair))
                scratch.AllAgentBounds.Add(pair);
        }

        // Also collect individually visible nodes (isolated nodes with no links)
        var providers = manager.CollectNodeProviders(query);
        for (var index = 0; index < providers.Count; index++)
            scratch.VisibleNodes.Add(providers[index].Node);
    }

    /// <summary>
    /// Selects and returns all workflow nodes that intersect with the specified viewport.
    /// This method leverages the spatial hash map for efficient spatial queries, allowing
    /// for optimized retrieval of nodes within a given rectangular area.
    /// </summary>
    /// 
    /// <param name="viewport">
    /// The rectangular region to query for intersecting nodes.
    /// Defined by its left (X), top (Y), width, and height coordinates.
    /// A viewport with zero or negative width or height yields an empty sequence.
    /// </param>
    ///
    /// <returns>
    /// An enumerable collection of <see cref="INodeComponent"/> instances
    /// that intersect with the specified viewport.
    /// </returns>
    ///
    /// <exception cref="ArgumentNullException">
    /// Thrown if the spatial map has not been enabled for the workflow tree.
    /// Use <see cref="EnableMap{T}(ITreeComponent, double, T)"/> to enable spatial indexing first.
    /// </exception>
    ///
    public static IEnumerable<INodeComponent> QueryNodes(this ITreeComponent tree, Viewport viewport)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0)
            return [];

        if (!SpatialManagers.TryGetValue(tree, out var manager))
            throw new ArgumentNullException(nameof(tree),
                "The workflow must first successfully enable the spatial map before it can be selected.");

        return manager.QueryNodes(viewport);
    }

    /// <summary>
    /// Selects every node inside the rectangle the two points describe.
    /// </summary>
    ///
    /// <param name="tree">
    /// The tree to search. Its spatial map must already be enabled — see
    /// <see cref="EnableMap{T}(ITreeComponent, double, T)"/>.
    /// </param>
    ///
    /// <param name="from">
    /// One corner of the rectangle, in the frame <see cref="INodeComponent.Anchor"/> is read in.
    /// </param>
    ///
    /// <param name="to">The opposite corner, in the same frame.</param>
    ///
    /// <returns>
    /// The intersecting nodes, materialized: a selection is a result to keep, not a query to run again.
    /// </returns>
    ///
    /// <remarks>
    /// <para>
    /// The two corners may be given in either order, and a drag that never moved describes no area —
    /// that yields an empty selection rather than an error, matching what the viewport overload does
    /// with a zero-sized viewport.
    /// </para>
    ///
    /// <para>
    /// The frame is the one <see cref="QueryNodes(ITreeComponent, Viewport)"/> queries in. A node's
    /// <see cref="INodeComponent.Anchor"/> getter returns that frame, and
    /// <see cref="WorkflowSurfaceMath.ToCanvasLocalAnchor(double, double, int, CanvasLayout)"/> produces a point in
    /// it from a pointer position — so a marquee built from two routed pointer positions needs no
    /// scaling of its own. Multiplying by <see cref="CanvasLayout.Scale"/> here would size the rectangle
    /// wrongly everywhere except at 100% zoom. (Writing a node's <c>Anchor</c> is the other direction and
    /// does want that factor: the setter stores what the getter divides.)
    /// </para>
    /// </remarks>
    ///
    /// <seealso cref="QueryNodes(ITreeComponent, Viewport)"/>
    public static IReadOnlyList<INodeComponent> QueryNodes(
        this ITreeComponent tree,
        Anchor from,
        Anchor to)
    {
        if (tree is null)
            throw new ArgumentNullException(nameof(tree));

        if (from is null)
            throw new ArgumentNullException(nameof(from));

        if (to is null)
            throw new ArgumentNullException(nameof(to));

        var left = Math.Min(from.Horizontal, to.Horizontal);
        var top = Math.Min(from.Vertical, to.Vertical);
        var width = Math.Abs(to.Horizontal - from.Horizontal);
        var height = Math.Abs(to.Vertical - from.Vertical);

        return [.. tree.QueryNodes(new Viewport(left, top, width, height))];
    }

    private static void AddDesiredItem(List<IWorkflowComponent> desiredItems, HashSet<IWorkflowComponent> desiredSet, IWorkflowComponent item)
    {
        if (desiredSet.Add(item))
        {
            desiredItems.Add(item);
        }
    }

    private sealed class VirtualizeState
    {
        public int OwnerThreadId;
        public Viewport? Pending;
    }

    /// <summary>Per-tree virtualization visible-region correction (see <see cref="SetVirtualizeInset"/>).</summary>
    private sealed class VirtualizeInsets
    {
        public double Left;
        public double Top;
        public double Right;
        public double Bottom;
    }
}
