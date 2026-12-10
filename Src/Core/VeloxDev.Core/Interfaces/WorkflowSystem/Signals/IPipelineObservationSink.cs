using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>Receives pipeline observations from the DI side.</summary>
/// <remarks>
/// Unlike <see cref="IEngineSignalHandler"/>, a sink sees every observation, including the DI-only kinds that are
/// never routed to a component. Register any number of sinks; a throwing sink is isolated from the run and from
/// the other sinks.
/// </remarks>
public interface IPipelineObservationSink
{
    /// <summary>Observes one pipeline event.</summary>
    /// <param name="observation">The event.</param>
    /// <param name="cancellationToken">The pipeline's cancellation token.</param>
    Task OnObservedAsync(PipelineObservation observation, CancellationToken cancellationToken);
}
