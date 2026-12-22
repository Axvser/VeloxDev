using Microsoft.Extensions.AI;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Dashboard;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Dashboard;

/// <summary>
/// What happens to a panel when the thread it marshals to has gone away: the coalescing flag must not
/// latch, and collection writes must still land on the bound thread.
/// </summary>
[TestClass]
public class DispatchFailureTests
{
    /// <summary>
    /// The first posted rebuild throws. The queued flag must be reset, or every later change is silently
    /// dropped for the rest of the panel's life.
    /// </summary>
    [TestMethod]
    public async Task AFailedDashboardRebuildPost_DoesNotLatchTheQueuedFlag()
    {
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel());
        var ui = new ThrowingOnceContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(ui);
        AgentDashboardViewModel panel;
        try
        {
            panel = AgentDashboardViewModel.Create(scope);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        using (panel)
        {
            var rebuilds = 0;
            panel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(panel.SystemToolSummary))
                    Interlocked.Increment(ref rebuilds);
            };

            await Task.Run(() => scope.ConfigureMaxToolCalls(5));
            Assert.AreEqual(0, Volatile.Read(ref rebuilds), "the rebuild never ran, so nothing was rebuilt");

            await Task.Run(() => scope.ConfigureMaxToolCalls(7));
            Assert.AreEqual(1, Volatile.Read(ref rebuilds), "a later change must still rebuild");
        }
    }

    /// <summary>
    /// Unloading a server clears its UI-bound tool rows. The clear must run on the scope's UI context even
    /// though the await resumes on a pool thread.
    /// </summary>
    [TestMethod]
    public async Task UnloadingAServer_ClearsItsToolRowsOnTheUiContext()
    {
        var mcp = new McpScope();
        mcp.SeedLoadedTools("seeded", [AIFunctionFactory.Create(() => "ok", "seeded_tool")]);
        using var context = new SingleThreadContext();
        mcp.SetSynchronizationContext(context);

        var row = new McpServerMemberViewModel(mcp, mcp.Status.Servers.Single());
        row.RebuildTools();
        Assert.IsNotEmpty(row.Tools, "precondition: the row shows the server's tools");

        var observed = new ConcurrentQueue<int>();
        row.Tools.CollectionChanged += (_, _) =>
            observed.Enqueue(Environment.CurrentManagedThreadId);

        await row.UnloadAsync();

        Assert.IsEmpty(row.Tools);
        Assert.IsFalse(observed.IsEmpty, "clearing must reach the bound collection");
        Assert.IsTrue(observed.All(id => id == context.ThreadId),
            "the UI-bound collection may only be written on its own thread");
    }

    // 第一次投递抛出，之后像正常的同步上下文一样直接执行回调。
    private sealed class ThrowingOnceContext : SynchronizationContext
    {
        private int _posted;

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (Interlocked.Exchange(ref _posted, 1) == 0)
                throw new InvalidOperationException("the dispatcher is shutting down");
            d(state);
        }
    }

    // 独占一个线程的上下文，行为与真实调度器一致。
    private sealed class SingleThreadContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];
        private readonly ManualResetEventSlim _started = new(false);

        public int ThreadId { get; private set; }

        public SingleThreadContext()
        {
            var thread = new Thread(() =>
            {
                ThreadId = Environment.CurrentManagedThreadId;
                SetSynchronizationContext(this);
                foreach (var (callback, state) in _queue.GetConsumingEnumerable())
                    callback(state);
            })
            { IsBackground = true, Name = "dispatch-failure-context" };
            thread.Start();
            _started.Wait(TimeSpan.FromSeconds(5));
        }

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public void Dispose() => _queue.CompleteAdding();
    }
}
