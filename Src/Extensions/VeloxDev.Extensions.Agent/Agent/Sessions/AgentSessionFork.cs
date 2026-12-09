using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;

namespace VeloxDev.AI.Sessions;

/// <summary>Forks an agent session into an independent copy at its current position.</summary>
/// <remarks>
/// The implementation uses MAF's own session serialization: the current session is serialized and
/// deserialized into a new <see cref="AgentSession"/>. The two sessions then evolve independently; the
/// original is untouched. The serialized payload contains the conversation, so treat it as sensitive.
/// </remarks>
public static class AgentSessionForkExtensions
{
    /// <summary>Creates an independent session with the current session's state.</summary>
    /// <param name="agent">The agent that owns <paramref name="session"/>.</param>
    /// <param name="session">The session to fork.</param>
    /// <param name="options">Serializer options, or <c>null</c> for the framework defaults.</param>
    /// <param name="cancellationToken">Cancels serialization / deserialization.</param>
    /// <returns>A new session that starts from the same position and is not linked to the original.</returns>
    public static async Task<AgentSession> ForkSessionAsync(
        this AIAgent agent,
        AgentSession session,
        JsonSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (agent is null) throw new ArgumentNullException(nameof(agent));
        if (session is null) throw new ArgumentNullException(nameof(session));

        var state = await agent.SerializeSessionAsync(session, options, cancellationToken).ConfigureAwait(false);
        return await agent.DeserializeSessionAsync(state, options, cancellationToken).ConfigureAwait(false);
    }
}
