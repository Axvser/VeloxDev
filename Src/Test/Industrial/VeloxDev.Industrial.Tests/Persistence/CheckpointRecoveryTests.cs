using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Industrial.Tests.Persistence;

/// <summary>
/// A checkpoint is written after each successful node, so a save that fails leaves the run continuing from the
/// last place that was actually written. Resuming therefore re-drives the node whose save was lost: the store is
/// at-least-once, not exactly-once.
/// </summary>
[TestClass]
public sealed class CheckpointRecoveryTests
{
    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// The fourth save fails; the failing store also cancels the run, so the run stops before the next node. The
    /// resume re-drives the node whose save was lost, and everything already written is skipped.
    /// </summary>
    /// <remarks>
    /// The cancellation has to come from the save itself, not from the node body: a cancelled run deliberately does
    /// not write a new checkpoint (<c>SaveCheckpointAsync</c> returns when the token is cancelled), so a node that
    /// cancels in its body never reaches the injected failing save.
    /// </remarks>
    [TestMethod]
    public async Task AResumeAfterAFailedSave_ReDrivesTheNodeThatWasNotWritten()
    {
        const int count = 10;
        var (start, nodes) = BuildChain(count);

        using var cancellation = new CancellationTokenSource();
        var store = new FlakyStore(failOnSave: 4, onFailure: cancellation.Cancel);
        var first = new RuntimeContext { CheckpointStore = store, MaxRetainedLogs = 0 };

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(start), first, cancellation.Token);

        Assert.AreEqual(RunOutcome.Cancelled, first.Outcome);
        Assert.IsTrue(store.FailedSaves >= 1, "the injected save and every later one must fail");

        var checkpoint = await store.LoadAsync(CancellationToken.None);
        Assert.IsNotNull(checkpoint);
        Assert.HasCount(3, checkpoint.Outputs, "only nodes 0..2 were written; node 3's save was the one that failed");

        var resumed = new RuntimeContext { CheckpointStore = store, MaxRetainedLogs = 0 };
        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(start), resumed, CancellationToken.None, checkpoint);

        Assert.AreEqual(RunOutcome.Completed, resumed.Outcome);
        Assert.AreEqual(1, nodes[0].Calls.Count, "a written and checkpointed node is skipped");
        Assert.AreEqual(1, nodes[1].Calls.Count);
        Assert.AreEqual(1, nodes[2].Calls.Count);
        Assert.AreEqual(2, nodes[3].Calls.Count, "the node whose save failed must be driven again");
        Assert.AreEqual(1, nodes[4].Calls.Count, "nodes after the stop point run once on the resume");
        Assert.AreEqual(1, nodes[5].Calls.Count);
    }

    private static (ProbeNode Start, List<ProbeNode> Nodes) BuildChain(int count)
    {
        var nodes = new List<ProbeNode>(count);
        for (var index = 0; index < count; index++)
        {
            nodes.Add(new ProbeNode($"n{index}") { Handler = (_, _) => "ok" });
        }

        for (var index = 0; index + 1 < count; index++)
        {
            ProbeGraph.Wire(nodes[index], nodes[index + 1]);
        }

        return (nodes[0], nodes);
    }

    private sealed class FlakyStore : IExecutionCheckpointStore
    {
        private readonly int _failOnSave;
        private readonly Action? _onFailure;
        private ExecutionCheckpoint? _last;
        private int _saves;

        public FlakyStore(int failOnSave, Action? onFailure = null)
        {
            _failOnSave = failOnSave;
            _onFailure = onFailure;
        }

        public int FailedSaves { get; private set; }

        public Task SaveAsync(ExecutionCheckpoint checkpoint, CancellationToken cancellationToken)
        {
            _saves++;
            // 从注入点起所有保存都失败：模拟磁盘已经不可写，结束时的强制保存也救不回来。
            if (_saves >= _failOnSave)
            {
                FailedSaves++;
                _onFailure?.Invoke();
                throw new IOException("the disk is full");
            }

            _last = checkpoint;
            return Task.CompletedTask;
        }

        public Task<ExecutionCheckpoint?> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult(_last);
    }
}
