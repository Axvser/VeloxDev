namespace VeloxDev.WorkflowSystem.Transactions;

/// <summary>
/// Reconstructs the live resources an earlier process enlisted, so recovery can finish a transaction whose
/// <see cref="TransactionRecord"/> only kept their ids.
/// </summary>
/// <remarks>
/// <para>
/// A durable record stores <see cref="TransactionResourceRecord.ResourceId"/>, never a resource instance: a file
/// cannot carry a connection or a handle. Recovery therefore asks the host for the resource behind each id, and the
/// host recreates the adapter around the same external effect.
/// </para>
/// <para>
/// The resolver is optional. A store whose records enlist nothing recovers without one; a record that names a
/// resource and has no resolver (or an id the resolver cannot map) makes recovery refuse rather than claim a
/// transaction it cannot address.
/// </para>
/// </remarks>
/// <seealso cref="ITransactionCoordinator.RecoverAsync"/>
/// <seealso cref="IEnlistableResource"/>
public interface ITransactionResourceResolver
{
    /// <summary>Resolves the live resource for an enlisted id.</summary>
    /// <param name="resourceId">The id the record stored at enlistment time.</param>
    /// <returns>The resource, or <see langword="null"/> when this host cannot recreate it.</returns>
    IEnlistableResource? Resolve(string resourceId);
}
