using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>Receives the signals the engine addresses to one component.</summary>
/// <remarks>
/// <para>
/// The generator implements this interface on every node type. A hand-written implementation is allowed for
/// dynamic or interpreted nodes. The method must return <see cref="EngineSignalResult.NotHandled"/> for signals it
/// does not support.
/// </para>
/// <para>
/// Priority: the addressed component is asked first. When it handles a signal — including a handled
/// <see langword="null"/> or a handled "decline the redirect" (<c>ResolveRedirect</c> → <see langword="null"/>) —
/// its answer is final. A node helper is consulted only when the component is not a handler or returned
/// <see cref="EngineSignalResult.NotHandled"/>; the framework wraps the helper in
/// <see cref="NodeHelperSignalAdapter"/>, so a helper never implements this interface.
/// </para>
/// <para>
/// A <see cref="EngineSignalResult.NotHandled"/> response carries no diagnostic. Resolution is a single ordered
/// lookup; re-sending the same signal for the same node through the port is an author bug, not an engine path.
/// </para>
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
