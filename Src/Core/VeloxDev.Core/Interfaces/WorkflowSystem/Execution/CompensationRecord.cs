namespace VeloxDev.WorkflowSystem;

/// <summary>One standing effect a compensator may have to undo.</summary>
/// <remarks>
/// <para>
/// The identity is <see cref="NodeKey"/> / <see cref="RegionPath"/> / <see cref="Iteration"/> /
/// <see cref="PassEpoch"/>; <see cref="Order"/> is the engine's logical node identity. The record is deliberately
/// mutable: <see cref="Handled"/>, <see cref="Succeeded"/> and <see cref="Diagnostic"/> are runtime state, not part
/// of an immutable topology.
/// </para>
/// <para>
/// A re-drive supersedes the prior record for the same <see cref="Order"/>: the newer effect is the one that stands.
/// The ledger drops the old record at that point, handled or not, so the same node is never compensated twice for
/// two epochs.
/// </para>
/// </remarks>
public sealed class CompensationRecord
{
    /// <summary>The stable checkpoint key of the driven node.</summary>
    public string NodeKey { get; init; } = "";

    /// <summary>The engine id / <c>NodePlan.Order</c>; the ledger's logical key.</summary>
    public int Order { get; init; }

    /// <summary>The innermost region's path key, or an empty string outside every loop.</summary>
    public string RegionPath { get; init; } = "";

    /// <summary>The region iteration at drive time; zero outside loops.</summary>
    public int Iteration { get; init; }

    /// <summary>The redirect pass epoch at drive time.</summary>
    public int PassEpoch { get; init; }

    /// <summary>The output the drive produced; <see langword="null"/> for a failed drive.</summary>
    public object? Output { get; init; }

    /// <summary>Why compensation was invoked; stamped when the effect is undone.</summary>
    public CompensationScope Scope { get; set; }

    /// <summary>Whether compensation was attempted; a handled record is never attempted again in this run.</summary>
    public bool Handled { get; set; }

    /// <summary>Whether the compensator returned normally.</summary>
    public bool Succeeded { get; set; }

    /// <summary>The failure or timeout reason, when compensation did not succeed.</summary>
    public string? Diagnostic { get; set; }

    /// <summary>
    /// The transaction the drive ran in — committed for a post-commit effect, rolled back for a failed one; empty
    /// when the host did not enable two-phase commits.
    /// </summary>
    /// <remarks>
    /// A compensator for a resource-backed effect passes this id to <see cref="Transactions.IEnlistableResource.RollbackAsync"/>
    /// (a resource may implement both interfaces) to undo a decision that two-phase commit is no longer allowed to.
    /// </remarks>
    public string TransactionId { get; init; } = "";
}
