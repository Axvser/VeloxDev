using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>The component-to-engine direction of the signal channel.</summary>
/// <remarks>
/// The compiler or executor provides the implementation through <see cref="EngineSignalContext.Publisher"/>.
/// A self-driving node that calls <see cref="INodeHelper.ReceiveAsync"/> outside an engine receives a no-op
/// publisher instead.
/// </remarks>
public interface IEngineSignalPublisher
{
    /// <summary>Publishes one source signal to the engine.</summary>
    /// <param name="signal">The source signal.</param>
    /// <param name="cancellationToken">The pipeline's cancellation token.</param>
    Task PublishAsync(IEngineSignalSource signal, CancellationToken cancellationToken);
}