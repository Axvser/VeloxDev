using System;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Snapshots;

namespace VeloxDev.Serialization;

/// <summary>
/// The public face of the snapshot feature: capture, serialize, deserialize and restore.
/// </summary>
/// <remarks>
/// This wrapper stays beside <see cref="CompiledGraphEx"/> and <see cref="CheckpointEx"/> — the workflow domain's
/// conveniences over the Core engine — while the schema and the capture/restore implementation live in
/// <c>VeloxDev.Core</c>.
/// </remarks>
public static class WorkflowSnapshotEx
{
    /// <summary>Captures the executable subset of <paramref name="graph"/>.</summary>
    /// <param name="graph">The compiled graph.</param>
    /// <param name="checkpoint">The run's checkpoint, when one exists.</param>
    /// <param name="options">What to include; <see langword="null"/> includes everything.</param>
    /// <returns>The engine-scope snapshot.</returns>
    public static WorkflowSnapshot CaptureEngine(
        this CompiledGraph graph,
        ExecutionCheckpoint? checkpoint = null,
        SnapshotCaptureOptions? options = null)
        => WorkflowSnapshotBuilder.CaptureEngine(graph, checkpoint, options);

    /// <summary>Captures the whole tree, with the plan when a graph is supplied.</summary>
    /// <param name="tree">The tree.</param>
    /// <param name="graph">Its compiled graph, when one exists.</param>
    /// <param name="checkpoint">The run's checkpoint, when one exists.</param>
    /// <param name="options">What to include; <see langword="null"/> includes everything.</param>
    /// <returns>The full-scope snapshot.</returns>
    public static WorkflowSnapshot CaptureFull(
        this ITreeComponent tree,
        CompiledGraph? graph = null,
        ExecutionCheckpoint? checkpoint = null,
        SnapshotCaptureOptions? options = null)
        => WorkflowSnapshotBuilder.CaptureFull(tree, graph, checkpoint, options);

    /// <summary>Writes the snapshot as an archive document.</summary>
    /// <param name="snapshot">The snapshot.</param>
    /// <returns>The JSON text.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> is <see langword="null"/>.</exception>
    public static string Serialize(this WorkflowSnapshot snapshot)
    {
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
        return VeloxJsonSerializer.Serialize(snapshot, indented: true);
    }

    /// <summary>Reads a snapshot document.</summary>
    /// <param name="json">The document.</param>
    /// <returns>The snapshot, or <see langword="null"/> when the text was empty.</returns>
    public static WorkflowSnapshot? Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        return VeloxJsonSerializer.Deserialize<WorkflowSnapshot>(json);
    }

    /// <summary>Restores a snapshot into live components.</summary>
    /// <param name="snapshot">The document.</param>
    /// <param name="factory">The component factory.</param>
    /// <param name="options">Restore options; <see langword="null"/> uses the document's scope and type set.</param>
    /// <returns>The restored graph, tree and checkpoint.</returns>
    public static WorkflowSnapshotRestoreResult Restore(
        this WorkflowSnapshot snapshot,
        IComponentFactory factory,
        SnapshotRestoreOptions? options = null)
        => WorkflowSnapshotRestorer.Restore(snapshot, factory, options);
}
