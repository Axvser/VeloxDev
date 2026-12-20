using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.WorkflowSystem;


namespace VeloxDev.Extensions.Test.Agent.SubAgents;

internal sealed class FaultingChatClient(string message = "the model is unreachable") : IChatClient
{
    private int _calls;

    /// <summary>How many turns were attempted — the failure is per turn, not once for the whole run.</summary>
    public int CallCount => Volatile.Read(ref _calls);

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);

        // Returned rather than thrown: the framework's own try is around the await, and a synchronous throw
        // would look to a caller like a broken double rather than a failing model.
        return Task.FromException<ChatResponse>(new InvalidOperationException(message));
    }

    /// <summary>
    /// Fails for a streaming caller too. The throw sits in front of the yield because an async iterator's
    /// body runs only once it is enumerated, which is where the failure belongs; the unreachable yield is
    /// what makes the body an iterator at all.
    /// </summary>
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        throw new InvalidOperationException(message);
#pragma warning disable CS0162 // unreachable by design — see the remarks above
        yield return new ChatResponseUpdate(ChatRole.Assistant, string.Empty);
#pragma warning restore CS0162
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}