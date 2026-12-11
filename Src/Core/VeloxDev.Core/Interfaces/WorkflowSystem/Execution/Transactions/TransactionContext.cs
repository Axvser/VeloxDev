namespace VeloxDev.WorkflowSystem.Transactions;

/// <summary>
/// What an enlistable resource is told about the transaction it participates in.
/// </summary>
/// <param name="TransactionId">The attempt's unique id; it differs from a retry's.</param>
/// <param name="IdempotencyKey">The stable drive key shared by every attempt.</param>
/// <param name="Coordinates">The run / node / iteration coordinates.</param>
/// <param name="IsRecovery">
/// <see langword="true"/> when a recovery is retrying a recorded decision rather than the original drive; a resource
/// that deduplicates by <paramref name="TransactionId"/> must treat both calls as the same attempt.
/// </param>
public readonly record struct TransactionContext(
    string TransactionId,
    string IdempotencyKey,
    TransactionCoordinates Coordinates,
    bool IsRecovery);
