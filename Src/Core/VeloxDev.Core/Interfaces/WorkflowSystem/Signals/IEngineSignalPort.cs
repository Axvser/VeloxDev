using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>The pipeline's only signal-aware seam.</summary>
/// <remarks>
/// <para>
/// Pipeline stages call this port instead of the component. The port resolves the addressed component's
/// <see cref="IEngineSignalHandler"/> first and falls back to <see cref="INodeComponent.GetHelper"/> only when the
/// component is not a handler or returned <see cref="EngineSignalResult.NotHandled"/>. It validates the response
/// type and routes observations to the addressed handler. It never broadcasts an observation to every node.
/// </para>
/// <para>
/// A <see cref="EngineSignalResult.NotHandled"/> response has a <see langword="null"/> diagnostic. A non-null
/// <see cref="EngineSignalResponse{TResult}.Diagnostic"/> means the addressed handler claimed the signal but returned
/// a value of the wrong type; that is a protocol violation, not a decline, and the port does not fall through to any
/// other handler afterwards.
/// </para>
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

    /// <summary>Sends one observation to the addressed component's handler.</summary>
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
