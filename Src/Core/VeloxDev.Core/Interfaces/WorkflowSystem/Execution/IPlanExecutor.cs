using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Drives an <see cref="IExecutionPlan"/> for one run.
/// </summary>
/// <remarks>
/// The executor is invoked by the runtime facade after it has chosen the general path; a PNFJ graph never resolves
/// one. Implementations may be constructed by an <see cref="IPlanExecutorFactory"/>.
/// </remarks>
public interface IPlanExecutor
{
    /// <summary>Runs <paramref name="plan"/> in <paramref name="context"/>.</summary>
    /// <param name="plan">The plan to drive.</param>
    /// <param name="context">The runtime session.</param>
    /// <param name="ct">Cancels the run.</param>
    /// <param name="resumeFrom">An optional checkpoint to resume from.</param>
    /// <returns>How the run ended.</returns>
    Task<RunOutcome> ExecuteAsync(
        IExecutionPlan plan,
        IRuntimeContext context,
        CancellationToken ct,
        ExecutionCheckpoint? resumeFrom = null);
}
