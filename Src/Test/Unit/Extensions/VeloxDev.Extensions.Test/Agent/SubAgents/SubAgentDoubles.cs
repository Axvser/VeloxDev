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

/// <summary>
/// A chat client that answers at once, so a spawned sub-agent reaches <c>Completed</c> without a wait.
/// </summary>
internal sealed class InstantChatClient(string answer = "done") : IChatClient
{
    private int _calls;

    /// <summary>How many turns were asked for.</summary>
    public int CallCount => Volatile.Read(ref _calls);

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield return new ChatResponseUpdate(ChatRole.Assistant, answer);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}

/// <summary>
/// A chat client that answers at once and reports token usage, for the plumbing that carries it from
/// <see cref="ChatResponse.Usage"/> onto the roster row.
/// <para>
/// Separate from <see cref="InstantChatClient"/> rather than an option on it: the rest of the suite asserts
/// on children whose provider reports nothing, and a default that fabricated counts would quietly weaken
/// those assertions. One type per claim also means a failure here is about the plumbing, not the answer.
/// </para>
/// </summary>

/// <summary>
/// A chat client that stops inside <c>GetResponseAsync</c> until the test lets it go.
/// <para>
/// The double the suite was missing: everything about dispatch-and-poll — several children running at
/// once, a wait that times out, a cancellation, a spawn that must return while the child keeps working —
/// needs a child that is reliably still running when the assertion is made.
/// </para>
/// </summary>

/// <summary>
/// A chat client whose first turns ask for a tool and whose last answers, so a test can drive real child
/// calls through the agent loop and observe what they cost.
/// </summary>

/// <summary>
/// A chat client whose every turn fails, so a child reaches <c>Failed</c>.
/// <para>
/// The counterpart to <see cref="GateChatClient"/> plus a cancellation: between them every finish a row can
/// have is reachable without a model, which is what lets the panel's counters be tested at all.
/// </para>
/// </summary>

/// <summary>
/// A <see cref="SynchronizationContext"/> with a real pump of its own, so a test can tell marshalling that
/// works from marshalling that only appears to.
/// <para>
/// Deliberately not the blocking <c>Send</c> fake the thread-affinity tests use: tool bodies are marshalled
/// by posting and awaiting, and a context that only implements <c>Send</c> would deadlock on the very call
/// it is supposed to prove. This one queues, and a background thread drains the queue — which is what a
/// dispatcher does, and what makes "the UI thread stays free while a child runs" a testable claim.
/// </para>
/// </summary>

/// <summary>
/// A tree, a scope over it, and a sub-agent subsystem attached — the arrangement every test in this folder
/// starts from.
/// </summary>
