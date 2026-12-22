using Microsoft.Extensions.AI;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using VeloxDev.AI;
using VeloxDev.AI.Dashboard;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Extensions.Test.Agent.SubAgents;
using VeloxDev.WorkflowSystem;


namespace VeloxDev.Extensions.Test.Agent.Dashboard;

internal sealed class SingleThreadContext : SynchronizationContext, IDisposable
{
    private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback, object?)> _queue = [];
    private readonly ManualResetEventSlim _started = new(false);

    public int ThreadId { get; private set; }

    public SingleThreadContext()
    {
        var thread = new Thread(() =>
        {
            ThreadId = Environment.CurrentManagedThreadId;
            _started.Set();
            SetSynchronizationContext(this);
            foreach (var (callback, state) in _queue.GetConsumingEnumerable()) callback(state);
        })
        { IsBackground = true, Name = "dashboard-context" };
        thread.Start();
        _started.Wait(TimeSpan.FromSeconds(5));
    }

    public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));
    public void Dispose() => _queue.CompleteAdding();
}
