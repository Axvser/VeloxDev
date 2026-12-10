using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>The pipeline's only signal-aware seam.</summary>
/// <remarks>
/// Pipeline stages call this port instead of the component. The port resolves the component's
/// <see cref="IEngineSignalHandler"/>, validates the response type, and routes observations to the addressed
/// component. It never broadcasts an observation to every node.
/// </remarks>
public interface IEngineSignalPort
{
    /// <summary>Sends a result-bearing signal and returns its typed response.</summary>
    /// <typeparam name="TResult">The expected response type, inferred from the signal.</typeparam>
    /// <param name="node">The component to address.</param>
    /// <param name="signal">The signal instance.</param>
    /// <param name="context">The phase contexts and publisher.</param>
    /// <param name="cancellationToken">The pipeline's cancellation token.</param>
    Task<EngineSignalResponse<TResult>> SendAsync<TResult>(
        INodeComponent node,
        IEngineSignal<TResult> signal,
        EngineSignalContext context,
        CancellationToken cancellationToken);

    /// <summary>Sends one observation to the addressed component, when it implements the handler.</summary>
    /// <param name="node">The component the observation belongs to.</param>
    /// <param name="observation">The observation.</param>
    /// <param name="context">The phase contexts and publisher.</param>
    /// <param name="cancellationToken">The pipeline's cancellation token.</param>
    Task SendObservationAsync(
        INodeComponent node,
        PipelineObservation observation,
        EngineSignalContext context,
        CancellationToken cancellationToken);
}