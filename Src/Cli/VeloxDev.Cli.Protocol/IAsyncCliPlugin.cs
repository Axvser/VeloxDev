using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.Cli.Protocol;

/// <summary>An optional asynchronous lifecycle for a plugin that also implements <see cref="ICliPlugin"/>.</summary>
/// <remarks>
/// <para>
/// The CLI prefers this interface over the synchronous <see cref="ICliPlugin.Initialize"/> and
/// <c>ICliPlugin.Dispose</c> calls. A plugin that implements both should leave the synchronous members as
/// no-ops; they are not called a second time.
/// </para>
/// <para>
/// <see cref="InitializeAsync"/> receives the host's stopping token. The token is not cancelled while the call is
/// running; it is cancelled when the session starts disposing. Implementations must not require a synchronization
/// context: the CLI may invoke the method from a non-UI thread.
/// </para>
/// </remarks>
public interface IAsyncCliPlugin
{
    /// <summary>Initializes the plugin after the service root is attached and before the tree is deserialized.</summary>
    /// <param name="host">The running host.</param>
    /// <param name="cancellationToken">Cancelled when the host stops.</param>
    Task InitializeAsync(ICliHostContext host, CancellationToken cancellationToken);

    /// <summary>Releases the plugin's resources when the session is disposed.</summary>
    Task DisposeAsync();
}
