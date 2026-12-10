namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Decides whether a join node may be driven.
/// </summary>
/// <remarks>
/// A policy must be stateless with respect to the run: every piece of state it needs is in <see cref="JoinContext"/>.
/// Implementations may be shared by concurrent executions.
/// </remarks>
public interface IJoinPolicy
{
    /// <summary>Evaluates the join for the token described by <paramref name="context"/>.</summary>
    /// <param name="context">The join state.</param>
    /// <returns>The decision for this evaluation.</returns>
    JoinDecision Decide(in JoinContext context);
}
