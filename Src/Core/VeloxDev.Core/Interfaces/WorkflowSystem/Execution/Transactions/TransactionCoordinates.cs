namespace VeloxDev.WorkflowSystem.Transactions;

/// <summary>
/// The stable identity of one node drive, as a transaction sees it.
/// </summary>
/// <remarks>
/// <see cref="IdempotencyKey"/> is the same string the node reads from <c>IIdempotentTaskContext</c>:
/// <c>RunId:Order:Iteration:PassEpoch</c>. The remaining fields are the coordinates a recovery merges a committed
/// result back into an <c>ExecutionCheckpoint</c> with; they are metadata, not the transaction key.
/// </remarks>
/// <param name="RunId">The run the drive belongs to.</param>
/// <param name="IdempotencyKey">The stable key shared by every attempt of this drive.</param>
/// <param name="NodeKey">The node's stable checkpoint key.</param>
/// <param name="Order">The plan drive order.</param>
/// <param name="RegionPath">The innermost loop region path key, or an empty string outside every loop.</param>
/// <param name="Iteration">The region iteration at drive time.</param>
/// <param name="PassEpoch">The redirect pass the drive belongs to.</param>
public readonly record struct TransactionCoordinates(
    string RunId,
    string IdempotencyKey,
    string NodeKey,
    int Order,
    string RegionPath,
    int Iteration,
    int PassEpoch);
