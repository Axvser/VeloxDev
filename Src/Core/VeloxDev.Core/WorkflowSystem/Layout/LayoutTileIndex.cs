namespace VeloxDev.WorkflowSystem;

/// <summary>
/// A tile bucket over the snapshot rectangles, keyed by <see cref="CellKey"/>.
/// </summary>
/// <remarks>
/// This is deliberately smaller than <see cref="SpatialGridHashMap{T}"/>: layout objects are immutable
/// values, not <see cref="ISpatialBoundsProvider"/> implementations, and a build-then-query index is enough
/// for one sweep. The caller rebuilds it when positions change.
/// </remarks>
internal sealed class LayoutTileIndex
{
    private readonly double _tileSize;
    private readonly double _originX;
    private readonly double _originY;
    private readonly Dictionary<CellKey, List<int>> _cells = [];
    private readonly Stack<List<int>> _pool = [];

    public LayoutTileIndex(double tileSize, double originX, double originY)
    {
        _tileSize = tileSize > 0 ? tileSize : 1d;
        _originX = originX;
        _originY = originY;
    }

    /// <summary>Returns the cell that contains the point.</summary>
    public CellKey CellOf(double x, double y)
        => new(
            (int)Math.Floor((x - _originX) / _tileSize),
            (int)Math.Floor((y - _originY) / _tileSize));

    /// <summary>Empties the index and keeps its bucket lists for the next build.</summary>
    /// <remarks>
    /// A separation sweep rebuilds the index several times; recycling the bucket lists and the dictionary's
    /// internal arrays keeps those builds allocation-free after the first one.
    /// </remarks>
    public void Clear()
    {
        foreach (var bucket in _cells.Values)
        {
            bucket.Clear();
            _pool.Push(bucket);
        }

        _cells.Clear();
    }

    /// <summary>Registers <paramref name="index"/> in every cell its rectangle touches.</summary>
    public void Add(int index, WorkflowBounds bounds)
    {
        GetCellRange(bounds, 0, out var minX, out var minY, out var maxX, out var maxY);
        for (var x = minX; x < maxX; x++)
        {
            for (var y = minY; y < maxY; y++)
            {
                var cell = new CellKey(x, y);
                if (!_cells.TryGetValue(cell, out var bucket))
                {
                    bucket = _pool.Count > 0 ? _pool.Pop() : [];
                    _cells[cell] = bucket;
                }

                bucket.Add(index);
            }
        }
    }

    /// <summary>Returns the inclusive-exclusive cell range covering <paramref name="bounds"/>.</summary>
    /// <remarks>
    /// The hot separation loops walk the range themselves; that avoids the iterator object a
    /// <c>yield</c>-based enumeration allocates per query.
    /// </remarks>
    public void GetCellRange(
        WorkflowBounds bounds, int halo,
        out int minX, out int minY, out int maxX, out int maxY)
    {
        var pad = (halo < 0 ? 0 : halo) * _tileSize;
        var left = bounds.Left - pad;
        var top = bounds.Top - pad;
        var right = bounds.Right + pad;
        var bottom = bounds.Bottom + pad;

        minX = (int)Math.Floor((left - _originX) / _tileSize);
        minY = (int)Math.Floor((top - _originY) / _tileSize);
        maxX = Math.Max(minX + 1, (int)Math.Ceiling((right - _originX) / _tileSize));
        maxY = Math.Max(minY + 1, (int)Math.Ceiling((bottom - _originY) / _tileSize));
    }

    /// <summary>Returns the bucket registered at one cell, when it exists.</summary>
    public bool TryGetBucket(int x, int y, out List<int> bucket)
        => _cells.TryGetValue(new CellKey(x, y), out bucket!);

    /// <summary>
    /// Returns the indices registered in the cells covering <paramref name="bounds"/> inflated by
    /// <paramref name="halo"/> tiles, each at most once.
    /// </summary>
    public IEnumerable<int> QueryHalo(WorkflowBounds bounds, int halo)
        => QueryHalo(bounds, halo, new HashSet<int>());

    /// <summary>Same as <see cref="QueryHalo(WorkflowBounds, int)"/>, reusing <paramref name="seen"/>.</summary>
    /// <remarks>
    /// The set is cleared when enumeration starts. A hot loop that queries many rectangles per band can keep
    /// one set alive instead of allocating a HashSet per query.
    /// </remarks>
    public IEnumerable<int> QueryHalo(WorkflowBounds bounds, int halo, HashSet<int> seen)
    {
        seen.Clear();
        foreach (var cell in CellsOf(bounds, halo < 0 ? 0 : halo))
        {
            if (!_cells.TryGetValue(cell, out var bucket)) continue;
            foreach (var index in bucket)
            {
                if (seen.Add(index)) yield return index;
            }
        }
    }

    private IEnumerable<CellKey> CellsOf(WorkflowBounds bounds, int halo)
    {
        var pad = halo * _tileSize;
        var left = bounds.Left - pad;
        var top = bounds.Top - pad;
        var right = bounds.Right + pad;
        var bottom = bounds.Bottom + pad;

        var minX = (int)Math.Floor((left - _originX) / _tileSize);
        var minY = (int)Math.Floor((top - _originY) / _tileSize);
        var maxX = Math.Max(minX + 1, (int)Math.Ceiling((right - _originX) / _tileSize));
        var maxY = Math.Max(minY + 1, (int)Math.Ceiling((bottom - _originY) / _tileSize));

        for (var x = minX; x < maxX; x++)
        {
            for (var y = minY; y < maxY; y++)
            {
                yield return new CellKey(x, y);
            }
        }
    }
}
