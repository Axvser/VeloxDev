namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Removes overlaps and minimum-gap violations column by column and row by row. Canonical placement belongs
/// to another stage; this one only resolves conflicts.
/// </summary>
/// <remarks>
/// <para>Each node belongs to exactly one tile by its centre; a <b>column band</b> is every node whose centre
/// shares a tile column, and a <b>row band</b> shares a tile row. Bands write disjoint nodes, so they are the
/// unit of parallel work and the result does not depend on whether they ran serially or in parallel.</para>
/// <para>Each sweep walks every column band top to bottom and pushes nodes apart, then every row band left to
/// right. A node starts from its current position: this stage invents no alignment target, so a compliant
/// node stays where the user placed it. Neither pass clamps to the original content bounds, so a layout may
/// grow in any direction.</para>
/// <para>Every proposed move on a compliant node goes through the injected
/// <see cref="IWorkflowLayoutPositionPolicy"/>; a node that currently violates the minimum gap moves
/// regardless of the policy's answer. Pinned nodes are never written.</para>
/// </remarks>
public sealed class TileSeparationStage : IWorkflowLayoutStage
{
    private const double Epsilon = 1e-6d;
    private readonly IWorkflowLayoutPositionPolicy _policy;

    /// <summary>Creates the stage.</summary>
    /// <param name="policy">The policy consulted for soft alignment moves.</param>
    public TileSeparationStage(IWorkflowLayoutPositionPolicy? policy = null)
    {
        _policy = policy ?? new TolerancePositionPolicy();
    }

    /// <inheritdoc />
    public string Name => "tile-separation";

    /// <inheritdoc />
    public void Execute(WorkflowLayoutState state, WorkflowLayoutContext context)
    {
        if (state is null) throw new ArgumentNullException(nameof(state));
        if (context is null) throw new ArgumentNullException(nameof(context));

        var problem = state.Problem;
        if (problem.Nodes.Count == 0) return;

        var options = state.Options;
        var rowGap = Math.Max(0d, options.RowGap);
        var columnGap = Math.Max(0d, options.ColumnGap);
        var tileSize = options.TileSize > 0d ? options.TileSize : 256d;
        var tolerance = options.PositionTolerance;
        var bandsPerSweep = Math.Max(1, options.ParallelThreshold);

        var originX = problem.ContentBounds.IsEmpty ? 0d : problem.ContentBounds.Left;
        var originY = problem.ContentBounds.IsEmpty ? 0d : problem.ContentBounds.Top;

        var count = problem.Nodes.Count;
        var previousX = new double[count];
        var previousY = new double[count];
        var maxSweeps = Math.Max(1, options.MaxSweeps);
        var sweeps = 0;

        for (var sweep = 0; sweep < maxSweeps; sweep++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            Array.Copy(state.X, previousX, count);
            Array.Copy(state.Y, previousY, count);

            var verticalBands = BuildBands(state, tileSize, originX, originY, vertical: true);
            SweepVertical(state, context, verticalBands, rowGap, tolerance, bandsPerSweep);

            var horizontalBands = BuildBands(state, tileSize, originX, originY, vertical: false);
            SweepHorizontal(state, context, horizontalBands, columnGap, tolerance, bandsPerSweep);

            sweeps = sweep + 1;
            if (MaxDelta(state, previousX, previousY) <= Epsilon) break;
        }

        // 两次扫描都按 band 做硬违规判定，中心既不在同一列带也不在同一行带的两个矩形会被两边一起漏掉。
        // 这里补一遍全局正面积重叠修复；它只处理硬重叠，不碰 tolerance 的软对齐语义。
        ResolveGlobalOverlaps(state, context, rowGap, columnGap, tolerance);

        context.Report("layout.sweeps", sweeps);
    }

    private void SweepVertical(
        WorkflowLayoutState state,
        WorkflowLayoutContext context,
        List<Band> bands,
        double rowGap,
        double tolerance,
        int parallelThreshold)
    {
        var problem = state.Problem;
        var skipCompliant = tolerance <= 0d && _policy is TolerancePositionPolicy;

        RunBands(bands, context, parallelThreshold, band =>
        {
            band.Items.Sort((a, b) =>
            {
                var byPosition = state.Y[a].CompareTo(state.Y[b]);
                if (byPosition != 0) return byPosition;
                var byPin = (problem.Nodes[a].IsPinned ? 0 : 1).CompareTo(problem.Nodes[b].IsPinned ? 0 : 1);
                return byPin != 0 ? byPin : a.CompareTo(b);
            });

            var range = new RangeMax();
            range.Build(band.Items, state, vertical: true);

            foreach (var i in band.Items)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var node = problem.Nodes[i];
                var width = node.Width;

                if (node.IsPinned)
                {
                    range.Update(state.X[i], state.X[i] + width, state.Y[i] + node.Height);
                    continue;
                }

                // 已放置节点里，X 区间与它相交的最大底边决定 floor 与硬违规。
                var maxBottom = range.Query(state.X[i], state.X[i] + width);
                var hard = rowGap > Epsilon && maxBottom > state.Y[i] - rowGap + Epsilon;
                if (skipCompliant && !hard)
                {
                    range.Update(state.X[i], state.X[i] + width, state.Y[i] + node.Height);
                    continue;
                }

                var floor = state.Y[i];
                var required = maxBottom + rowGap;
                if (required > floor) floor = required;

                var proposed = floor;
                var ceiling = double.PositiveInfinity;
                foreach (var p in band.Pinned)
                {
                    if (state.Y[p] < state.Y[i] - Epsilon) continue;
                    if (!HorizontalOverlap(state, i, p)) continue;
                    var candidate = state.Y[p] - rowGap - node.Height;
                    if (candidate < ceiling) ceiling = candidate;
                }

                if (!double.IsPositiveInfinity(ceiling) && proposed > ceiling)
                {
                    proposed = Math.Max(floor, ceiling);
                }

                var decision = new WorkflowLayoutPositionDecision(
                    i, state.X[i], state.Y[i], state.X[i], proposed,
                    node.IsPinned, hard, tolerance, WorkflowLayoutAxis.Vertical);
                if (hard || _policy.ShouldApply(decision))
                {
                    state.Y[i] = proposed;
                }

                range.Update(state.X[i], state.X[i] + width, state.Y[i] + node.Height);
            }
        });
    }

    private void SweepHorizontal(
        WorkflowLayoutState state,
        WorkflowLayoutContext context,
        List<Band> bands,
        double columnGap,
        double tolerance,
        int parallelThreshold)
    {
        var problem = state.Problem;
        var skipCompliant = tolerance <= 0d && _policy is TolerancePositionPolicy;

        RunBands(bands, context, parallelThreshold, band =>
        {
            band.Items.Sort((a, b) =>
            {
                var byPosition = state.X[a].CompareTo(state.X[b]);
                if (byPosition != 0) return byPosition;
                var byPin = (problem.Nodes[a].IsPinned ? 0 : 1).CompareTo(problem.Nodes[b].IsPinned ? 0 : 1);
                return byPin != 0 ? byPin : a.CompareTo(b);
            });

            var range = new RangeMax();
            range.Build(band.Items, state, vertical: false);

            foreach (var i in band.Items)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var node = problem.Nodes[i];
                var height = node.Height;

                if (node.IsPinned)
                {
                    range.Update(state.Y[i], state.Y[i] + height, state.X[i] + node.Width);
                    continue;
                }

                var maxRight = range.Query(state.Y[i], state.Y[i] + height);
                var hard = columnGap > Epsilon && maxRight > state.X[i] - columnGap + Epsilon;
                if (skipCompliant && !hard)
                {
                    range.Update(state.Y[i], state.Y[i] + height, state.X[i] + node.Width);
                    continue;
                }

                var floor = state.X[i];
                var required = maxRight + columnGap;
                if (required > floor) floor = required;

                var proposed = floor;
                var ceiling = double.PositiveInfinity;
                foreach (var p in band.Pinned)
                {
                    if (state.X[p] < state.X[i] - Epsilon) continue;
                    if (!VerticalOverlap(state, i, p)) continue;
                    var candidate = state.X[p] - columnGap - node.Width;
                    if (candidate < ceiling) ceiling = candidate;
                }

                if (!double.IsPositiveInfinity(ceiling) && proposed > ceiling)
                {
                    proposed = Math.Max(floor, ceiling);
                }

                var decision = new WorkflowLayoutPositionDecision(
                    i, state.X[i], state.Y[i], proposed, state.Y[i],
                    node.IsPinned, hard, tolerance, WorkflowLayoutAxis.Horizontal);
                if (hard || _policy.ShouldApply(decision))
                {
                    state.X[i] = proposed;
                }

                range.Update(state.Y[i], state.Y[i] + height, state.X[i] + node.Width);
            }
        });
    }

    // 一个 band 内的 1D 区间索引：range chmax 更新、range max 查询。
    // placed 节点的底边（垂向）或右边缘（水平）只升不降，查询 O(log n)。
    private sealed class RangeMax
    {
        private double[] _coords = [];
        private double[] _max = [];
        private double[] _lazy = [];
        private int _unique;
        private int _leaves;

        public void Build(List<int> items, WorkflowLayoutState state, bool vertical)
        {
            var count = items.Count;
            var coords = new double[count * 2];
            for (var i = 0; i < count; i++)
            {
                var index = items[i];
                var node = state.Problem.Nodes[index];
                var start = vertical ? state.X[index] : state.Y[index];
                var length = vertical ? node.Width : node.Height;
                coords[i * 2] = start;
                coords[i * 2 + 1] = start + length;
            }

            Array.Sort(coords);
            var unique = 0;
            for (var i = 0; i < coords.Length; i++)
            {
                if (i > 0 && coords[i] == coords[unique - 1]) continue;
                coords[unique++] = coords[i];
            }

            _coords = coords;
            _unique = unique;
            _leaves = unique > 1 ? unique - 1 : 0;
            var size = Math.Max(1, _leaves * 4);
            if (_max.Length < size)
            {
                _max = new double[size];
                _lazy = new double[size];
            }

            for (var i = 0; i < size; i++)
            {
                _max[i] = double.NegativeInfinity;
                _lazy[i] = double.NegativeInfinity;
            }
        }

        public double Query(double start, double end)
        {
            var left = IndexOf(start);
            var right = IndexOf(end);
            return left < right ? Query(1, 0, _leaves, left, right) : double.NegativeInfinity;
        }

        public void Update(double start, double end, double value)
        {
            var left = IndexOf(start);
            var right = IndexOf(end);
            if (left < right) Update(1, 0, _leaves, left, right, value);
        }

        private int IndexOf(double value)
        {
            var low = 0;
            var high = _unique - 1;
            while (low <= high)
            {
                var mid = low + ((high - low) >> 1);
                if (_coords[mid] < value) low = mid + 1;
                else if (_coords[mid] > value) high = mid - 1;
                else return mid;
            }

            return low;
        }

        private double Query(int node, int left, int right, int queryLeft, int queryRight)
        {
            if (queryLeft <= left && right <= queryRight) return _max[node];

            var mid = (left + right) >> 1;
            var result = _lazy[node];
            if (queryLeft < mid) result = Math.Max(result, Query(node * 2, left, mid, queryLeft, queryRight));
            if (mid < queryRight) result = Math.Max(result, Query(node * 2 + 1, mid, right, queryLeft, queryRight));
            return result;
        }

        private void Update(int node, int left, int right, int queryLeft, int queryRight, double value)
        {
            if (queryLeft <= left && right <= queryRight)
            {
                if (value > _max[node]) _max[node] = value;
                if (value > _lazy[node]) _lazy[node] = value;
                return;
            }

            var mid = (left + right) >> 1;
            if (queryLeft < mid) Update(node * 2, left, mid, queryLeft, queryRight, value);
            if (mid < queryRight) Update(node * 2 + 1, mid, right, queryLeft, queryRight, value);

            var best = Math.Max(_max[node * 2], _max[node * 2 + 1]);
            if (_lazy[node] > best) best = _lazy[node];
            _max[node] = best;
        }
    }

    private static bool HorizontalOverlap(WorkflowLayoutState state, int a, int b)
    {
        var problem = state.Problem;
        return state.X[a] < state.X[b] + problem.Nodes[b].Width
            && state.X[b] < state.X[a] + problem.Nodes[a].Width;
    }

    private static bool VerticalOverlap(WorkflowLayoutState state, int a, int b)
    {
        var problem = state.Problem;
        return state.Y[a] < state.Y[b] + problem.Nodes[b].Height
            && state.Y[b] < state.Y[a] + problem.Nodes[a].Height;
    }

    private static double VerticalGap(WorkflowLayoutState state, int a, int b)
    {
        var problem = state.Problem;
        var aBottom = state.Y[a] + problem.Nodes[a].Height;
        var bBottom = state.Y[b] + problem.Nodes[b].Height;
        if (aBottom <= state.Y[b]) return state.Y[b] - aBottom;
        if (bBottom <= state.Y[a]) return state.Y[a] - bBottom;
        return 0d;
    }

    private static double HorizontalGap(WorkflowLayoutState state, int a, int b)
    {
        var problem = state.Problem;
        var aRight = state.X[a] + problem.Nodes[a].Width;
        var bRight = state.X[b] + problem.Nodes[b].Width;
        if (aRight <= state.X[b]) return state.X[b] - aRight;
        if (bRight <= state.X[a]) return state.X[a] - bRight;
        return 0d;
    }

    /// <summary>
    /// Repairs positive-area overlaps the band-local sweeps cannot see. Runs after the sweeps, is
    /// single-threaded (the result must not depend on scheduling), and is bounded by a pass budget.
    /// </summary>
    /// <remarks>
    /// Two rectangles whose centres fall in different tile columns <b>and</b> different tile rows are
    /// invisible to both column-band and row-band passes. This pass finds them through the tile index,
    /// chooses the deterministic mover (a pinned partner moves instead; two pins are left alone), and pushes
    /// it along the axis that needs the least displacement to satisfy the row/column gap. Hard overlaps are
    /// not subject to <see cref="WorkflowLayoutOptions.PositionTolerance"/>.
    /// </remarks>
    private void ResolveGlobalOverlaps(
        WorkflowLayoutState state, WorkflowLayoutContext context,
        double rowGap, double columnGap, double tolerance)
    {
        var problem = state.Problem;
        var options = state.Options;
        var tileSize = options.TileSize > 0d ? options.TileSize : 256d;
        var originX = problem.ContentBounds.IsEmpty ? 0d : problem.ContentBounds.Left;
        var originY = problem.ContentBounds.IsEmpty ? 0d : problem.ContentBounds.Top;
        var maxPasses = Math.Max(4, options.MaxSweeps);

        var repairs = 0;
        var passes = 0;
        var unresolvedPinned = 0;
        var seen = new HashSet<int>();
        var candidates = new List<int>();
        var index = new LayoutTileIndex(tileSize, originX, originY);

        for (var pass = 0; pass < maxPasses; pass++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            PopulateIndex(state, index);
            var repairedThisPass = 0;
            var pinnedThisPass = 0;

            for (var i = 0; i < problem.Nodes.Count; i++)
            {
                candidates.Clear();
                index.GetCellRange(
                    Rectangle(state, i), 0,
                    out var minX, out var minY, out var maxX, out var maxY);
                seen.Clear();
                for (var x = minX; x < maxX; x++)
                {
                    for (var y = minY; y < maxY; y++)
                    {
                        if (!index.TryGetBucket(x, y, out var bucket)) continue;
                        foreach (var j in bucket)
                        {
                            if (seen.Add(j)) candidates.Add(j);
                        }
                    }
                }

                candidates.Sort();

                foreach (var j in candidates)
                {
                    if (j <= i) continue;
                    if (IntersectionArea(state, i, j) <= 0d) continue;

                    var mover = ChooseMover(problem, i, j);
                    if (mover < 0)
                    {
                        pinnedThisPass++;
                        continue;
                    }

                    var other = mover == i ? j : i;
                    if (IntersectionArea(state, mover, other) <= 0d) continue;

                    var (axis, delta) = MinimalSeparation(state, mover, other, rowGap, columnGap);
                    var currentX = state.X[mover];
                    var currentY = state.Y[mover];
                    var targetX = axis == WorkflowLayoutAxis.Horizontal ? currentX + delta : currentX;
                    var targetY = axis == WorkflowLayoutAxis.Vertical ? currentY + delta : currentY;

                    var decision = new WorkflowLayoutPositionDecision(
                        mover, currentX, currentY, targetX, targetY,
                        isPinned: false, hasHardViolation: true, tolerance, axis);

                    // Hard overlaps cannot be vetoed. The policy is still consulted so "hard wins, pinned
                    // never moves" stays the one semantic boundary shared with the band sweeps.
                    var allowed = _policy.ShouldApply(decision);
                    if (decision.HasHardViolation || allowed)
                    {
                        state.X[mover] = targetX;
                        state.Y[mover] = targetY;
                        repairedThisPass++;
                    }
                }
            }

            repairs += repairedThisPass;
            passes = pass + 1;
            unresolvedPinned = pinnedThisPass;
            if (repairedThisPass == 0) break;
        }

        context.Report("layout.globalRepairs", repairs);
        context.Report("layout.globalRepairPasses", passes);
        if (repairs > 0)
        {
            context.ReportDiagnostic(
                $"Global overlap repair separated {repairs} overlapping pair(s) in {passes} pass(es).");
        }
        if (unresolvedPinned > 0)
        {
            context.ReportDiagnostic(
                $"{unresolvedPinned} overlapping pair(s) involve two pinned nodes and were left in place.");
        }
    }

    private static int ChooseMover(WorkflowLayoutProblem problem, int a, int b)
    {
        var aPinned = problem.Nodes[a].IsPinned;
        var bPinned = problem.Nodes[b].IsPinned;
        if (aPinned && bPinned) return -1;
        if (aPinned) return b;
        if (bPinned) return a;

        // 两个都可动时固定选下标大的，结果不依赖遍历顺序。
        return b;
    }

    private static (WorkflowLayoutAxis Axis, double Delta) MinimalSeparation(
        WorkflowLayoutState state, int moverIndex, int otherIndex, double rowGap, double columnGap)
    {
        var problem = state.Problem;
        var mover = problem.Nodes[moverIndex];
        var other = problem.Nodes[otherIndex];

        var right = state.X[otherIndex] + other.Width + columnGap - state.X[moverIndex];
        var left = state.X[otherIndex] - columnGap - (state.X[moverIndex] + mover.Width);
        var down = state.Y[otherIndex] + other.Height + rowGap - state.Y[moverIndex];
        var up = state.Y[otherIndex] - rowGap - (state.Y[moverIndex] + mover.Height);

        // 平局按 右 → 左 → 下 → 上 的固定顺序；只选绝对位移最小的那一支。
        var axis = WorkflowLayoutAxis.Horizontal;
        var delta = right;
        var best = Math.Abs(right);
        if (Math.Abs(left) < best)
        {
            best = Math.Abs(left);
            axis = WorkflowLayoutAxis.Horizontal;
            delta = left;
        }
        if (Math.Abs(down) < best)
        {
            best = Math.Abs(down);
            axis = WorkflowLayoutAxis.Vertical;
            delta = down;
        }
        if (Math.Abs(up) < best)
        {
            axis = WorkflowLayoutAxis.Vertical;
            delta = up;
        }
        return (axis, delta);
    }

    private static double IntersectionArea(WorkflowLayoutState state, int a, int b)
    {
        var problem = state.Problem;
        var left = Math.Max(state.X[a], state.X[b]);
        var right = Math.Min(state.X[a] + problem.Nodes[a].Width, state.X[b] + problem.Nodes[b].Width);
        if (right <= left) return 0d;

        var top = Math.Max(state.Y[a], state.Y[b]);
        var bottom = Math.Min(state.Y[a] + problem.Nodes[a].Height, state.Y[b] + problem.Nodes[b].Height);
        if (bottom <= top) return 0d;

        return (right - left) * (bottom - top);
    }

    private static WorkflowBounds Rectangle(WorkflowLayoutState state, int index)
    {
        var node = state.Problem.Nodes[index];
        return new WorkflowBounds
        {
            Left = state.X[index],
            Top = state.Y[index],
            Width = node.Width,
            Height = node.Height,
        };
    }

    private static void PopulateIndex(WorkflowLayoutState state, LayoutTileIndex index)
    {
        var problem = state.Problem;
        index.Clear();
        for (var i = 0; i < problem.Nodes.Count; i++)
        {
            index.Add(i, Rectangle(state, i));
        }
    }

    private static List<Band> BuildBands(
        WorkflowLayoutState state, double tileSize, double originX, double originY, bool vertical)
    {
        var problem = state.Problem;
        var map = new Dictionary<int, Band>();

        for (var i = 0; i < problem.Nodes.Count; i++)
        {
            var node = problem.Nodes[i];
            var centreX = state.X[i] + (node.Width * 0.5d);
            var centreY = state.Y[i] + (node.Height * 0.5d);
            var key = vertical
                ? (int)Math.Floor((centreX - originX) / tileSize)
                : (int)Math.Floor((centreY - originY) / tileSize);

            if (!map.TryGetValue(key, out var band))
            {
                band = new Band(key);
                map[key] = band;
            }

            band.Items.Add(i);
            if (node.IsPinned) band.Pinned.Add(i);
        }

        var bands = new List<Band>(map.Values);
        bands.Sort((a, b) => a.Key.CompareTo(b.Key));
        return bands;
    }

    private static void RunBands(
        List<Band> bands, WorkflowLayoutContext context, int parallelThreshold, Action<Band> body)
    {
        if (!context.EnableParallelism || bands.Count < Math.Max(1, parallelThreshold))
        {
            foreach (var band in bands)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                body(band);
            }
            return;
        }

        Parallel.ForEach(bands, new ParallelOptions { CancellationToken = context.CancellationToken }, body);
    }

    private static double MaxDelta(WorkflowLayoutState state, double[] previousX, double[] previousY)
    {
        var max = 0d;
        for (var i = 0; i < state.X.Length; i++)
        {
            var dx = Math.Abs(state.X[i] - previousX[i]);
            var dy = Math.Abs(state.Y[i] - previousY[i]);
            if (dx > max) max = dx;
            if (dy > max) max = dy;
        }
        return max;
    }

    private sealed class Band(int key)
    {
        public int Key { get; } = key;
        public List<int> Items { get; } = [];
        public List<int> Pinned { get; } = [];
    }
}
