namespace VeloxDev.WorkflowSystem.Transactions;

/// <summary>
/// The write-ahead state of one transaction record.
/// </summary>
/// <remarks>
/// <para>
/// The durable decision point is <see cref="Committing"/>: once a record reaches it, the commit is the outcome and
/// recovery never rolls back. Every state before it may still be rolled back; every state after it is finished.
/// </para>
/// <para>
/// The recorder moves a transaction through <see cref="Open"/> → <see cref="Preparing"/> → <see cref="Prepared"/> →
/// <see cref="Committing"/> → <see cref="Committed"/>, or through <see cref="RollbackRequested"/> →
/// <see cref="RolledBack"/>. <see cref="Failed"/> and <see cref="Abandoned"/> are terminal states for records that
/// cannot make progress.
/// </para>
/// </remarks>
public enum TransactionState
{
    /// <summary>Accepted, resources may still enlist, nothing has prepared.</summary>
    Open = 0,

    /// <summary>Preparing the enlisted resources; a failure here still rolls back.</summary>
    Preparing = 1,

    /// <summary>Every enlisted resource prepared successfully; the commit decision is not yet durable.</summary>
    Prepared = 2,

    /// <summary>The durable commit decision. From here on the transaction commits, never rolls back.</summary>
    Committing = 3,

    /// <summary>Every enlisted resource committed.</summary>
    Committed = 4,

    /// <summary>A rollback was requested and its resources are being rolled back.</summary>
    RollbackRequested = 5,

    /// <summary>The rollback finished; terminal.</summary>
    RolledBack = 6,

    /// <summary>The transaction could not complete; terminal unless recovery decides otherwise.</summary>
    Failed = 7,

    /// <summary>The transaction was abandoned before it could decide; terminal.</summary>
    Abandoned = 8,
}
