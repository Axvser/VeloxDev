using VeloxDev.Serialization;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// One waiting edge arrival in an <see cref="ExecutionCheckpoint"/>: the payload and the token identity that must be
/// restored with it.
/// </summary>
/// <remarks>
/// It is an <c>[Archivable]</c> root so the checkpoint codec can write it without a new codec. The edge is named by
/// <see cref="PlanEdge.Key"/>, never by a node reference.
/// </remarks>
[Archivable]
public sealed class EdgeArrivalCheckpoint
{
    /// <summary>The stable <see cref="PlanEdge.Key"/> the value is waiting on.</summary>
    public string EdgeKey { get; set; } = "";

    /// <summary>The payload the sender produced.</summary>
    public object? Value { get; set; }

    /// <summary>The token id that carried the value.</summary>
    public long TokenId { get; set; }

    /// <summary>The token id that entered the graph.</summary>
    public long RootTokenId { get; set; }

    /// <summary>The loop iteration the value belongs to.</summary>
    public int Iteration { get; set; }

    /// <summary>The redirect pass the value belongs to.</summary>
    public int PassEpoch { get; set; }
}
