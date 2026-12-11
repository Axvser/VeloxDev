using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>The tree descriptor; only present in <see cref="SnapshotScope.Full"/> scope.</summary>
public sealed class SnapshotTree
{
    /// <summary>The snapshot-local id every other descriptor refers to.</summary>
    public int Id { get; set; }

    /// <summary>The archive wire name of the tree type.</summary>
    public string TypeKey { get; set; } = "";

    /// <summary>The archive wire name of the installed helper type, or <see langword="null"/> when it has none.</summary>
    public string? HelperTypeKey { get; set; }

    /// <summary>The tree's own state as an archive fragment with every topology member excluded.</summary>
    public string StateJson { get; set; } = "";

    /// <summary>The canvas layout width.</summary>
    public double LayoutWidth { get; set; }

    /// <summary>The canvas layout height.</summary>
    public double LayoutHeight { get; set; }

    /// <summary>The canvas layout offset on the horizontal axis.</summary>
    public double LayoutOffsetX { get; set; }

    /// <summary>The canvas layout offset on the vertical axis.</summary>
    public double LayoutOffsetY { get; set; }

    /// <summary>The canvas layout scale.</summary>
    public double LayoutScale { get; set; }

    /// <summary>The descriptor ids of the tree's nodes, in collection order.</summary>
    public List<int> NodeIds { get; set; } = [];

    /// <summary>The descriptor ids of the tree's links, in collection order.</summary>
    public List<int> LinkIds { get; set; } = [];
}
