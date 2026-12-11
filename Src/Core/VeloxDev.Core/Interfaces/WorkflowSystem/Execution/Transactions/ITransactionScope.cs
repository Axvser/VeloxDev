using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.Transactions;

/// <summary>
/// One drive's transaction: the resources it enlisted, the state it has reached, and the node result to keep when it
/// commits.
/// </summary>
/// <remarks>
/// A scope is created by <see cref="ITransactionCoordinator.BeginAsync"/> and is ambient for the duration of the
/// node body, so a node reaches it through <see cref="WorkflowTransaction.Current"/> instead of a parameter. A scope
/// whose <see cref="IsReplay"/> is true already committed in an earlier attempt; the node must not run again, and
/// <see cref="ReplayResult"/> is the output to republish.
/// </remarks>
public interface ITransactionScope
{
    /// <summary>The attempt's unique id.</summary>
    string TransactionId { get; }

    /// <summary>The stable key shared by every attempt of this drive.</summary>
    string IdempotencyKey { get; }

    /// <summary>The current write-ahead state.</summary>
    TransactionState State { get; }

    /// <summary>Whether an earlier attempt already committed this key.</summary>
    bool IsReplay { get; }

    /// <summary>The committed output when <see cref="IsReplay"/> is true; otherwise <see langword="null"/>.</summary>
    object? ReplayResult { get; }

    /// <summary>The resources enlisted so far, in enlistment order.</summary>
    IReadOnlyList<IEnlistableResource> Resources { get; }

    /// <summary>Enrols an effect in this transaction.</summary>
    /// <param name="resource">The resource to enrol.</param>
    /// <exception cref="System.InvalidOperationException">
    /// The scope has left <see cref="TransactionState.Open"/>, or a different instance with the same
    /// <see cref="IEnlistableResource.ResourceId"/> is already enlisted.
    /// </exception>
    void Enlist(IEnlistableResource resource);

    /// <summary>Records the node output to keep as the replay result when this transaction commits.</summary>
    /// <param name="result">The drive's output.</param>
    void SetResult(object? result);
}
