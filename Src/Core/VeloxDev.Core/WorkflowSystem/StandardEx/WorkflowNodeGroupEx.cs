using System;
using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>Creates and operates on snapshots of selected workflow nodes.</summary>
public static class WorkflowNodeGroupEx
{
    /// <summary>
    /// Creates a node group from every node intersecting <paramref name="viewport"/>.
    /// </summary>
    /// <param name="tree">The tree to select nodes from.</param>
    /// <param name="viewport">The selection rectangle in the canvas-local frame used by <see cref="INodeComponent.Anchor"/>.</param>
    /// <param name="margin">The finite, non-negative canvas-local margin expanded around the group bounds.</param>
    /// <returns>The selected nodes in tree order, with <paramref name="margin"/> stored on the group.</returns>
    /// <remarks>
    /// A node is selected when its current canvas-local bounds intersect <paramref name="viewport"/>; the margin
    /// affects the group bounds only and does not add nodes outside the viewport. The group is a snapshot: nodes
    /// added or moved into the viewport later are not members.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="margin"/> is negative, NaN or infinite.</exception>
    public static NodeGroup SelectGroup(this ITreeComponent tree, Viewport viewport, double margin = 0d)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        ValidateMargin(margin);

        var selected = new List<INodeComponent>();
        var seen = new HashSet<INodeComponent>(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        foreach (var node in tree.Nodes)
        {
            if (node is null || !seen.Add(node)) continue;

            var anchor = node.Anchor;
            var size = node.Size;
            if (!NodeGroup.IsFinite(anchor.Horizontal) || !NodeGroup.IsFinite(anchor.Vertical)
                || !NodeGroup.IsFinite(size.Width) || !NodeGroup.IsFinite(size.Height))
            {
                continue;
            }

            if (!viewport.IntersectsWith(anchor.Horizontal, anchor.Vertical, size.Width, size.Height)) continue;
            selected.Add(node);
        }

        return new NodeGroup(tree, selected.ToArray(), margin);
    }

    /// <summary>
    /// Creates a node group from an explicit set of nodes attached to <paramref name="tree"/>.
    /// </summary>
    /// <param name="tree">The tree that owns the nodes.</param>
    /// <param name="nodes">The nodes to include; null, duplicate and detached nodes are ignored.</param>
    /// <param name="margin">The finite, non-negative canvas-local margin expanded around the group bounds.</param>
    /// <returns>The attached nodes in tree order, with <paramref name="margin"/> stored on the group.</returns>
    /// <remarks>
    /// The group is a snapshot of the matching nodes at creation. Use this overload when the caller already knows
    /// the exact node set; unlike the viewport overload it never includes other nodes lying inside the bounds.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> or <paramref name="nodes"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="margin"/> is negative, NaN or infinite.</exception>
    public static NodeGroup SelectGroup(
        this ITreeComponent tree,
        IReadOnlyList<INodeComponent> nodes,
        double margin = 0d)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (nodes is null) throw new ArgumentNullException(nameof(nodes));
        ValidateMargin(margin);

        var wanted = new HashSet<INodeComponent>(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        foreach (var node in nodes)
        {
            if (node is not null) wanted.Add(node);
        }

        var selected = new List<INodeComponent>();
        if (wanted.Count > 0)
        {
            var seen = new HashSet<INodeComponent>(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
            foreach (var node in tree.Nodes)
            {
                if (node is not null && wanted.Contains(node) && seen.Add(node)) selected.Add(node);
            }
        }

        return new NodeGroup(tree, selected.ToArray(), margin);
    }

    /// <summary>
    /// Deletes every attached group node and all connections touching them as one undoable step.
    /// </summary>
    /// <param name="group">The group to delete.</param>
    /// <returns>The number of nodes actually deleted.</returns>
    /// <remarks>
    /// Every link touching a deleted node is removed with it, including links whose other endpoint stays in the
    /// tree. Undo restores the removed nodes in their original tree order together with their slots and links.
    /// A node whose helper vetoes deletion by setting <see cref="WorkflowEventHandle.PreventDefault"/> in its
    /// <c>Deleting</c> hook is left untouched, and its links to other deleted nodes are still removed because the
    /// other endpoint leaves the tree. Nodes detached before the call are skipped.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="group"/> is <see langword="null"/>.</exception>
    public static int Delete(this NodeGroup group)
    {
        if (group is null) throw new ArgumentNullException(nameof(group));

        var tree = group.Tree;
        if (group.Count == 0) return 0;

        var wanted = new HashSet<INodeComponent>(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        foreach (var node in group.Nodes)
        {
            if (node is not null) wanted.Add(node);
        }

        if (wanted.Count == 0) return 0;

        var deleteNodes = new List<INodeComponent>();
        var originalIndices = new Dictionary<INodeComponent, int>(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        var deletedEvents = new List<(INodeEvents? Events, WorkflowEventHandle Handle)>();
        for (var nodeIndex = 0; nodeIndex < tree.Nodes.Count; nodeIndex++)
        {
            var node = tree.Nodes[nodeIndex];
            if (node is null || !wanted.Contains(node) || originalIndices.ContainsKey(node)) continue;

            var events = node.GetHelper() as INodeEvents;
            var handle = events?.RaiseDeleting() ?? new WorkflowEventHandle();
            if (handle.PreventDefault) continue;

            originalIndices[node] = nodeIndex;
            deleteNodes.Add(node);
            deletedEvents.Add((events, handle));
        }

        if (deleteNodes.Count == 0) return 0;

        var linkSet = new HashSet<ILinkComponent>(WorkflowReferenceEqualityComparer<ILinkComponent>.Instance);
        foreach (var node in deleteNodes)
        {
            foreach (var slot in node.Slots)
            {
                if (slot is null) continue;

                foreach (var target in slot.Targets)
                {
                    if (target.Parent?.Parent == tree
                        && tree.LinksMap.TryGetValue(slot, out var targets)
                        && targets.TryGetValue(target, out var link))
                    {
                        linkSet.Add(link);
                    }
                }

                foreach (var source in slot.Sources)
                {
                    if (source.Parent?.Parent == tree
                        && tree.LinksMap.TryGetValue(source, out var sources)
                        && sources.TryGetValue(slot, out var link))
                    {
                        linkSet.Add(link);
                    }
                }
            }
        }

        var removedLinks = new List<ILinkComponent>();
        foreach (var link in tree.Links)
        {
            if (link is not null && linkSet.Contains(link)) removedLinks.Add(link);
        }

        var affectedSlots = new List<ISlotComponent>();
        var affectedSet = new HashSet<ISlotComponent>(WorkflowReferenceEqualityComparer<ISlotComponent>.Instance);
        foreach (var node in deleteNodes)
        {
            foreach (var slot in node.Slots)
            {
                if (slot is not null && affectedSet.Add(slot)) affectedSlots.Add(slot);
            }
        }

        foreach (var link in removedLinks)
        {
            if (link.Sender is { } sender && affectedSet.Add(sender)) affectedSlots.Add(sender);
            if (link.Receiver is { } receiver && affectedSet.Add(receiver)) affectedSlots.Add(receiver);
        }

        var restoreOrder = new List<INodeComponent>(deleteNodes);
        restoreOrder.Sort((left, right) => originalIndices[left].CompareTo(originalIndices[right]));
        var snapshotLinks = new List<ILinkComponent>(removedLinks);

        tree.GetHelper().Submit(new ActionPair(
            () =>
            {
                foreach (var link in snapshotLinks)
                {
                    WorkflowLinkEx.RemoveLinkFromTree(tree, link);
                }

                foreach (var node in deleteNodes)
                {
                    foreach (var slot in node.Slots)
                    {
                        if (slot is not null) slot.Parent = null;
                    }

                    tree.Nodes.Remove(node);
                    node.Parent = null;
                }

                foreach (var slot in affectedSlots) slot.GetHelper().UpdateState();
            },
            () =>
            {
                foreach (var node in restoreOrder)
                {
                    node.Parent = tree;
                    if (!tree.Nodes.Contains(node))
                    {
                        var index = Math.Min(originalIndices[node], tree.Nodes.Count);
                        tree.Nodes.Insert(Math.Max(0, index), node);
                    }

                    foreach (var slot in node.Slots)
                    {
                        if (slot is not null) slot.Parent = node;
                    }
                }

                foreach (var link in snapshotLinks)
                {
                    WorkflowLinkEx.RestoreLinkToTree(tree, link);
                }

                foreach (var slot in affectedSlots) slot.GetHelper().UpdateState();
                foreach (var node in restoreOrder)
                {
                    node.OnPropertyChanged(nameof(node.Slots));
                    foreach (var slot in node.Slots)
                    {
                        if (slot is null) continue;
                        slot.OnPropertyChanged(nameof(slot.Targets));
                        slot.OnPropertyChanged(nameof(slot.Sources));
                        slot.GetHelper().UpdateState();
                    }
                }
            }));

        foreach (var (events, handle) in deletedEvents)
        {
            events?.RaiseDeleted(handle);
        }

        return deleteNodes.Count;
    }

    /// <summary>
    /// Moves every attached group node by <paramref name="offset"/> in the canvas-local frame.
    /// </summary>
    /// <param name="group">The group to move.</param>
    /// <param name="offset">The canvas-local delta applied to every attached group node.</param>
    /// <returns>The number of nodes whose position changed; nodes vetoed by their moving hooks are not counted.</returns>
    /// <remarks>
    /// Each node takes the same path as a view-space drag through its helper, scaling the delta to world anchors,
    /// respecting the per-node moving hooks and marking the tree dirty. Moving is not undoable, matching node drags
    /// and <c>MoveCommand</c>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="group"/> or <paramref name="offset"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> has a NaN or infinite component.</exception>
    public static int Move(this NodeGroup group, Offset offset)
    {
        if (group is null) throw new ArgumentNullException(nameof(group));
        if (offset is null) throw new ArgumentNullException(nameof(offset));
        if (!NodeGroup.IsFinite(offset.Horizontal) || !NodeGroup.IsFinite(offset.Vertical))
        {
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "Offset components must be finite.");
        }

        var moved = 0;
        var nodes = group.RawNodes;
        for (var index = 0; index < nodes.Length; index++)
        {
            var node = nodes[index];
            if (node is null || node.Parent != group.Tree) continue;

            WorkflowNodeEx.ReadWorldAnchor(node, out var beforeX, out var beforeY, out _);
            var helper = node.GetHelper();
            if (helper is INodeDeltaMove delta) delta.MoveBy(offset.Horizontal, offset.Vertical);
            else helper.Move(offset);
            WorkflowNodeEx.ReadWorldAnchor(node, out var afterX, out var afterY, out _);
            if (beforeX != afterX || beforeY != afterY) moved++;
        }

        return moved;
    }

    private static void ValidateMargin(double margin)
    {
        if (!NodeGroup.IsFinite(margin) || margin < 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(margin), margin, "Margin must be finite and non-negative.");
        }
    }
}
