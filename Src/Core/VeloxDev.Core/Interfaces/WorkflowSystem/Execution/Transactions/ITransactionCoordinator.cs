using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem.Transactions;

/// <summary>
/// Drives the two-phase commit protocol for node drives: begin, prepare, decide, commit, or roll back.
/// </summary>
/// <remarks>
/// The coordinator is the only writer of <see cref="TransactionRecord.State"/>; a driver calls it around a node body
/// and never transitions a record itself. The commit decision becomes durable when the record reaches
/// <see cref="TransactionState.Committing"/>; a commit failure after that point is reported as
/// <see cref="TransactionCommitException.DecisionRecorded"/> and is never rolled back.
/// </remarks>
public interface ITransactionCoordinator
{
    /// <summary>Begins a transaction for one drive, or returns a replay scope when the key already committed.</summary>
    /// <param name="coordinates">The drive's identity.</param>
    /// <param name="ct">The call's token.</param>
    /// <returns>
    /// A scope to drive against; <see cref="ITransactionScope.IsReplay"/> is true when an earlier attempt committed,
    /// in which case the node must not run.
    /// </returns>
    Task<ITransactionScope> BeginAsync(TransactionCoordinates coordinates, CancellationToken ct);

    /// <summary>Prepares every enlisted resource, writes the durable decision, then commits them.</summary>
    /// <param name="scope">The transaction to commit.</param>
    /// <param name="ct">The call's token. A cancellation after the decision does not abort the commit.</param>
    /// <exception cref="TransactionPrepareException">A resource failed to prepare; the prepared subset was rolled back.</exception>
    /// <exception cref="TransactionCommitException">A resource failed after the decision; the record stays committed-to-commit.</exception>
    Task CommitAsync(ITransactionScope scope, CancellationToken ct);

    /// <summary>Rolls the enlisted resources back in reverse order.</summary>
    /// <param name="scope">The transaction to roll back.</param>
    /// <param name="ct">The call's token.</param>
    /// <exception cref="TransactionDecisionRecordedException">The commit decision is already durable.</exception>
    Task RollbackAsync(ITransactionScope scope, CancellationToken ct);

    /// <summary>Finishes the transactions a previous process left undecided.</summary>
    /// <param name="runId">The run to recover.</param>
    /// <param name="ct">The call's token.</param>
    /// <returns>What recovery did; empty until the durable store and recovery are implemented.</returns>
    Task<TransactionRecoveryReport> RecoverAsync(string runId, CancellationToken ct);
}

/// <summary>What a recovery pass committed, rolled back, or left undecided.</summary>
public sealed class TransactionRecoveryReport
{
    /// <summary>The empty report.</summary>
    public static TransactionRecoveryReport Empty { get; } = new([], []);

    /// <summary>Creates a report.</summary>
    /// <param name="committed">Transactions recovery committed.</param>
    /// <param name="rolledBack">Transactions recovery rolled back.</param>
    public TransactionRecoveryReport(
        IReadOnlyList<TransactionRecord> committed,
        IReadOnlyList<TransactionRecord> rolledBack)
    {
        Committed = committed;
        RolledBack = rolledBack;
    }

    /// <summary>The transactions recovery committed.</summary>
    public IReadOnlyList<TransactionRecord> Committed { get; }

    /// <summary>The transactions recovery rolled back.</summary>
    public IReadOnlyList<TransactionRecord> RolledBack { get; }
}
