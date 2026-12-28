using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.SubAgents;

[TestClass]
public class AgentAsyncTaskQueueTests
{
    [TestMethod]
    public async Task RootAgentRun_WaitsForTheTotalAsyncQueue()
    {
        await using var scope = new WorkflowAgentScope(new TreeDefaultViewModel());
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var tracked = new TrackedLease(scope.AsyncTasks.Track(() => gate.Task));
        var agent = scope.CreateAgent(new InstantChatClient(), new ChatClientAgentOptions
        {
            ChatOptions = new ChatOptions { Instructions = "test" },
            AIContextProviders = scope.CreateContextProviders(),
        });

        var run = agent.RunAsync("hello");
        await Task.Delay(50);

        Assert.IsFalse(run.IsCompleted, "the root run must stay active while the total queue has unfinished tasks");

        gate.TrySetResult();
        await run;

        Assert.IsTrue(scope.AsyncTasks.IsIdle);
    }

    [TestMethod]
    public async Task ChildRun_IsTrackedInTheRootQueueUntilItCompletes()
    {
        var client = new GateChatClient();
        await using var fx = new SubAgentFixture(client: client, ui: new SerializingContext(), maxToolCalls: 20);

        var id = fx.Spawn("wait");
        client.WaitForCalls(1);

        Assert.IsTrue(fx.Scope.AsyncTasks.PendingCount >= 1,
            "a running child is an async task in the root queue");

        client.ReleaseAll();
        SubAgentFixture.WaitFor(() => fx.RowOf(id).State == SubAgentState.Completed);
        SubAgentFixture.WaitFor(() => fx.Scope.AsyncTasks.IsIdle);
    }

    [TestMethod]
    public async Task ChildInteractions_AreSerializedThroughTheRootQueue()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var maxActive = 0;
        var calls = 0;

        await using var fx = new SubAgentFixture(maxToolCalls: 20);
        fx.Scope.SetSelectionHandler(async args =>
        {
            var current = Interlocked.Increment(ref active);
            if (current > maxActive) maxActive = current;
            var call = Interlocked.Increment(ref calls);
            try
            {
                if (call == 1)
                {
                    entered.TrySetResult();
                    await release.Task;
                }

                args.SelectedOption = args.Options.Count > 0 ? args.Options[0] : null;
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });

        var id = fx.Spawn("idle");
        SubAgentFixture.WaitFor(() => fx.RowOf(id).State == SubAgentState.Completed);
        SubAgentFixture.WaitFor(() => fx.Scope.AsyncTasks.IsIdle);
        var child = fx.ChildScope(id);
        Assert.AreSame(fx.Scope.AsyncTasks, child.AsyncTasks,
            "a child scope forwards its async task queue to the root scope");

        var tool = SubAgentFixture.ProviderToolOf(child, "RequestSelection");
        var first = tool.InvokeAsync(SelectionArgs(), CancellationToken.None).AsTask();
        await entered.Task;
        var second = tool.InvokeAsync(SelectionArgs(), CancellationToken.None).AsTask();
        SubAgentFixture.WaitFor(() => fx.Scope.AsyncTasks.PendingCount >= 2);

        Assert.AreEqual(1, Volatile.Read(ref calls), "the second interaction must wait behind the first");

        release.TrySetResult();
        await Task.WhenAll(first, second);

        Assert.AreEqual(2, Volatile.Read(ref calls));
        Assert.AreEqual(1, maxActive, "child interactions run one at a time through the root queue");
        Assert.IsTrue(fx.Scope.AsyncTasks.IsIdle);
    }

    private static AIFunctionArguments SelectionArgs() => new()
    {
        ["prompt"] = "Pick one.",
        ["optionsJson"] = "[\"A\"]",
        ["freeTextPrompt"] = "Other",
    };

    /// <summary>Keeps the tracked task alive until the test ends without requiring a synchronous wait.</summary>
    private sealed class TrackedLease(Task task) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => new(task.ContinueWith(static _ => { }, TaskScheduler.Default));
    }

    private sealed class SerializingContext : SynchronizationContext
    {
        private readonly object _gate = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_gate)
            {
                var previous = Current;
                SetSynchronizationContext(this);
                try { d(state); }
                finally { SetSynchronizationContext(previous); }
            }
        }
    }
}
