using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;

namespace VeloxDev.AI.Sessions;

/// <summary>
/// Serializes agent runs and buffers messages sent while one is in progress. The first message runs
/// immediately; later ones wait and are drained in order before the next run starts.
/// </summary>
/// <remarks>
/// The queue owns scheduling, not the session: a queued message runs against whatever agent/session the
/// delegate resolves at execution time. A cancelled or failed run clears the pending messages so the next
/// send starts from a clean slate.
/// </remarks>
public sealed class AgentMessageQueue
{
    private readonly Queue<Func<CancellationToken, Task>> _pending = new();
    private readonly object _gate = new();
    private bool _running;

    /// <summary>Raised when the running state or the pending count changes.</summary>
    public event Action? Changed;

    /// <summary>Whether a run is currently executing.</summary>
    public bool IsRunning
    {
        get { lock (_gate) return _running; }
    }

    /// <summary>Messages waiting for the current run to finish.</summary>
    public int PendingCount
    {
        get { lock (_gate) return _pending.Count; }
    }

    /// <summary>
    /// Runs <paramref name="message"/> now, or buffers it when another run is in progress.
    /// </summary>
    /// <param name="message">The user message.</param>
    /// <param name="run">Executes one message; the queue waits for its task before taking the next.</param>
    /// <param name="cancellationToken">Cancels the run; pending messages are discarded on cancellation.</param>
    public Task EnqueueAsync(
        string message,
        Func<string, CancellationToken, Task> run,
        CancellationToken cancellationToken = default)
    {
        if (run is null) throw new ArgumentNullException(nameof(run));
        return EnqueueOperationAsync(token => run(message, token), cancellationToken);
    }

    /// <summary>
    /// Runs an operation in the same serialized stream as messages, e.g. forking the session between turns.
    /// </summary>
    /// <param name="operation">The work to run when the queue reaches it.</param>
    /// <param name="cancellationToken">Cancels the operation; pending work is discarded on cancellation.</param>
    public async Task EnqueueOperationAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken = default)
    {
        if (operation is null) throw new ArgumentNullException(nameof(operation));

        var start = false;
        lock (_gate)
        {
            if (_running)
            {
                _pending.Enqueue(operation);
            }
            else
            {
                _running = true;
                start = true;
            }
        }

        RaiseChanged();
        if (!start) return;

        var current = operation;
        try
        {
            while (true)
            {
                await current(cancellationToken);

                lock (_gate)
                {
                    if (_pending.Count == 0)
                    {
                        _running = false;
                        current = null!;
                        break;
                    }

                    current = _pending.Dequeue();
                }

                RaiseChanged();
            }
        }
        catch
        {
            lock (_gate)
            {
                _pending.Clear();
                _running = false;
            }

            RaiseChanged();
            throw;
        }

        RaiseChanged();
    }

    /// <summary>
    /// Runs and buffers messages against an explicit agent/session pair. The pair is captured per message;
    /// use <see cref="EnqueueAsync"/> when the session may be replaced by a fork.
    /// </summary>
    /// <param name="agent">The agent to run.</param>
    /// <param name="session">The session to run against.</param>
    /// <param name="message">The user message.</param>
    /// <param name="streaming">Whether to drain the streaming path.</param>
    /// <param name="cancellationToken">Cancels the run; pending messages are discarded on cancellation.</param>
    public Task SendAsync(
        AIAgent agent,
        AgentSession session,
        string message,
        bool streaming = true,
        CancellationToken cancellationToken = default)
    {
        if (agent is null) throw new ArgumentNullException(nameof(agent));
        if (session is null) throw new ArgumentNullException(nameof(session));

        return EnqueueAsync(
            message,
            (text, ct) => RunAsync(agent, session, text, streaming, ct),
            cancellationToken);
    }

    private static async Task RunAsync(
        AIAgent agent, AgentSession session, string message, bool streaming, CancellationToken cancellationToken)
    {
        if (!streaming)
        {
            await agent.RunAsync(message, session, cancellationToken: cancellationToken);
            return;
        }

        await foreach (var _ in agent
            .RunStreamingAsync(message, session, cancellationToken: cancellationToken)
            .WithCancellation(cancellationToken))
        {
        }
    }

    private void RaiseChanged() => Changed?.Invoke();
}
