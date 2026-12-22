using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using VeloxDev.AI;
using VeloxDev.AI.Skills;


namespace VeloxDev.Extensions.Test.Agent.Skills;

internal sealed class SingleThreadContext : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];
    private readonly ManualResetEventSlim _started = new(false);

    public int ThreadId { get; private set; }

    public SingleThreadContext()
    {
        var thread = new Thread(() =>
        {
            ThreadId = Environment.CurrentManagedThreadId;
            _started.Set();
            SetSynchronizationContext(this);
            foreach (var (callback, state) in _queue.GetConsumingEnumerable())
                callback(state);
        })
        { IsBackground = true, Name = "skill-provider-context" };
        thread.Start();
        _started.Wait(TimeSpan.FromSeconds(5));
    }

    public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (Environment.CurrentManagedThreadId == ThreadId) { d(state); return; }

        using var done = new ManualResetEventSlim();
        Exception? failure = null;
        Post(_ =>
        {
            try { d(state); }
            catch (Exception ex) { failure = ex; }
            finally { done.Set(); }
        }, null);
        done.Wait(TimeSpan.FromSeconds(10));
        if (failure is not null) throw failure;
    }

    public void Dispose() => _queue.CompleteAdding();
}
