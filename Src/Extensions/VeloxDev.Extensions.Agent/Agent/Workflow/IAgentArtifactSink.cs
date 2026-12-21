using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.AI.Workflow;

/// <summary>
/// Stores a text artifact on the host's behalf. The host owns the destination and any sandboxing.
/// </summary>
/// <remarks>
/// The Agent only supplies a relative path, content and overwrite flag. A host that wants files under a
/// directory can use <c>SetArtifactDirectory</c>; a host that routes artifacts elsewhere (object storage,
/// download folder, external service) implements this interface directly.
/// </remarks>
public interface IAgentArtifactSink
{
    /// <summary>Writes one artifact and returns the location shown to the Agent.</summary>
    /// <param name="relativePath">The path or key inside the host's boundary.</param>
    /// <param name="content">The artifact's UTF-8 text.</param>
    /// <param name="overwrite">Whether an existing artifact may be replaced.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The written location.</returns>
    Task<string> WriteAsync(
        string relativePath,
        string content,
        bool overwrite,
        CancellationToken cancellationToken = default);
}
