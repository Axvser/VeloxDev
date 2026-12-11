using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>One slot descriptor: its type, owner node, channel, state, and (full scope) its connections.</summary>
public sealed class SnapshotSlot
{
    /// <summary>The snapshot-local id every other descriptor refers to.</summary>
    public int Id { get; set; }

    /// <summary>The archive wire name of the slot type.</summary>
    public string TypeKey { get; set; } = "";

    /// <summary>The archive wire name of the installed helper type, or <see langword="null"/> when it has none.</summary>
    public string? HelperTypeKey { get; set; }

    /// <summary>The owning node's descriptor id, or <see langword="null"/> when the slot has no parent.</summary>
    public int? ParentNodeId { get; set; }

    /// <summary>The slot's channel as an enum name (stable across builds).</summary>
    public string Channel { get; set; } = "";

    /// <summary>The slot's connection state as an enum name (stable across builds).</summary>
    public string State { get; set; } = "";

    /// <summary>The slot's own state as an archive fragment with every outward reference excluded.</summary>
    public string StateJson { get; set; } = "";

    /// <summary>Full scope only: the slot's anchor.</summary>
    public double AnchorX { get; set; }

    /// <summary>Full scope only: the slot's anchor.</summary>
    public double AnchorY { get; set; }

    /// <summary>Full scope only: the slot's anchor layer.</summary>
    public int AnchorLayer { get; set; }

    /// <summary>Full scope only: the descriptor ids of the slots this slot connects out to.</summary>
    public List<int> TargetSlotIds { get; set; } = [];

    /// <summary>Full scope only: the descriptor ids of the slots that connect in to this slot.</summary>
    public List<int> SourceSlotIds { get; set; } = [];
}
