using System.Collections.Generic;
using System.Linq;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>Captures the anchors at the start of a pointer move gesture and submits its net displacement as one undoable step.</summary>
/// <remarks>
/// The moving frames call <see cref="WorkflowNodeEx.StandardMove(INodeComponent, double, double)"/> directly so
/// the pointer gesture stays live and creates no history entries while it is moving. Call <see cref="Begin(ITreeComponent, IEnumerable{INodeComponent})"/>
/// on pointer press and <see cref="Commit"/> on release, capture loss or teardown. <see cref="Commit"/> submits a single
/// <see cref="ActionPair"/> only when at least one node's world anchor differs from the captured one; a zero-displacement
/// gesture leaves the history untouched. A failed submit propagates to the caller with both history stacks unchanged.
/// </remarks>
public sealed class NodeMoveGesture
{
    private readonly ITreeComponent _tree;
    private readonly List<NodeMoveEntry> _entries;
    private bool _closed;

    private NodeMoveGesture(ITreeComponent tree, List<NodeMoveEntry> entries)
    {
        _tree = tree;
        _entries = entries;
    }

    /// <summary>Begins a gesture for one node attached to <paramref name="tree"/>.</summary>
    /// <param name="tree">The tree that owns the node.</param>
    /// <param name="node">The node being dragged; <see langword="null"/> or a detached node returns <see langword="null"/>.</param>
    /// <returns>The gesture, or <see langword="null"/> when the node is not attached to <paramref name="tree"/>.</returns>
    /// <exception cref="System.ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    public static NodeMoveGesture? Begin(ITreeComponent tree, INodeComponent? node)
    {
        if (tree is null) throw new System.ArgumentNullException(nameof(tree));
        if (node is null || !ReferenceEquals(node.Parent, tree)) return null;
        return Begin(tree, [node]);
    }

    /// <summary>Begins a gesture for one node.</summary>
    /// <param name="node">The node being dragged.</param>
    /// <returns>The gesture, or <see langword="null"/> when the node is not attached to a tree.</returns>
    public static NodeMoveGesture? Begin(INodeComponent? node)
        => node?.Parent is { } tree ? Begin(tree, [node]) : null;

    /// <summary>Begins a gesture for a group of nodes attached to <paramref name="tree"/>.</summary>
    /// <param name="tree">The tree that owns the nodes.</param>
    /// <param name="nodes">The nodes being dragged; detached nodes and duplicates are ignored.</param>
    /// <returns>The gesture; committing it is a no-op when no listed node is attached or moved.</returns>
    /// <exception cref="System.ArgumentNullException"><paramref name="tree"/> or <paramref name="nodes"/> is <see langword="null"/>.</exception>
    public static NodeMoveGesture Begin(ITreeComponent tree, IEnumerable<INodeComponent> nodes)
    {
        if (tree is null) throw new System.ArgumentNullException(nameof(tree));
        if (nodes is null) throw new System.ArgumentNullException(nameof(nodes));

        var entries = new List<NodeMoveEntry>();
        var seen = new HashSet<INodeComponent>(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        foreach (var node in nodes)
        {
            if (node is null || !ReferenceEquals(node.Parent, tree)) continue;
            if (!seen.Add(node)) continue;
            entries.Add(new NodeMoveEntry(node, Snapshot(node)));
        }

        return new NodeMoveGesture(tree, entries);
    }

    /// <summary>Submits the gesture's net displacement as one undoable step.</summary>
    /// <returns><see langword="true"/> when a step was submitted; <see langword="false"/> when the gesture was already closed or nothing moved.</returns>
    /// <remarks>
    /// A second call after the gesture is closed returns <see langword="false"/>, so release and capture-loss
    /// callbacks may both call it. Nodes that left the tree during the gesture are omitted.
    /// </remarks>
    public bool Commit()
    {
        if (_closed) return false;
        _closed = true;

        var changed = new List<NodeMoveEntry>();
        foreach (var entry in _entries)
        {
            if (!ReferenceEquals(entry.Node.Parent, _tree)) continue;
            if (!_tree.Nodes.Contains(entry.Node)) continue;
            var current = Snapshot(entry.Node);
            if (current.Equals(entry.From)) continue;
            entry.To = current;
            changed.Add(entry);
        }

        if (changed.Count == 0) return false;

        var moves = changed.ToArray();
        _tree.GetHelper().Submit(new ActionPair(
            () =>
            {
                foreach (var move in moves) move.Node.StandardSetAnchor(move.To!);
            },
            () =>
            {
                foreach (var move in moves) move.Node.StandardSetAnchor(move.From);
            }));
        return true;
    }

    /// <summary>Closes the gesture without submitting anything.</summary>
    public void Abandon() => _closed = true;

    private static Anchor Snapshot(INodeComponent node)
    {
        var world = node.GetWorldAnchor();
        return new Anchor(world.Horizontal, world.Vertical, world.Layer);
    }
}
