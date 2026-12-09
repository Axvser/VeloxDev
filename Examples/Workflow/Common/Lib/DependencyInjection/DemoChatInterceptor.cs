using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using VeloxDev.AI.Sessions;

namespace Demo.DependencyInjection;

/// <summary>
/// The demo's chat tap: it sees each request after the model selector and each response before the caller.
/// The demo uses <c>CreateAgent</c>, which is what wraps the client this seam runs on.
/// </summary>
public sealed class DemoChatInterceptor : IAgentChatInterceptor
{
    private static int requests;
    private static int responses;

    /// <summary>How many chat requests this process has seen.</summary>
    public static int Requests => Volatile.Read(ref requests);

    /// <summary>How many chat responses this process has seen.</summary>
    public static int Responses => Volatile.Read(ref responses);

    /// <inheritdoc />
    public ValueTask<AgentChatRequest> BeforeAsync(
        AgentChatRequest request, AgentSessionContext? session, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref requests);
        Debug.WriteLine($"[demo-chat] → {request.Messages.Count} message(s), model={request.Options?.ModelId ?? "(default)"}");
        return new(request);
    }

    /// <inheritdoc />
    public ValueTask<ChatResponse> AfterAsync(
        AgentChatRequest request, ChatResponse response, AgentSessionContext? session, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref responses);
        Debug.WriteLine($"[demo-chat] ← {response.Messages.Count} message(s)");
        return new(response);
    }

    /// <inheritdoc />
    public ValueTask OnStreamingAsync(
        AgentChatRequest request, ChatResponseUpdate update, AgentSessionContext? session,
        CancellationToken cancellationToken)
        => default;
}
