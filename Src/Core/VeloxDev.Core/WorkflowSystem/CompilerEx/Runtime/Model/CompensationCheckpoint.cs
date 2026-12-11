using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>One compensation record as written into an <see cref="ExecutionCheckpoint"/>.</summary>
/// <remarks>
/// Additive inside checkpoint version 3. A document written before it existed simply has no compensation state to
/// restore. The fields mirror <see cref="CompensationRecord"/> except that <see cref="Scope"/> is the enum's number
/// and <see cref="Output"/> is the normalized, node-key-free copy.
/// </remarks>
[Archivable]
public sealed class CompensationCheckpoint
{
    /// <summary>The stable checkpoint key of the node whose effect this is.</summary>
    public string NodeKey { get; set; } = "";

    /// <summary>The engine id / <c>NodePlan.Order</c> at drive time.</summary>
    public int Order { get; set; }

    /// <summary>The innermost region path key, or an empty string outside every loop.</summary>
    public string RegionPath { get; set; } = "";

    /// <summary>The region iteration at drive time.</summary>
    public int Iteration { get; set; }

    /// <summary>The redirect pass epoch at drive time.</summary>
    public int PassEpoch { get; set; }

    /// <summary>Whether compensation was attempted.</summary>
    public bool Handled { get; set; }

    /// <summary>Whether the compensator returned normally.</summary>
    public bool Succeeded { get; set; }

    /// <summary>The <see cref="CompensationScope"/> value.</summary>
    public int Scope { get; set; }

    /// <summary>The normalized output the drive produced.</summary>
    public object? Output { get; set; }

    /// <summary>The two-phase transaction of the drive; empty when transactions were disabled.</summary>
    public string TransactionId { get; set; } = "";
}
