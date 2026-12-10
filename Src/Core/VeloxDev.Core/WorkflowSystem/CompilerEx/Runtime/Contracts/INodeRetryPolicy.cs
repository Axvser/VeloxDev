using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>
/// Decides whether a node that threw gets another go, and after how long. Configured as
/// <see cref="RuntimeContext.RetryPolicy"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Only thrown exceptions are retried.</b> A node that calls <see cref="IRunLog.Error"/> or
/// <see cref="IRunLog.Warn"/> is making a deliberate redirect request — that is control flow the node asked
/// for, not a failure to try again.
/// </para>
/// <para>
/// <b>A retry is not an attempt.</b> <see cref="ITaskContext.Attempt"/> counts passes over the graph (it is also
/// the output registry's stamp, so the join aggregation depends on it); retry numbering is the policy's own and
/// reaches the log as <c>[Retry n/m]</c>.
/// </para>
/// <para>
/// Returning <c>null</c> — or a policy that is not configured — leaves the failure on the engine's ordinary path:
/// a redirect for a node that answers <c>ResolveRedirect</c>, otherwise the flow ends. Cancellation is never retried.
/// </para>
/// </remarks>
/// <seealso cref="ExponentialBackoffRetry"/>
public interface INodeRetryPolicy
{
    /// <summary>
    /// Called after a node threw. Use <see cref="NodeFailure.RetryNumber"/> to stop eventually — a policy that
    /// always returns a delay retries forever, and the run has no other cap.
    /// </summary>
    /// <param name="failure">The failure being considered.</param>
    /// <param name="cancellationToken">The run's token.</param>
    /// <returns>The delay before the next attempt, or <c>null</c> to give the failure to the engine.</returns>
    Task<TimeSpan?> NextRetryAsync(NodeFailure failure, CancellationToken cancellationToken);
}
