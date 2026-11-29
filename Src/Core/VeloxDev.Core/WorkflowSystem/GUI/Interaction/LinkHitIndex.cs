using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// A per-tree, lazily built AABB grid over the visible links' published curves, so a pointer-sized query only
/// visits the links whose drawn bounds can reach the point instead of walking the whole visible set.
/// </summary>
/// <remarks>
/// <para>
/// The index is a cache, never a source of truth: every query still runs the link's own
/// <see cref="LinkHitTestEx.HitTest(ILinkComponent, double, double, double)"/> (visibility + curve containment) and
/// the caller still applies the drag-preview and node-occlusion rules in <see cref="ITreeHelper.VisibleItems"/> order. What the
/// index contributes is the candidate set and its topmost-first order.
/// </para>
/// <para>
/// It is rebuilt from <see cref="ITreeHelper.VisibleItems"/> when that collection changes, and it follows a single
/// link's geometry through <see cref="ILinkCurveObservable.CurveChanged"/> — the curve a view publishes is the same
/// object hit-testing measures against, so a republish is exactly the invalidation signal. A tree whose links do not
/// implement <see cref="ILinkCurveObservable"/> (a custom link helper) is not indexed at all; the caller falls back
/// to the linear walk, which is the old, always-correct behaviour.
/// </para>
/// <para>
/// UI-thread affine, like <see cref="ITreeHelper.VisibleItems"/> and <see cref="PointerEventPool"/>: queries and the
/// curve publishes they follow run on the thread that owns the visible set. No lock is taken on either side.
/// </para>
/// </remarks>
internal sealed class LinkHitIndex
{
    private const double CellSize = 256d;

    private static readonly Comparison<Entry> TopmostFirst =
        static (left, right) => right.Order.CompareTo(left.Order);

    private readonly Dictionary<ILinkComponent, Entry> _entries = [];
    private readonly Dictionary<ILinkCurveObservable, Entry> _byObservable = [];
    private readonly Dictionary<CellKey, List<Entry>> _grid = [];
    private readonly List<Entry> _candidates = [];
    private readonly EventHandler _curveChanged;
    private readonly NotifyCollectionChangedEventHandler _collectionChanged;

    private ObservableCollection<IWorkflowComponent>? _collection;
    private ITreeHelper? _helper;

    /// <summary>
    /// The visible nodes, in visible-set order. Kept alongside the link grid so the occlusion rule can read the
    /// cards directly instead of walking every link in the mixed visible set to find them.
    /// </summary>
    internal List<INodeComponent> VisibleNodes { get; } = [];
    private bool _dirty = true;
    private bool _usable;
    private int _stamp;

    internal LinkHitIndex()
    {
        _curveChanged = OnCurveChanged;
        _collectionChanged = OnCollectionChanged;
    }

    /// <summary>Whether the last build found only links this index can follow.</summary>
    internal bool IsUsable => _usable;

    /// <summary>
    /// Fills <paramref name="buffer"/> with the visible links whose curve bounds can reach the point, topmost
    /// first. The caller applies the hit and occlusion rules; this method only narrows.
    /// </summary>
    /// <param name="helper">The tree helper whose visible set is being queried.</param>
    /// <param name="x">Point x, in the space the curves were published in.</param>
    /// <param name="y">Point y, same space.</param>
    /// <param name="radius">Reach either side of the drawn line.</param>
    /// <param name="buffer">The list to fill; it is cleared first.</param>
    /// <returns>
    /// The visible set this answer was computed from, or <see langword="null"/> when the helper has none. The caller
    /// uses it for the linear fallback, so the collection is read once per query.
    /// </returns>
    internal ObservableCollection<IWorkflowComponent>? CollectCandidates(
        ITreeHelper helper, double x, double y, double radius, List<ILinkComponent> buffer)
    {
        buffer.Clear();
        var items = helper.VisibleItems;
        if (items is null)
        {
            _usable = false;
            return null;
        }

        _helper = helper;
        if (!ReferenceEquals(_collection, items))
        {
            Subscribe(items);
            _dirty = true;
        }

        if (_dirty)
        {
            Rebuild(items);
        }

        if (!_usable) return items;

        var minX = x - radius;
        var maxX = x + radius;
        var minY = y - radius;
        var maxY = y + radius;
        var stamp = ++_stamp;
        _candidates.Clear();

        var minCellX = (int)Math.Floor(minX / CellSize);
        var maxCellX = (int)Math.Floor(maxX / CellSize);
        var minCellY = (int)Math.Floor(minY / CellSize);
        var maxCellY = (int)Math.Floor(maxY / CellSize);

        for (var cellX = minCellX; cellX <= maxCellX; cellX++)
        {
            for (var cellY = minCellY; cellY <= maxCellY; cellY++)
            {
                if (!_grid.TryGetValue(new CellKey(cellX, cellY), out var list)) continue;

                foreach (var entry in list)
                {
                    if (entry.Stamp == stamp) continue;
                    entry.Stamp = stamp;

                    // The cell is coarse; reject against the curve's own bounds so only plausible links remain.
                    if (entry.Right < minX || entry.Left > maxX || entry.Bottom < minY || entry.Top > maxY) continue;
                    _candidates.Add(entry);
                }
            }
        }

        if (_candidates.Count == 0) return items;

        // A helper replaced under a live entry invalidates the index; rebuild once so the next query is honest.
        foreach (var entry in _candidates)
        {
            if (!ReferenceEquals(entry.Link.GetHelper(), entry.Observable))
            {
                _dirty = true;
                _usable = false;
                return items;
            }
        }

        if (_candidates.Count > 1) _candidates.Sort(TopmostFirst);
        foreach (var entry in _candidates) buffer.Add(entry.Link);
        return items;
    }

    private void Subscribe(ObservableCollection<IWorkflowComponent> items)
    {
        if (_collection is not null) _collection.CollectionChanged -= _collectionChanged;
        _collection = items;
        _collection.CollectionChanged += _collectionChanged;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => _dirty = true;

    private void OnCurveChanged(object? sender, EventArgs e)
    {
        if (sender is not ILinkCurveObservable observable) return;
        if (!_byObservable.TryGetValue(observable, out var entry)) return;

        RemoveFromGrid(entry);
        var curve = entry.Target.Curve;
        if (curve is not null)
        {
            entry.SetBounds(curve.Bounds);
            InsertIntoGrid(entry);
        }
    }

    private void Rebuild(ObservableCollection<IWorkflowComponent> items)
    {
        foreach (var observable in _byObservable.Keys)
        {
            observable.CurveChanged -= _curveChanged;
        }

        _entries.Clear();
        _byObservable.Clear();
        _grid.Clear();
        _candidates.Clear();
        VisibleNodes.Clear();
        _stamp = 0;
        _dirty = false;
        _usable = true;

        var helper = _helper;
        if (helper is null) return;

        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is INodeComponent visibleNode)
            {
                VisibleNodes.Add(visibleNode);
                continue;
            }

            if (items[i] is not ILinkComponent link) continue;
            // The drag preview is indexed like any other link; the caller skips whichever instance is the current
            // preview. Skipping it here would leave a link unindexed if the preview identity changed after a build.

            if (link.GetHelper() is not ILinkHitTestable target)
            {
                // A link with no hit-test capability can never answer; it costs the index nothing.
                continue;
            }

            if (target is not ILinkCurveObservable observable)
            {
                // Unknown geometry changes: the index cannot stay honest, so this tree uses the linear walk.
                _usable = false;
                ClearSubscriptions();
                return;
            }

            if (_entries.TryGetValue(link, out var existing))
            {
                // The same link listed twice: its later position is the topmost one, matching the linear walk.
                existing.Order = i;
                continue;
            }

            var entry = new Entry(link, target, observable) { Order = i };
            var curve = target.Curve;
            if (curve is not null)
            {
                entry.SetBounds(curve.Bounds);
                InsertIntoGrid(entry);
            }

            _entries[link] = entry;
            _byObservable[observable] = entry;
            observable.CurveChanged += _curveChanged;
        }
    }

    private void ClearSubscriptions()
    {
        foreach (var observable in _byObservable.Keys)
        {
            observable.CurveChanged -= _curveChanged;
        }

        _entries.Clear();
        _byObservable.Clear();
        _grid.Clear();
        VisibleNodes.Clear();
    }

    private void InsertIntoGrid(Entry entry)
    {
        var minCellX = (int)Math.Floor(entry.Left / CellSize);
        var maxCellX = (int)Math.Floor(entry.Right / CellSize);
        var minCellY = (int)Math.Floor(entry.Top / CellSize);
        var maxCellY = (int)Math.Floor(entry.Bottom / CellSize);

        for (var cellX = minCellX; cellX <= maxCellX; cellX++)
        {
            for (var cellY = minCellY; cellY <= maxCellY; cellY++)
            {
                var key = new CellKey(cellX, cellY);
                if (!_grid.TryGetValue(key, out var list))
                {
                    list = [];
                    _grid[key] = list;
                }

                list.Add(entry);
            }
        }
    }

    private void RemoveFromGrid(Entry entry)
    {
        var minCellX = (int)Math.Floor(entry.Left / CellSize);
        var maxCellX = (int)Math.Floor(entry.Right / CellSize);
        var minCellY = (int)Math.Floor(entry.Top / CellSize);
        var maxCellY = (int)Math.Floor(entry.Bottom / CellSize);

        for (var cellX = minCellX; cellX <= maxCellX; cellX++)
        {
            for (var cellY = minCellY; cellY <= maxCellY; cellY++)
            {
                var key = new CellKey(cellX, cellY);
                if (!_grid.TryGetValue(key, out var list)) continue;
                list.Remove(entry);
                if (list.Count == 0) _grid.Remove(key);
            }
        }
    }

    private sealed class Entry(ILinkComponent link, ILinkHitTestable target, ILinkCurveObservable observable)
    {
        internal ILinkComponent Link { get; } = link;
        internal ILinkHitTestable Target { get; } = target;
        internal ILinkCurveObservable Observable { get; } = observable;
        internal int Order { get; set; }
        internal int Stamp { get; set; }
        internal double Left { get; private set; }
        internal double Top { get; private set; }
        internal double Right { get; private set; }
        internal double Bottom { get; private set; }

        internal void SetBounds(WorkflowBounds bounds)
        {
            Left = bounds.Left;
            Top = bounds.Top;
            Right = bounds.Left + bounds.Width;
            Bottom = bounds.Top + bounds.Height;
        }
    }
}

/// <summary>
/// The per-tree hit index, created on first use and kept as long as the tree lives — the same shape
/// <see cref="WorkflowInput"/> uses for its route.
/// </summary>
internal static class LinkHitIndexCache
{
    private static readonly ConditionalWeakTable<ITreeComponent, LinkHitIndex> Instances = new();

    internal static LinkHitIndex For(ITreeComponent tree)
        => Instances.GetValue(tree, static _ => new LinkHitIndex());
}
