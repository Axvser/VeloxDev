using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>The single node-selection channel of one tree.</summary>
/// <remarks>
/// <para>
/// A tree has exactly one selection channel. It stores node references that are still attached to the tree;
/// membership is independent of count (one node is still an active group selection). Links are never members.
/// The channel owns membership reconciliation: nodes removed from the tree (collection change, Reset,
/// <c>Parent</c> change, <c>Deleted</c> event or a replaced <c>Nodes</c> collection) leave the selection.
/// </para>
/// <para>
/// The channel is runtime state, never serialized. Loading or replacing a tree starts with an empty selection.
/// <see cref="Changed"/> fires when membership or active state changes; <see cref="BoundsChanged"/> fires when
/// the collapsed selection bounds may have changed (anchor, size, layer, tree layout scale).
/// </para>
/// </remarks>
public sealed class WorkflowSelection
{
    private static readonly ConditionalWeakTable<ITreeComponent, WorkflowSelection> Instances = new();
    private static readonly ConditionalWeakTable<INodeComponent, SelectionOwner> Owners = new();
    private static readonly object OwnersGate = new();

    private readonly ITreeComponent _tree;
    private readonly object _gate = new();
    private INodeComponent[] _nodes = Array.Empty<INodeComponent>();
    private long _revision;
    private ObservableCollection<INodeComponent>? _observedNodes;
    private CanvasLayout? _observedLayout;

    private WorkflowSelection(ITreeComponent tree)
    {
        _tree = tree;
        AttachTree();
    }

    /// <summary>Returns the selection channel of <paramref name="tree"/>, creating it on first use.</summary>
    /// <param name="tree">The tree that owns the channel.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    public static WorkflowSelection For(ITreeComponent tree)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        return Instances.GetValue(tree, static owner => new WorkflowSelection(owner));
    }

    /// <summary>The tree this channel belongs to.</summary>
    public ITreeComponent Tree => _tree;

    /// <summary>Monotonic revision raised whenever membership changes.</summary>
    public long Revision
    {
        get { lock (_gate) return _revision; }
    }

    /// <summary>A copy of the currently selected attached nodes, in selection order.</summary>
    public IReadOnlyList<INodeComponent> Nodes
    {
        get
        {
            lock (_gate)
            {
                if (_nodes.Length == 0) return Array.Empty<INodeComponent>();
                var copy = new INodeComponent[_nodes.Length];
                Array.Copy(_nodes, copy, copy.Length);
                return copy;
            }
        }
    }

    /// <summary>The number of selected nodes.</summary>
    public int Count
    {
        get { lock (_gate) return _nodes.Length; }
    }

    /// <summary>Whether the channel is active; a single selected node is still an active selection.</summary>
    public bool IsActive => Count > 0;

    /// <summary>Whether <paramref name="node"/> is selected in this channel.</summary>
    public bool IsSelected(INodeComponent? node)
    {
        if (node is null) return false;
        lock (_gate)
        {
            for (var i = 0; i < _nodes.Length; i++)
                if (ReferenceEquals(_nodes[i], node)) return true;
            return false;
        }
    }

    /// <summary>Raised after membership or active state changes.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised when the collapsed bounds of the selected nodes may have changed.</summary>
    public event EventHandler? BoundsChanged;

    /// <summary>Raised for every node that leaves the selection (explicit removal, deletion or detachment).</summary>
    public event EventHandler<INodeComponent>? MemberRemoved;

    /// <summary>Replaces the selection with the attached nodes from <paramref name="nodes"/>.</summary>
    /// <param name="nodes">The new members; nodes not attached to the tree are ignored; duplicates are removed.</param>
    /// <returns>The number of members after replacement.</returns>
    public int Set(IEnumerable<INodeComponent>? nodes)
    {
        var next = new List<INodeComponent>();
        if (nodes is not null)
        {
            var seen = new HashSet<INodeComponent>(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
            foreach (var node in nodes)
            {
                if (node is null || !IsAttached(node)) continue;
                if (seen.Add(node)) next.Add(node);
            }
        }
        Apply(next.ToArray());
        return Count;
    }

    /// <summary>Adds attached nodes to the selection without removing current members.</summary>
    /// <param name="nodes">Nodes to add; detached nodes and duplicates are ignored.</param>
    /// <returns>The number of newly added nodes.</returns>
    public int Add(IEnumerable<INodeComponent>? nodes)
    {
        if (nodes is null) return 0;
        INodeComponent[] next;
        int added;
        lock (_gate)
        {
            var current = _nodes;
            var combined = new List<INodeComponent>(current.Length);
            combined.AddRange(current);
            added = 0;
            foreach (var node in nodes)
            {
                if (node is null || !IsAttached(node)) continue;
                if (ContainsReference(current, node) || ContainsReference(combined, node)) continue;
                combined.Add(node);
                added++;
            }
            if (added == 0) return 0;
            next = combined.ToArray();
        }
        Apply(next);
        return added;
    }

    /// <summary>Removes nodes from the selection.</summary>
    /// <param name="nodes">Nodes to remove; nodes not selected are ignored.</param>
    /// <returns>The number of removed members.</returns>
    public int Remove(IEnumerable<INodeComponent>? nodes)
    {
        if (nodes is null) return 0;
        var list = new List<INodeComponent>();
        foreach (var node in nodes)
            if (node is not null) list.Add(node);
        return RemoveInternal(list);
    }

    /// <summary>Clears the selection.</summary>
    /// <returns>The number of removed members.</returns>
    public int Clear() => RemoveInternal(null);

    /// <summary>Removes selected nodes from every tree channel they belong to, including detached nodes.</summary>
    /// <param name="nodes">Nodes to release.</param>
    /// <returns>The number of removed members.</returns>
    public static int RemoveFromAny(IEnumerable<INodeComponent>? nodes)
    {
        if (nodes is null) return 0;
        var groups = new List<(WorkflowSelection Selection, List<INodeComponent> Nodes)>();
        lock (OwnersGate)
        {
            foreach (var node in nodes)
            {
                if (node is null) continue;
                if (!Owners.TryGetValue(node, out var owner)) continue;
                if (owner.Selection is not { } weak || !weak.TryGetTarget(out var selection)) continue;
                var group = groups.Find(g => ReferenceEquals(g.Selection, selection));
                if (group.Selection is null)
                {
                    group = (selection, new List<INodeComponent>());
                    groups.Add(group);
                }
                group.Nodes.Add(node);
            }
        }

        var removed = 0;
        foreach (var group in groups)
            removed += group.Selection.RemoveInternal(group.Nodes);
        return removed;
    }

    /// <summary>Returns the collapsed canvas-local bounds of the selected nodes expanded by <paramref name="margin"/>.</summary>
    /// <param name="margin">Padding added on all four sides, in collapsed canvas-local units.</param>
    /// <returns>The bounds, or <see cref="Viewport.Empty"/> when no node is selected.</returns>
    public Viewport GetBounds(double margin = 0d)
    {
        var nodes = Nodes;
        if (nodes.Count == 0) return Viewport.Empty;

        double left = double.MaxValue, top = double.MaxValue;
        double right = double.MinValue, bottom = double.MinValue;
        foreach (var node in nodes)
        {
            var anchor = node.Anchor;
            var size = node.Size;
            if (!IsFinite(anchor.Horizontal) || !IsFinite(anchor.Vertical)
                || !IsFinite(size.Width) || !IsFinite(size.Height))
            {
                continue;
            }
            left = Math.Min(left, anchor.Horizontal);
            top = Math.Min(top, anchor.Vertical);
            right = Math.Max(right, anchor.Horizontal + size.Width);
            bottom = Math.Max(bottom, anchor.Vertical + size.Height);
        }

        if (!IsFinite(left) || !IsFinite(top) || !IsFinite(right) || !IsFinite(bottom))
            return Viewport.Empty;

        var pad = IsFinite(margin) && margin > 0d ? margin : 0d;
        return new Viewport(left - pad, top - pad,
            Math.Max(1d, right - left + pad * 2d),
            Math.Max(1d, bottom - top + pad * 2d));
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private void Apply(INodeComponent[] next)
    {
        INodeComponent[] previous;
        List<INodeComponent>? removed = null;
        List<INodeComponent>? added = null;
        EventHandler? changed;
        EventHandler? boundsChanged;

        lock (_gate)
        {
            previous = _nodes;
            if (SameMembers(previous, next)) return;

            removed = new List<INodeComponent>();
            added = new List<INodeComponent>();
            foreach (var node in previous)
                if (!ContainsReference(next, node)) removed.Add(node);
            foreach (var node in next)
                if (!ContainsReference(previous, node)) added.Add(node);

            _nodes = next;
            _revision++;
            UpdateOwners(previous, next);
            UpdateNodeSubscriptions(removed, added);
            changed = Changed;
            boundsChanged = BoundsChanged;
        }

        var memberRemoved = MemberRemoved;
        if (memberRemoved is not null && removed is not null)
        {
            foreach (var node in removed)
                memberRemoved.Invoke(this, node);
        }

        changed?.Invoke(this, EventArgs.Empty);
        boundsChanged?.Invoke(this, EventArgs.Empty);
    }

    private int RemoveInternal(IReadOnlyCollection<INodeComponent>? toRemove)
    {
        INodeComponent[] previous;
        INodeComponent[] next;
        List<INodeComponent>? removed;
        EventHandler? changed;
        EventHandler? boundsChanged;

        lock (_gate)
        {
            previous = _nodes;
            if (previous.Length == 0) return 0;

            var kept = new List<INodeComponent>(previous.Length);
            removed = new List<INodeComponent>();
            foreach (var node in previous)
            {
                if (toRemove is null || ContainsReference(toRemove, node)) removed.Add(node);
                else kept.Add(node);
            }

            if (removed.Count == 0) return 0;

            next = kept.ToArray();
            _nodes = next;
            _revision++;
            UpdateOwners(previous, next);
            UpdateNodeSubscriptions(removed, null);
            changed = Changed;
            boundsChanged = BoundsChanged;
        }

        var memberRemoved = MemberRemoved;
        if (memberRemoved is not null)
        {
            foreach (var node in removed!)
                memberRemoved.Invoke(this, node);
        }

        changed?.Invoke(this, EventArgs.Empty);
        boundsChanged?.Invoke(this, EventArgs.Empty);
        return removed!.Count;
    }

    private void AttachTree()
    {
        _observedNodes = _tree.Nodes;
        if (_observedNodes is not null) _observedNodes.CollectionChanged += OnNodesChanged;
        _tree.PropertyChanged += OnTreePropertyChanged;
        _observedLayout = _tree.Layout;
        if (_observedLayout is not null) _observedLayout.PropertyChanged += OnLayoutPropertyChanged;
    }

    private void OnTreePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ITreeComponent.Nodes)) return;
        if (_observedNodes is not null) _observedNodes.CollectionChanged -= OnNodesChanged;
        _observedNodes = _tree.Nodes;
        if (_observedNodes is not null) _observedNodes.CollectionChanged += OnNodesChanged;
        Clear();
    }

    private void OnLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CanvasLayout.Scale))
            BoundsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnNodesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Remove:
            case NotifyCollectionChangedAction.Replace:
                if (e.OldItems is null) return;
                var removed = new List<INodeComponent>(e.OldItems.Count);
                foreach (var item in e.OldItems)
                    if (item is INodeComponent node) removed.Add(node);
                if (removed.Count > 0) RemoveInternal(removed);
                break;
            case NotifyCollectionChangedAction.Reset:
                ReconcileWithTree();
                break;
        }
    }

    private void ReconcileWithTree()
    {
        var current = Nodes;
        if (current.Count == 0) return;
        var keep = new List<INodeComponent>(current.Count);
        var removed = new List<INodeComponent>();
        foreach (var node in current)
        {
            if (IsAttached(node)) keep.Add(node);
            else removed.Add(node);
        }
        if (removed.Count > 0) RemoveInternal(removed);
    }

    private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not INodeComponent node) return;
        if (e.PropertyName == nameof(INodeComponent.Parent))
        {
            if (!ReferenceEquals(node.Parent, _tree)) RemoveInternal(new[] { node });
            return;
        }
        if (e.PropertyName is nameof(INodeComponent.Anchor) or nameof(INodeComponent.Size))
            BoundsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnNodeDeleted(object? sender, NodeEventArgs e)
    {
        if (e.Node is not null) RemoveInternal(new[] { e.Node });
    }

    private void UpdateNodeSubscriptions(List<INodeComponent>? removed, List<INodeComponent>? added)
    {
        if (removed is not null)
        {
            foreach (var node in removed)
            {
                node.PropertyChanged -= OnNodePropertyChanged;
                if (node.GetHelper() is INodeEvents events) events.Deleted -= OnNodeDeleted;
            }
        }
        if (added is not null)
        {
            foreach (var node in added)
            {
                node.PropertyChanged += OnNodePropertyChanged;
                if (node.GetHelper() is INodeEvents events) events.Deleted += OnNodeDeleted;
            }
        }
    }

    private void UpdateOwners(INodeComponent[] previous, INodeComponent[] next)
    {
        lock (OwnersGate)
        {
            foreach (var node in previous)
                if (!ContainsReference(next, node)) Owners.Remove(node);
            foreach (var node in next)
            {
                var owner = Owners.GetValue(node, static _ => new SelectionOwner());
                owner.Selection = new WeakReference<WorkflowSelection>(this);
            }
        }
    }

    private bool IsAttached(INodeComponent node)
    {
        if (!ReferenceEquals(node.Parent, _tree)) return false;
        var nodes = _tree.Nodes;
        if (nodes is null) return false;
        for (var i = 0; i < nodes.Count; i++)
            if (ReferenceEquals(nodes[i], node)) return true;
        return false;
    }

    private static bool SameMembers(INodeComponent[] left, INodeComponent[] right)
    {
        if (left.Length != right.Length) return false;
        for (var i = 0; i < left.Length; i++)
            if (!ReferenceEquals(left[i], right[i])) return false;
        return true;
    }

    private static bool ContainsReference(IReadOnlyCollection<INodeComponent> nodes, INodeComponent node)
    {
        foreach (var candidate in nodes)
            if (ReferenceEquals(candidate, node)) return true;
        return false;
    }

    private static bool ContainsReference(INodeComponent[] nodes, INodeComponent node)
    {
        for (var i = 0; i < nodes.Length; i++)
            if (ReferenceEquals(nodes[i], node)) return true;
        return false;
    }
}
