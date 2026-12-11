using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem.Transactions;

/// <summary>
/// Releases a recovery lease an <see cref="ITransactionStore"/> acquired for a run, so the next run — or a later
/// recovery pass in the same process — is not locked out for the lease's whole lifetime.
/// </summary>
/// <remarks>
/// This is a secondary interface on purpose: the lease is part of <see cref="ITransactionStore"/>, but releasing it
/// is only meaningful to implementations that hold it for the duration of a recovery pass. A store that does not
/// implement this contract keeps the lease until it expires.
/// </remarks>
public interface ITransactionRecoveryLease
{
    /// <summary>Releases the run's recovery lease if this store currently holds it.</summary>
    /// <param name="runId">The run whose lease is released.</param>
    /// <param name="ct">The call's token.</param>
    /// <returns>A task that completes when the lease is released or this store did not hold it.</returns>
    Task ReleaseRecoveryLeaseAsync(string runId, CancellationToken ct);
}
