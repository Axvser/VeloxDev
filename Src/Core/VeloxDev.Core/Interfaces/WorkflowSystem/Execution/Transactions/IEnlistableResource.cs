using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem.Transactions;

/// <summary>
/// An external effect a node explicitly enrols in its drive's transaction.
/// </summary>
/// <remarks>
/// <para>
/// Enlistment is explicit: the engine never discovers resources on a node or a helper, and it does not infer that an
/// effect exists. Only the resources a node hands to <see cref="WorkflowTransaction.Enlist"/> or
/// <see cref="WorkflowTransaction.TryEnlist"/> are covered; everything else keeps today's at-least-once behaviour.
/// </para>
/// <para>
/// <b>Idempotent by contract.</b> <see cref="PrepareAsync"/>, <see cref="CommitAsync"/> and <see cref="RollbackAsync"/>
/// may be called more than once for the same <see cref="TransactionContext.TransactionId"/>, because recovery retries
/// a decision or rolls back a partially prepared attempt. <see cref="RollbackAsync"/> must also tolerate being asked
/// to undo a resource that never prepared.
/// </para>
/// </remarks>
public interface IEnlistableResource
{
    /// <summary>The stable id of this resource within one transaction.</summary>
    string ResourceId { get; }

    /// <summary>Puts the effect into a state from which it can still be rolled back.</summary>
    /// <param name="context">The transaction the resource is enlisted in.</param>
    /// <param name="ct">The call's token; a cancellation before the commit decision triggers rollback.</param>
    Task PrepareAsync(TransactionContext context, CancellationToken ct);

    /// <summary>Makes the prepared effect permanent; called only after the durable commit decision.</summary>
    /// <param name="context">The transaction being committed.</param>
    /// <param name="ct">The call's token.</param>
    Task CommitAsync(TransactionContext context, CancellationToken ct);

    /// <summary>Undoes the effect, or does nothing when it never prepared.</summary>
    /// <param name="context">The transaction being rolled back.</param>
    /// <param name="ct">The call's token.</param>
    Task RollbackAsync(TransactionContext context, CancellationToken ct);
}
