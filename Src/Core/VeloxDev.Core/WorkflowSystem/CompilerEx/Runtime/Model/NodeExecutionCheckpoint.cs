using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// One node drive inside an <see cref="ExecutionCheckpoint"/>: the stable identity of the drive, its outcome, the
/// output it produced, and whether that output already reached its outgoing edges.
/// </summary>
/// <remarks>
/// <para>
/// The identity is the four-tuple <see cref="NodeKey"/> / <see cref="RegionPath"/> / <see cref="Iteration"/> /
/// <see cref="PassEpoch"/>. It uses stable strings and a normalized output, never a node reference, so it survives
/// a round trip through serialization.
/// </para>
/// <para>
/// <b>Exactly-once is a state guarantee.</b> Restoring the same record twice never drives the node twice, but an
/// external side effect the node performed before the checkpoint was written can still repeat; the node must
/// deduplicate it with the idempotency key that includes the same iteration and pass epoch.
/// </para>
/// </remarks>
[Archivable]
public sealed class NodeExecutionCheckpoint
{
    /// <summary>The stable checkpoint key of the driven node.</summary>
    public string NodeKey { get; set; } = "";

    /// <summary>The innermost loop region's path key, or an empty string outside every loop.</summary>
    public string RegionPath { get; set; } = "";

    /// <summary>The region iteration at drive time; zero outside loops.</summary>
    public int Iteration { get; set; }

    /// <summary>The redirect pass (<see cref="ITaskContext.Attempt"/>) at drive time.</summary>
    public int PassEpoch { get; set; }

    /// <summary>The outcome, as a <c>NodeExecutionState</c> value.</summary>
    public int State { get; set; }

    /// <summary>The normalized output the drive produced.</summary>
    public object? Output { get; set; }

    /// <summary>Whether the output has already been published to the outgoing edges.</summary>
    public bool Published { get; set; }

    /// <summary>The two-phase transaction of the drive; empty when transactions were disabled.</summary>
    public string TransactionId { get; set; } = "";
}
