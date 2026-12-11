using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>One node descriptor: its type, helper, position in the plan, and topology-free state.</summary>
/// <remarks>
/// The topology/UI members are only populated in <see cref="SnapshotScope.Full"/> scope. An engine snapshot leaves
/// them at their defaults and writes no tree, link, anchor, size or slot collection.
/// </remarks>
public sealed class SnapshotComponent
{
    /// <summary>The snapshot-local id every other descriptor refers to.</summary>
    public int Id { get; set; }

    /// <summary>The archive wire name of the node type.</summary>
    public string TypeKey { get; set; } = "";

    /// <summary>The archive wire name of the installed helper type, or <see langword="null"/> when it has none.</summary>
    public string? HelperTypeKey { get; set; }

    /// <summary>The live <c>RuntimeId</c> at capture time; diagnostic only — restore assigns fresh ones.</summary>
    public string? RuntimeId { get; set; }

    /// <summary>The node's plan drive order.</summary>
    public int Order { get; set; }

    /// <summary>The node's own state as an archive fragment with every outward reference excluded.</summary>
    public string StateJson { get; set; } = "";

    /// <summary>Full scope only: the owning tree's descriptor id.</summary>
    public int? TreeId { get; set; }

    /// <summary>Full scope only: the parent node's descriptor id, or <see langword="null"/> for a top-level node.</summary>
    public int? ParentId { get; set; }

    /// <summary>Full scope only: the node's canvas anchor.</summary>
    public double AnchorX { get; set; }

    /// <summary>Full scope only: the node's canvas anchor.</summary>
    public double AnchorY { get; set; }

    /// <summary>Full scope only: the node's canvas layer.</summary>
    public int AnchorLayer { get; set; }

    /// <summary>Full scope only: the node's size.</summary>
    public double SizeWidth { get; set; }

    /// <summary>Full scope only: the node's size.</summary>
    public double SizeHeight { get; set; }

    /// <summary>Full scope only: the descriptor ids of the slots the node owns.</summary>
    public List<int> SlotIds { get; set; } = [];
}
