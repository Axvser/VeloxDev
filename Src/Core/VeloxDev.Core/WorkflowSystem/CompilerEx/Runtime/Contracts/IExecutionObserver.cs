using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>
/// Watches a compiled run: who was driven, in what order, how it went. The seam to hang OpenTelemetry (or anything
/// else that wants a run's timeline) on.
/// </summary>
/// <remarks>
/// <para>
/// <b>A broken observer never changes a run.</b> A throw is swallowed and written to the run's own log, because an
/// observer is a diagnostic: the log writer reports its failures through
/// <see cref="RuntimeContext.LogWriteFailed"/> only because losing a line is losing evidence, and the same is not
/// true of an observation.
/// </para>
/// <para>
/// Configured as <see cref="RuntimeContext.Observer"/>; nothing is observed while it is <c>null</c>.
/// </para>
/// </remarks>
/// <seealso cref="DelegateExecutionObserver"/>
public interface IExecutionObserver
{
    /// <summary>Called once per observation. Must not block: the run is waiting on it.</summary>
    /// <param name="observation">What happened.</param>
    /// <param name="cancellationToken">The run's token.</param>
    Task OnObservedAsync(ExecutionObservation observation, CancellationToken cancellationToken);
}
