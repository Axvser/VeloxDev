using System;
using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>
/// A snapshot of workflow nodes selected together, with the canvas-local margin around their bounding box.
/// </summary>
/// <remarks>
/// <para>
/// The group records the nodes selected when it was created; later changes to the tree do not add or remove
/// members. Operations act only on the recorded nodes that are still attached to <see cref="Tree"/>.
/// </para>
/// <para>
/// <see cref="Margin"/> is fixed at creation and expands the current node bounds on every side in the canvas-local
/// frame used by <see cref="Bounds"/>. It does not change which nodes were selected.
/// </para>
/// </remarks>
public sealed class NodeGroup
{
    private readonly INodeComponent[] _nodes;

    internal NodeGroup(ITreeComponent tree, INodeComponent[] nodes, double margin)
    {
        Tree = tree;
        _nodes = nodes;
        Margin = margin;
    }

    /// <summary>The tree that owns the group nodes.</summary>
    public ITreeComponent Tree { get; }

    /// <summary>The nodes selected at creation, in tree order.</summary>
    public IReadOnlyList<INodeComponent> Nodes => _nodes;

    /// <summary>The number of selected nodes.</summary>
    public int Count => _nodes.Length;

    /// <summary>The canvas-local margin expanded around the nodes' content bounds, fixed when the group was created.</summary>
    public double Margin { get; }

    /// <summary>
    /// The current bounds of the attached group nodes expanded by <see cref="Margin"/> on every side, in the
    /// canvas-local frame.
    /// </summary>
    /// <remarks>
    /// Returns <see cref="Viewport.Empty"/> when no group node is attached or no attached node has finite geometry.
    /// </remarks>
    public Viewport Bounds
    {
        get
        {
            if (!TryGetContentBounds(out var minX, out var minY, out var maxX, out var maxY))
            {
                return Viewport.Empty;
            }

            return new Viewport(
                minX - Margin,
                minY - Margin,
                maxX - minX + Margin * 2d,
                maxY - minY + Margin * 2d);
        }
    }

    internal List<INodeComponent> CollectAttached()
    {
        var nodes = new List<INodeComponent>(_nodes.Length);
        var seen = new HashSet<INodeComponent>(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        foreach (var node in _nodes)
        {
            if (node is not null && node.Parent == Tree && seen.Add(node)) nodes.Add(node);
        }

        return nodes;
    }

    internal List<INodeComponent> CollectAttachedWithGeometry()
    {
        var nodes = new List<INodeComponent>(_nodes.Length);
        var seen = new HashSet<INodeComponent>(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        foreach (var node in _nodes)
        {
            if (node is null || node.Parent != Tree || !seen.Add(node)) continue;

            var anchor = node.Anchor;
            var size = node.Size;
            if (!IsFinite(anchor.Horizontal) || !IsFinite(anchor.Vertical)
                || !IsFinite(size.Width) || !IsFinite(size.Height))
            {
                continue;
            }

            nodes.Add(node);
        }

        return nodes;
    }

    internal bool TryGetContentBounds(out double minX, out double minY, out double maxX, out double maxY)
        => TryGetContentBounds(CollectAttachedWithGeometry(), out minX, out minY, out maxX, out maxY);

    internal static bool TryGetContentBounds(
        IReadOnlyList<INodeComponent> nodes,
        out double minX,
        out double minY,
        out double maxX,
        out double maxY)
    {
        minX = double.PositiveInfinity;
        minY = double.PositiveInfinity;
        maxX = double.NegativeInfinity;
        maxY = double.NegativeInfinity;
        var found = false;
        foreach (var node in nodes)
        {
            var anchor = node.Anchor;
            var size = node.Size;
            if (!IsFinite(anchor.Horizontal) || !IsFinite(anchor.Vertical)
                || !IsFinite(size.Width) || !IsFinite(size.Height))
            {
                continue;
            }

            found = true;
            minX = Math.Min(minX, anchor.Horizontal);
            minY = Math.Min(minY, anchor.Vertical);
            maxX = Math.Max(maxX, anchor.Horizontal + size.Width);
            maxY = Math.Max(maxY, anchor.Vertical + size.Height);
        }

        return found;
    }

    internal static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
