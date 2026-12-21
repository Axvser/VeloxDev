using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.AI.Workflow;

/// <summary>
/// The root scope's queue of asynchronous tasks: running sub-agents and human-interaction requests
/// forwarded from any scope in the same agent tree.
/// <para>
/// Interaction work is serialized so a host never has two dialogs competing for one slot; a child
/// interaction waits for its own entry in this queue while the root scope keeps the queue alive.
/// Root agent runs wait for <see cref="IsIdle"/> before completing, so the total queue drains before
/// the root turn ends.
/// </para>
/// </summary>
public sealed class AgentAsyncTaskQueue
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _interactionGate = new(1, 1);
    private readonly List<TaskCompletionSource<bool>> _idleWaiters = [];
    private int _pending;

    /// <summary>Raised whenever <see cref="PendingCount"/> changes.</summary>
    public event Action? Changed;

    /// <summary>Number of unfinished asynchronous tasks in this queue.</summary>
    public int PendingCount => Volatile.Read(ref _pending);

    /// <summary>Whether no asynchronous task is pending.</summary>
    public bool IsIdle => PendingCount == 0;

    internal Task Track(Func<Task> work)
    {
        if (work is null) throw new ArgumentNullException(nameof(work));
        BeginWork();
        return TrackCore(work);
    }

    private async Task TrackCore(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        finally
        {
            EndWork();
        }
    }

    internal async Task<T> EnqueueInteractionAsync<T>(
        Func<CancellationToken, Task<T>> interaction, CancellationToken cancellationToken = default)
    {
        if (interaction is null) throw new ArgumentNullException(nameof(interaction));

        BeginWork();
        try
        {
            // Keep the caller's synchronization context: host interaction handlers are wired on the UI
            // thread, and a queued child interaction must invoke the same handler on that context.
            await _interactionGate.WaitAsync(cancellationToken);
            try
            {
                return await interaction(cancellationToken);
            }
            finally
            {
                _interactionGate.Release();
            }
        }
        finally
        {
            EndWork();
        }
    }

    /// <summary>Waits until every task currently or subsequently tracked by this queue has finished.</summary>
    public async Task WaitForIdleAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            TaskCompletionSource<bool> waiter;
            lock (_gate)
            {
                if (Volatile.Read(ref _pending) == 0) return;
                waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _idleWaiters.Add(waiter);
            }

            using var registration = cancellationToken.CanBeCanceled
                ? cancellationToken.Register(static state => ((TaskCompletionSource<bool>)state!).TrySetCanceled(), waiter)
                : default;
            try
            {
                await waiter.Task.ConfigureAwait(false);
            }
            finally
            {
                lock (_gate) _idleWaiters.Remove(waiter);
            }
        }
    }

    private void BeginWork()
    {
        Interlocked.Increment(ref _pending);
        Changed?.Invoke();
    }

    private void EndWork()
    {
        if (Interlocked.Decrement(ref _pending) == 0) CompleteIdleWaiters();
        Changed?.Invoke();
    }

    private void CompleteIdleWaiters()
    {
        List<TaskCompletionSource<bool>> waiters;
        lock (_gate)
        {
            if (_idleWaiters.Count == 0) return;
            waiters = [.. _idleWaiters];
            _idleWaiters.Clear();
        }

        foreach (var waiter in waiters)
            waiter.TrySetResult(true);
    }
}
