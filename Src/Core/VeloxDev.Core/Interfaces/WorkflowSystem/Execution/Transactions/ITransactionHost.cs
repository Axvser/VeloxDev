namespace VeloxDev.WorkflowSystem.Transactions;

/// <summary>
/// The optional host view a run context exposes so a node driver can open and track transactions.
/// </summary>
/// <remarks>
/// This is a secondary interface on purpose: it is not a member of <c>IRuntimeContext</c>, so a host that does not
/// want two-phase commits is not forced to implement anything. <c>RuntimeContext</c> implements it, and
/// <c>BranchRuntimeContext</c> forwards it with a branch-local <see cref="CurrentTransactionId"/>.
/// </remarks>
public interface ITransactionHost
{
    /// <summary>The run's coordinator, or <see langword="null"/> when no store is configured.</summary>
    ITransactionCoordinator? Transactions { get; }

    /// <summary>Whether node drives should open transactions.</summary>
    bool TransactionsEnabled { get; }

    /// <summary>The transaction of the drive currently running on this context; branch-local.</summary>
    string? CurrentTransactionId { get; set; }
}
