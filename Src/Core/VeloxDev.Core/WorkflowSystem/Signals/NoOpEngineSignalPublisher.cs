using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>The publisher used when a node is driven outside an engine.</summary>
/// <remarks>
/// A self-driving caller invokes <see cref="INodeHelper.ReceiveAsync"/> directly; there is no engine to
/// receive source signals, so publishing is a no-op.
/// </remarks>
public sealed class NoOpEngineSignalPublisher : IEngineSignalPublisher
{
    /// <summary>The shared instance.</summary>
    public static NoOpEngineSignalPublisher Instance { get; } = new();

    private NoOpEngineSignalPublisher()
    {
    }

    /// <inheritdoc />
    public Task PublishAsync(IEngineSignalSource signal, CancellationToken cancellationToken)
        => Task.CompletedTask;
}