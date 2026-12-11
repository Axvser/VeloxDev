using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// An executor or scheduler that applies the per-run policy to the run it is about to drive. The engine assigns the
/// same <see cref="WorkflowRunOptions"/> it used for the thread-pool scheduler, so batch caps and the pool semaphore
/// agree.
/// </summary>
public interface IRunOptionsAware
{
    /// <summary>The policy for the current run; <see langword="null"/> means the defaults.</summary>
    WorkflowRunOptions? RunOptions { get; set; }
}
