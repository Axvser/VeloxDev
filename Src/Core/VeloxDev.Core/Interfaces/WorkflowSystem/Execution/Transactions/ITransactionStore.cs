using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem.Transactions;

/// <summary>
/// The durable record of a run's transactions. A host supplies one to enable two-phase commits.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="SaveAsync"/> is an atomic replace of one transaction record: a reader sees either the previous state
/// or the new one, never a torn mix. <see cref="LoadOpenAsync"/> returns every record that still matters — every
/// state except <see cref="TransactionState.RolledBack"/>, <see cref="TransactionState.Failed"/> and
/// <see cref="TransactionState.Abandoned"/> — so the coordinator can find a committed replay or an undecided record.
/// </para>
/// <para>
/// A record is small and terminal records may be swept by the host once nothing will replay them.
/// </para>
/// </remarks>
public interface ITransactionStore
{
    /// <summary>Atomically writes the record, replacing any previous version of the same transaction.</summary>
    /// <param name="record">The record to persist.</param>
    /// <param name="ct">The call's token.</param>
    Task SaveAsync(TransactionRecord record, CancellationToken ct);

    /// <summary>Loads one transaction record, or <see langword="null"/> when it does not exist.</summary>
    /// <param name="runId">The run the transaction belongs to.</param>
    /// <param name="transactionId">The attempt's unique id.</param>
    /// <param name="ct">The call's token.</param>
    Task<TransactionRecord?> LoadAsync(string runId, string transactionId, CancellationToken ct);

    /// <summary>Loads every non-terminal record of a run.</summary>
    /// <param name="runId">The run to read.</param>
    /// <param name="ct">The call's token.</param>
    Task<IReadOnlyList<TransactionRecord>> LoadOpenAsync(string runId, CancellationToken ct);

    /// <summary>Acquires the run's recovery lease, so two processes never recover the same effects at once.</summary>
    /// <param name="runId">The run to lease.</param>
    /// <param name="lease">How long the lease is held before another caller may take it.</param>
    /// <param name="ct">The call's token.</param>
    /// <returns><see langword="true"/> when this caller holds the lease.</returns>
    Task<bool> TryAcquireRecoveryLeaseAsync(string runId, TimeSpan lease, CancellationToken ct);
}
