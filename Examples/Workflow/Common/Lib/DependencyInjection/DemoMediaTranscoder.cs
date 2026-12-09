using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;

namespace Demo.DependencyInjection;

/// <summary>
/// The demo's media seam. No demo input path sends media yet, and the library carries no codec, so the default
/// handler states that plainly; a platform host can assign <see cref="Handler"/> to its own image/audio codec.
/// </summary>
public sealed class DemoMediaTranscoder : IAgentMediaTranscoder
{
    /// <summary>The host codec, or <see langword="null"/> to fail with a named reason.</summary>
    public Func<AgentMedia, AgentMediaTranscodeRequest, CancellationToken, Task<AgentMedia>>? Handler { get; set; }

    /// <inheritdoc />
    public Task<AgentMedia> TranscodeAsync(
        AgentMedia source, AgentMediaTranscodeRequest request, CancellationToken cancellationToken = default)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (request is null) throw new ArgumentNullException(nameof(request));

        return Handler is null
            ? throw new AgentMediaException(
                AgentMediaError.TranscodeFailed,
                "The demo host registered no media codec. Assign DemoMediaTranscoder.Handler to a platform transcoder.")
            : Handler(source, request, cancellationToken);
    }
}
