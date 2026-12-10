using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>Receives the signals the engine addresses to one component.</summary>
/// <remarks>
/// The generator implements this interface on every node type. A hand-written implementation is allowed for
/// dynamic or interpreted nodes. The method must return <see cref="EngineSignalResult.NotHandled"/> for signals
/// it does not support.
/// </remarks>
public interface IEngineSignalHandler
{
    /// <summary>Handles one engine signal.</summary>
    /// <param name="context">The signal and the phase contexts.</param>
    /// <param name="cancellationToken">The pipeline's cancellation token.</param>
    /// <returns>The response; <see cref="EngineSignalResult.NotHandled"/> when the component has no answer.</returns>
    Task<EngineSignalResult> HandleEngineSignalAsync(
        EngineSignalContext context,
        CancellationToken cancellationToken);
}