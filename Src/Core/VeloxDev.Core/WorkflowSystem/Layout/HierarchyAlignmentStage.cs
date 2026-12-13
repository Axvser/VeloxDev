namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The default canonical alignment: fan-out groups, fan-in merges and single-parent children are placed on
/// their parent hierarchy's centre line.
/// </summary>
/// <remarks>
/// <para>Each node is ranked one level below its deepest parent. A parent with two or more children
/// <b>on its own next layer</b> stacks them in one column to its right, centred on its vertical centre, with
/// <see cref="WorkflowLayoutOptions.RowGap"/> between them. A node with exactly one parent is centred on that
/// parent and placed one column to its right; a node with two or more parents on the same layer is centred on
/// their bounding box and placed to the right of the rightmost parent. The pass runs layer by layer, so every
/// parent at an earlier layer is final before its children are aligned, and the ranks are published on
/// <see cref="WorkflowLayoutState.Rank"/>.</para>
/// <para>A long edge can skip layers (a secondary input feeding a much deeper merge). Such a child is not a
/// member of the source's fan-out group: its deepest parent decides its column, so the primary chain never
/// runs right-to-left. The source's own next-layer branch is lifted above its centre line by one row, which
/// keeps the long edge's horizontal corridor free of the primary chain's cards. A merge whose parents span
/// layers sits one row from the deepest parent on the side the shallower parents occupy, instead of halfway
/// between their rows. Fan-out still wins over the single-parent and fan-in rules for the children it
/// actually owns, and a fan-out group containing a pinned child is skipped entirely.</para>
/// <para><see cref="WorkflowLayoutOptions.PositionTolerance"/> zero always writes the canonical position; a
/// positive value keeps an existing placement that is within that distance on each axis. Pinned nodes are
/// never written.</para>
/// </remarks>
public sealed class HierarchyAlignmentStage : IWorkflowLayoutStage
{
    private const double Epsilon = 1e-6d;

    /// <inheritdoc />
    public string Name => "hierarchy-alignment";

    /// <inheritdoc />
    public void Execute(WorkflowLayoutState state, WorkflowLayoutContext context)
    {
        if (state is null) throw new ArgumentNullException(nameof(state));
        if (context is null) throw new ArgumentNullException(nameof(context));

        var problem = state.Problem;
        if (problem.Nodes.Count < 2 || problem.Edges.Count == 0) return;

        var options = state.Options;
        var rowGap = Math.Max(0d, options.RowGap);
        var columnGap = Math.Max(0d, options.ColumnGap);
        var tolerance = Math.Max(0d, options.PositionTolerance);

        var children = CollectNeighbours(problem, senderSide: true);
        var parents = CollectNeighbours(problem, senderSide: false);
        var layering = ComputeLayering(problem);
        for (var i = 0; i < layering.Rank.Length; i++) state.Rank[i] = layering.Rank[i];

        // 按层推进：第 r 层的节点只在上一步已经定稿的第 r-1 层之上摆放。这样同一层的父节点
        // 都在此之前落定，扇出组可以安全地判断「另一个父节点是否更靠右」。
        var byRank = new List<int>[layering.Rank.Length + 1];
        for (var rank = 0; rank < byRank.Length; rank++) byRank[rank] = [];
        foreach (var node in layering.Order) byRank[layering.Rank[node]].Add(node);

        // 有跨层出边的节点要为自己的长边留一行：它的下一层分支抬到节点中心线之上，
        // 长边从节点中心线水平出去时就不会穿过主链的卡片。
        var hasLongOutgoing = new bool[problem.Nodes.Count];
        foreach (var edge in problem.Edges)
        {
            if (layering.Rank[edge.Receiver] > layering.Rank[edge.Sender] + 1)
            {
                hasLongOutgoing[edge.Sender] = true;
            }
        }

        var aligned = 0;
        var groups = 0;
        var placed = 0;

        for (var rank = 1; rank < byRank.Length; rank++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            // 扇出只认「父节点下一层」的子节点。跨层的长边（次要输入）由子节点自己的最深父节点定位；
            // 另一个父节点更靠右的孩子也不进组，否则扇出列会把那条边拉成反向。
            var fanOutGroups = new Dictionary<int, List<int>>();
            var claimed = new HashSet<int>();
            foreach (var parent in byRank[rank - 1])
            {
                var group = CollectFanOutGroup(state, parent, children, parents, layering.Rank, claimed);
                if (group.Count < 2) continue;

                fanOutGroups[parent] = group;
                foreach (var child in group) claimed.Add(child);
            }

            foreach (var node in byRank[rank])
            {
                if (claimed.Contains(node)) continue;
                aligned += AlignToParents(
                    state, node, parents, layering.Rank, hasLongOutgoing, rowGap, columnGap, tolerance);
            }

            foreach (var parent in byRank[rank - 1])
            {
                if (!fanOutGroups.TryGetValue(parent, out var group)) continue;
                groups++;
                placed += PlaceFanOutGroup(
                    state, parent, group, hasLongOutgoing[parent], rowGap, columnGap, tolerance);
            }
        }

        context.Report("layout.alignedNodes", aligned);
        context.Report("layout.fanOutGroups", groups);
        context.Report("layout.fanOutPlaced", placed);
    }

    private static int AlignToParents(
        WorkflowLayoutState state,
        int node,
        Dictionary<int, List<int>> parents,
        int[] rank,
        bool[] hasLongOutgoing,
        double rowGap,
        double columnGap,
        double tolerance)
    {
        if (!parents.TryGetValue(node, out var group) || group.Count == 0) return 0;

        var problem = state.Problem;
        var nodeInfo = problem.Nodes[node];
        if (nodeInfo.IsPinned) return 0;

        double centre;
        double right;
        if (group.Count == 1)
        {
            var parentIndex = group[0];
            var parent = problem.Nodes[parentIndex];
            centre = state.Y[parentIndex] + (parent.Height * 0.5d);
            if (hasLongOutgoing[parentIndex])
            {
                // 长边要占父节点中心线那一行；主链整体抬到它上面，留出 RowGap。
                centre -= rowGap + (nodeInfo.Height * 0.5d);
            }

            right = state.X[parentIndex] + parent.Width;
        }
        else
        {
            // 多个父节点：同一层取整体包围盒中心（高度不一时那才是视觉中心线）；跨层时贴着
            // 最深父节点、朝更浅父节点所在的竖直一侧让开一行，长边就不会横穿主链的卡片。
            var deepestRank = int.MinValue;
            var shallowestRank = int.MaxValue;
            foreach (var parentIndex in group)
            {
                var parentRank = rank[parentIndex];
                if (parentRank > deepestRank) deepestRank = parentRank;
                if (parentRank < shallowestRank) shallowestRank = parentRank;
            }

            var top = double.PositiveInfinity;
            var bottom = double.NegativeInfinity;
            var deepTop = double.PositiveInfinity;
            var deepBottom = double.NegativeInfinity;
            var shallowTop = double.PositiveInfinity;
            var shallowBottom = double.NegativeInfinity;
            right = double.NegativeInfinity;
            foreach (var parentIndex in group)
            {
                var parent = problem.Nodes[parentIndex];
                var parentTop = state.Y[parentIndex];
                var parentBottom = parentTop + parent.Height;
                if (parentTop < top) top = parentTop;
                if (parentBottom > bottom) bottom = parentBottom;

                if (rank[parentIndex] == deepestRank)
                {
                    if (parentTop < deepTop) deepTop = parentTop;
                    if (parentBottom > deepBottom) deepBottom = parentBottom;
                }
                else
                {
                    if (parentTop < shallowTop) shallowTop = parentTop;
                    if (parentBottom > shallowBottom) shallowBottom = parentBottom;
                }

                var parentRight = state.X[parentIndex] + parent.Width;
                if (parentRight > right) right = parentRight;
            }

            if (deepestRank == shallowestRank)
            {
                centre = (top + bottom) * 0.5d;
            }
            else
            {
                var deepCentre = (deepTop + deepBottom) * 0.5d;
                var shallowCentre = (shallowTop + shallowBottom) * 0.5d;
                if (shallowCentre > deepCentre + Epsilon)
                {
                    centre = deepBottom + rowGap + (nodeInfo.Height * 0.5d);
                }
                else if (shallowCentre < deepCentre - Epsilon)
                {
                    centre = deepTop - rowGap - (nodeInfo.Height * 0.5d);
                }
                else
                {
                    centre = (top + bottom) * 0.5d;
                }
            }
        }

        var moved = false;

        // 容差按轴判断：某一轴已经足够接近就不动那一轴，另一轴仍可对齐。
        var currentCentre = state.Y[node] + (nodeInfo.Height * 0.5d);
        if (tolerance <= 0d || Math.Abs(currentCentre - centre) > tolerance)
        {
            state.Y[node] = centre - (nodeInfo.Height * 0.5d);
            moved = true;
        }

        var targetX = right + columnGap;
        if (tolerance <= 0d || Math.Abs(state.X[node] - targetX) > tolerance)
        {
            state.X[node] = targetX;
            moved = true;
        }

        return moved ? 1 : 0;
    }

    private static int PlaceFanOutGroup(
        WorkflowLayoutState state,
        int parent,
        List<int> group,
        bool liftAboveLongEdge,
        double rowGap,
        double columnGap,
        double tolerance)
    {
        var problem = state.Problem;

        // 组里有钉住节点就凑不出规范中心；整组交给分离段，而不是围着固定点挪其余子节点。
        if (group.Any(child => problem.Nodes[child].IsPinned)) return 0;

        var parentNode = problem.Nodes[parent];
        var targetX = state.X[parent] + parentNode.Width + columnGap;
        var totalHeight = rowGap * (group.Count - 1);
        foreach (var child in group) totalHeight += problem.Nodes[child].Height;

        var parentCentre = state.Y[parent] + (parentNode.Height * 0.5d);
        var firstY = liftAboveLongEdge
            ? parentCentre - rowGap - totalHeight
            : parentCentre - (totalHeight * 0.5d);
        if (tolerance > 0d
            && IsWithinTolerance(state, parent, group, targetX, firstY, rowGap, columnGap, tolerance))
        {
            return 0;
        }

        var cursor = firstY;
        foreach (var child in group)
        {
            state.X[child] = targetX;
            state.Y[child] = cursor;
            cursor += problem.Nodes[child].Height + rowGap;
        }

        return 1;
    }

    private static bool IsWithinTolerance(
        WorkflowLayoutState state, int parent, List<int> group,
        double targetX, double firstY, double rowGap, double columnGap, double tolerance)
    {
        var problem = state.Problem;
        var cursor = firstY;

        for (var i = 0; i < group.Count; i++)
        {
            var child = group[i];
            if (Math.Abs(state.X[child] - targetX) > tolerance) return false;
            if (Math.Abs(state.Y[child] - cursor) > tolerance) return false;

            if (i > 0)
            {
                var previous = group[i - 1];
                var gap = state.Y[child] - (state.Y[previous] + problem.Nodes[previous].Height);
                if (gap < rowGap - Epsilon) return false;
            }

            cursor += problem.Nodes[child].Height + rowGap;
        }

        // 子列离父右边缘仍须留够列距，否则算硬冲突，不能当作「容差内」放过。
        foreach (var child in group)
        {
            var gap = state.X[child] - (state.X[parent] + problem.Nodes[parent].Width);
            if (gap < columnGap - Epsilon) return false;
        }

        return true;
    }

    // 只收「父节点下一层」且没有更靠右的其它父节点的孩子。后者如果进组，扇出列会落在那个父节点
    // 的左边，主链又重新出现反向边。
    private static List<int> CollectFanOutGroup(
        WorkflowLayoutState state,
        int parent,
        Dictionary<int, List<int>> children,
        Dictionary<int, List<int>> parents,
        int[] rank,
        HashSet<int> claimed)
    {
        var group = new List<int>();
        if (!children.TryGetValue(parent, out var candidates)) return group;

        var problem = state.Problem;
        var parentRight = state.X[parent] + problem.Nodes[parent].Width;

        foreach (var child in candidates)
        {
            if (claimed.Contains(child)) continue;
            if (rank[child] != rank[parent] + 1) continue;

            var blocked = false;
            if (parents.TryGetValue(child, out var childParents))
            {
                foreach (var other in childParents)
                {
                    if (other == parent) continue;
                    if (state.X[other] + problem.Nodes[other].Width > parentRight + Epsilon)
                    {
                        blocked = true;
                        break;
                    }
                }
            }

            if (!blocked) group.Add(child);
        }

        return group;
    }

    private static Dictionary<int, List<int>> CollectNeighbours(WorkflowLayoutProblem problem, bool senderSide)
    {
        var map = new Dictionary<int, List<int>>();
        foreach (var edge in problem.Edges)
        {
            var key = senderSide ? edge.Sender : edge.Receiver;
            var neighbour = senderSide ? edge.Receiver : edge.Sender;
            if (!map.TryGetValue(key, out var list))
            {
                list = [];
                map[key] = list;
            }

            if (!list.Contains(neighbour)) list.Add(neighbour);
        }

        return map;
    }

    // 层号 = 最深父节点的层号 + 1；源节点为 0。长边的接收端因此不会被排到它的上游之前。
    private static Layering ComputeLayering(WorkflowLayoutProblem problem)
    {
        var count = problem.Nodes.Count;
        var indegree = new int[count];
        var outgoing = new List<int>[count];
        var incoming = new List<int>[count];
        for (var i = 0; i < count; i++)
        {
            outgoing[i] = [];
            incoming[i] = [];
        }

        foreach (var edge in problem.Edges)
        {
            indegree[edge.Receiver]++;
            outgoing[edge.Sender].Add(edge.Receiver);
            incoming[edge.Receiver].Add(edge.Sender);
        }

        var rank = new int[count];
        for (var i = 0; i < count; i++) rank[i] = -1;

        var ready = new SortedSet<int>();
        for (var i = 0; i < count; i++)
        {
            if (indegree[i] == 0) ready.Add(i);
        }

        var order = new List<int>(count);
        while (ready.Count > 0)
        {
            var node = ready.Min;
            ready.Remove(node);
            rank[node] = RankFromParents(node, incoming, rank);
            order.Add(node);

            foreach (var next in outgoing[node])
            {
                if (--indegree[next] == 0) ready.Add(next);
            }
        }

        // 剩余节点要么在环里，要么被环挡住。每轮先收掉父节点都已定层的；整轮没有进展时按最小下标破环。
        var pending = new List<int>();
        for (var i = 0; i < count; i++)
        {
            if (rank[i] < 0) pending.Add(i);
        }

        while (pending.Count > 0)
        {
            var progressed = false;
            var next = new List<int>(pending.Count);
            foreach (var node in pending)
            {
                var resolved = true;
                foreach (var parent in incoming[node])
                {
                    if (rank[parent] < 0)
                    {
                        resolved = false;
                        break;
                    }
                }

                if (!resolved)
                {
                    next.Add(node);
                    continue;
                }

                rank[node] = RankFromParents(node, incoming, rank);
                order.Add(node);
                progressed = true;
            }

            if (!progressed)
            {
                var breaker = next[0];
                foreach (var node in next)
                {
                    if (node < breaker) breaker = node;
                }

                rank[breaker] = RankFromParents(breaker, incoming, rank);
                order.Add(breaker);
                next.Remove(breaker);
            }

            pending = next;
        }

        return new Layering(order.ToArray(), rank);
    }

    private static int RankFromParents(int node, List<int>[] incoming, int[] rank)
    {
        var deepest = -1;
        foreach (var parent in incoming[node])
        {
            if (rank[parent] > deepest) deepest = rank[parent];
        }

        return deepest < 0 ? 0 : deepest + 1;
    }

    private readonly struct Layering
    {
        public Layering(int[] order, int[] rank)
        {
            Order = order;
            Rank = rank;
        }

        public int[] Order { get; }

        public int[] Rank { get; }
    }
}
