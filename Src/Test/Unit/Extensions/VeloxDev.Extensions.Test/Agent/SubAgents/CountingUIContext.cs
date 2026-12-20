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

internal sealed class CountingUIContext : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly Thread _pump;
    private readonly ConcurrentQueue<int> _ranOn = new();

    public CountingUIContext()
    {
        _pump = new Thread(Drain) { IsBackground = true, Name = "counting-ui" };
        _pump.Start();
    }

    /// <summary>The thread every posted callback runs on.</summary>
    public int PumpThreadId => _pump.ManagedThreadId;

    /// <summary>
    /// How many callbacks have been posted. Counted at <see cref="Post"/> rather than at the drain, so a
    /// test can assert "nothing was posted" without waiting and without being raced by a callback that is
    /// still on its way through the pump.
    /// </summary>
    public int PostCount { get; private set; }

    /// <summary>The thread id each drained callback observed, for asserting nothing ran elsewhere.</summary>
    public IReadOnlyCollection<int> RanOnThreads => _ranOn.ToArray();

    private void Drain()
    {
        SynchronizationContext.SetSynchronizationContext(this);
        foreach (var (callback, state) in _queue.GetConsumingEnumerable())
        {
            _ranOn.Enqueue(Environment.CurrentManagedThreadId);
            try { callback(state); }
            catch { /* a marshalled body settles its own task; the pump outlives it */ }
        }
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        lock (_queue) PostCount++;
        _queue.Add((d, state));
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (Environment.CurrentManagedThreadId == _pump.ManagedThreadId)
        {
            d(state);
            return;
        }

        using var done = new ManualResetEventSlim();
        Exception? failure = null;
        Post(_ =>
        {
            try { d(state); }
            catch (Exception ex) { failure = ex; }
            finally { done.Set(); }
        }, null);

        done.Wait();
        if (failure is not null) throw failure;
    }

    public void Dispose() => _queue.CompleteAdding();
}