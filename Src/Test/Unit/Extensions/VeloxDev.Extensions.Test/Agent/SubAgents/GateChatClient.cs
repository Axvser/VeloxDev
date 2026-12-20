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

internal sealed class GateChatClient(string answer = "done") : IChatClient
{
    private readonly object _gate = new();
    private readonly List<TaskCompletionSource<bool>> _pending = [];
    private bool _open;
    private int _calls;

    /// <summary>How many turns have been asked for, including the ones still blocked.</summary>
    public int CallCount { get { lock (_gate) return _calls; } }

    /// <summary>How many turns are blocked right now.</summary>
    public int WaitingCount { get { lock (_gate) return _pending.Count; } }

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        TaskCompletionSource<bool> wait;
        lock (_gate)
        {
            _calls++;
            if (_open) return new ChatResponse(new ChatMessage(ChatRole.Assistant, answer));
            wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending.Add(wait);
        }

        // Registered on the waiting side only, exactly as the tool wrapper does: a turn already under way
        // must not be abandoned half-done by a token that fires later.
        using (cancellationToken.Register(() => wait.TrySetCanceled(cancellationToken)))
            await wait.Task.ConfigureAwait(false);

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, answer));
    }

    /// <summary>Lets every blocked turn finish, and every later one stop blocking.</summary>
    public void ReleaseAll()
    {
        List<TaskCompletionSource<bool>> waiting;
        lock (_gate)
        {
            _open = true;
            waiting = [.. _pending];
            _pending.Clear();
        }
        foreach (var wait in waiting) wait.TrySetResult(true);
    }

    /// <summary>Blocks the test thread until at least <paramref name="count"/> turns have arrived.</summary>
    public void WaitForCalls(int count, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (CallCount < count)
        {
            if (Environment.TickCount64 > deadline)
                throw new TimeoutException($"Only {CallCount} of {count} turn(s) arrived within {timeoutMs} ms.");
            Thread.Sleep(5);
        }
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