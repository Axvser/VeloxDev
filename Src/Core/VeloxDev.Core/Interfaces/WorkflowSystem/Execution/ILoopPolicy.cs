namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Decides whether a loop region continues, exits or fails.
/// </summary>
/// <remarks>
/// Like <see cref="IJoinPolicy"/>, an implementation must not keep per-run state: everything it needs is in
/// <see cref="LoopContext"/>.
/// </remarks>
public interface ILoopPolicy
{
    /// <summary>Evaluates the loop region at an iteration boundary.</summary>
    /// <param name="context">The loop state.</param>
    /// <returns>The decision for the next iteration.</returns>
    LoopDecision Decide(in LoopContext context);
}
