using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>
/// Receives every failure a compiled run records. Configured as <see cref="RuntimeContext.ErrorSink"/>.
/// </summary>
/// <remarks>
/// <para>
/// The run already writes each of these as a log line; a sink is for a host that wants them as data — to count
/// them, store them, or show them in a panel. The engine deliberately does not classify: what a failure means is
/// the host's business, so it gets the fields and decides.
/// </para>
/// <para>
/// <b>Two ways in.</b> The engine reports what it sees itself — a node that threw, a host contract that gave up,
/// the redirect cap, a cancellation. A node reports through <see cref="IRunLog.ErrorAsync"/> /
/// <see cref="IRunLog.WarnAsync"/>, which await the sink so the record is ordered with the run; a node
/// calling the synchronous <see cref="IRunLog.Error"/>/<see cref="IRunLog.Warn"/> is writing to
/// the log only, by design — those methods have to stay non-blocking.
/// </para>
/// <para>
/// A sink that throws is swallowed and written to the run's log: reporting a failure must not add one.
/// </para>
/// </remarks>
/// <seealso cref="DelegateExecutionErrorSink"/>
public interface IExecutionErrorSink
{
    /// <summary>Called once per recorded failure or node-reported problem, in the order they happened.</summary>
    /// <param name="error">The record.</param>
    /// <param name="cancellationToken">
    /// The run's token when the engine is reporting; <see cref="CancellationToken.None"/> for a record a node sent
    /// itself, which carries no token — a report is a record, not work to be interrupted.
    /// </param>
    Task OnErrorAsync(ExecutionError error, CancellationToken cancellationToken);
}
