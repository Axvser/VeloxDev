using System.Collections.Generic;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Serialization;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>
/// One versioned, component-free document describing a diagram or the executable part of it.
/// </summary>
/// <remarks>
/// <para>
/// The document never writes an object graph: every component is a descriptor with a snapshot-local integer id,
/// and every reference between descriptors is one of those ids. A cyclic or shared topology is therefore just a
/// pair of numbers, and capture and restore never recurse.
/// </para>
/// <para>
/// <see cref="Plan"/> is deliberately component-free. The immutable <c>EngineGraph</c> is not stored — the restored
/// <see cref="GraphPlan"/> derives it again, so a snapshot stays valid across an engine-id refactor as long as the
/// plan topology is unchanged.
/// </para>
/// </remarks>
[Archivable]
public sealed class WorkflowSnapshot
{
    /// <summary>The snapshot schema this build reads and writes.</summary>
    public const int CurrentVersion = 1;

    /// <summary>The schema version this document was written with.</summary>
    /// <remarks>A document from a newer build is rejected before any component is created.</remarks>
    public int Version { get; set; } = CurrentVersion;

    /// <summary>How much of the diagram this document carries.</summary>
    public SnapshotScope Scope { get; set; }

    /// <summary>The run the captured checkpoint belongs to, when one was captured.</summary>
    public string? RunId { get; set; }

    /// <summary>The component-free topology, when a compiled graph was available at capture time.</summary>
    public SnapshotPlan? Plan { get; set; }

    /// <summary>The execution checkpoint, when one was captured.</summary>
    /// <remarks>
    /// The checkpoint keeps its transaction ids and its <c>Published=false</c> recovery records; restore only
    /// re-keys it by position so it fits the restored component instances.
    /// </remarks>
    public ExecutionCheckpoint? Checkpoint { get; set; }

    /// <summary>Every captured node, in snapshot order.</summary>
    public List<SnapshotComponent> Components { get; set; } = [];

    /// <summary>Every captured slot, in snapshot order.</summary>
    public List<SnapshotSlot> Slots { get; set; } = [];

    /// <summary>Every captured link; empty in <see cref="SnapshotScope.Engine"/> scope.</summary>
    public List<SnapshotLink> Links { get; set; } = [];

    /// <summary>The tree descriptor; <see langword="null"/> in <see cref="SnapshotScope.Engine"/> scope.</summary>
    public SnapshotTree? Tree { get; set; }

    /// <summary>The position/type table a checkpoint re-key needs.</summary>
    public List<SnapshotBinding> Bindings { get; set; } = [];
}
