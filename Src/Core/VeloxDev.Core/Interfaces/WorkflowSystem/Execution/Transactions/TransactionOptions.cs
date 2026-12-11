using System;

namespace VeloxDev.WorkflowSystem.Transactions;

/// <summary>
/// Run-scoped transaction policy, resolved by the DI run scope beside an <see cref="ITransactionStore"/>.
/// </summary>
/// <remarks>
/// Two-phase commits are opt-in: no store, or <see cref="Enabled"/> left false, keeps the engine's existing
/// at-least-once behaviour and pushes no ambient scope.
/// </remarks>
public sealed class TransactionOptions
{
    /// <summary>Whether node drives open transactions; defaults to <see langword="false"/>.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The bound for one prepare, commit or rollback call. A call that exceeds it is treated as a failure; a timeout
    /// after the durable decision leaves the record committed-to-commit.
    /// </summary>
    public TimeSpan CallTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a recovery lease is held before another caller may take it.</summary>
    public TimeSpan RecoveryLease { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>The number of times a recorded commit decision is retried.</summary>
    public int MaxCommitRetries { get; set; } = 3;
}
