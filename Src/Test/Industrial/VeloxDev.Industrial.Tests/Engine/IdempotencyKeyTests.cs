using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Industrial.Tests.Engine;

/// <summary>
/// The idempotency key the engine exposes while driving a node: stable across retries, redirects and a checkpoint
/// resume, distinct per run and per logical node.
/// </summary>
[TestClass]
public sealed class IdempotencyKeyTests
{
    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>Every retry of one logical node sees the same key.</summary>
    [TestMethod]
    public async Task Retries_ShareOneKey()
    {
        var keys = new List<string?>();
        var attempts = 0;
        var node = new ProbeNode("retry");
        node.Handler = (context, _) =>
        {
            keys.Add(Key(context));
            if (++attempts < 3) throw new InvalidOperationException("retry me");
            return "ok";
        };

        var context = new RuntimeContext
        {
            MaxRetainedLogs = 0,
            RetryPolicy = new ExponentialBackoffRetry(maxAttempts: 3, baseDelayMs: 0),
        };

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(node), context, CancellationToken.None);

        Assert.HasCount(3, keys);
        Assert.IsFalse(string.IsNullOrEmpty(keys[0]));
        Assert.IsTrue(keys.All(key => key == keys[0]), $"keys differ across retries: {string.Join(", ", keys)}");
    }

    /// <summary>A node re-driven after a checkpoint resume sees the first run's key.</summary>
    [TestMethod]
    public async Task Resume_KeepsTheKey()
    {
        const int count = 10;
        const int resumeAt = 5;
        var (start, nodes) = BuildChain(count);
        var store = new InMemoryCheckpointStore();
        var graph = ProbeGraph.Compile(start);
        string? firstKey = null;

        using var cancellation = new CancellationTokenSource();
        var cancelOnce = true;
        nodes[resumeAt].Handler = (context, _) =>
        {
            firstKey = Key(context);
            if (cancelOnce)
            {
                cancelOnce = false;
                cancellation.Cancel();
            }

            return "ok";
        };

        var first = new RuntimeContext
        {
            CheckpointStore = store,
            CheckpointInterval = 4,
            MaxRetainedLogs = 0,
        };
        await new RuntimeEngine().RunAsync(graph, first, cancellation.Token);
        Assert.AreEqual(RunOutcome.Cancelled, first.Outcome);

        var checkpoint = await store.LoadAsync(CancellationToken.None);
        Assert.IsNotNull(checkpoint);
        Assert.HasCount(4, checkpoint.Outputs, "the run stopped before the next periodic save");

        string? resumedKey = null;
        nodes[resumeAt].Handler = (context, _) => { resumedKey = Key(context); return "ok"; };
        var resumed = new RuntimeContext
        {
            CheckpointStore = store,
            CheckpointInterval = 4,
            MaxRetainedLogs = 0,
        };
        await new RuntimeEngine().RunAsync(graph, resumed, CancellationToken.None, checkpoint);

        Assert.AreEqual(RunOutcome.Completed, resumed.Outcome);
        Assert.IsNotNull(firstKey);
        Assert.AreEqual(firstKey, resumedKey, "the resumed drive must reuse the logical node's key");
    }

    /// <summary>Two branches of one fan-out see distinct keys, both rooted in the run's id.</summary>
    [TestMethod]
    public async Task FanOutBranches_SeeTheirOwnKeys()
    {
        var source = new ProbeNode("source") { Handler = (_, _) => "SRC" };
        var left = new ProbeNode("left");
        var right = new ProbeNode("right");
        ProbeGraph.Wire(source, left);
        ProbeGraph.Wire(source, right);

        string? leftKey = null;
        string? rightKey = null;
        left.AsyncHandler = async (context, _) =>
        {
            leftKey = Key(context);
            await Task.Yield();
            return context.Input.Value;
        };
        right.AsyncHandler = async (context, _) =>
        {
            rightKey = Key(context);
            await Task.Yield();
            return context.Input.Value;
        };

        var context = new RuntimeContext { MaxRetainedLogs = 0 };
        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(source), context, CancellationToken.None);

        Assert.IsNotNull(context.RunId);
        Assert.IsFalse(string.IsNullOrEmpty(leftKey));
        Assert.IsFalse(string.IsNullOrEmpty(rightKey));
        Assert.AreNotEqual(leftKey, rightKey, "siblings must not share a key");
        StringAssert.StartsWith(leftKey, context.RunId + ":");
        StringAssert.StartsWith(rightKey, context.RunId + ":");
    }

    /// <summary>Different runs and different orders produce different keys.</summary>
    [TestMethod]
    public async Task RunsAndOrders_ProduceDistinctKeys()
    {
        var keys = new List<string?>();
        var (start, nodes) = BuildChain(3);
        foreach (var node in nodes)
        {
            node.Handler = (context, _) =>
            {
                lock (keys) keys.Add(Key(context));
                return "ok";
            };
        }

        var graph = ProbeGraph.Compile(start);
        await new RuntimeEngine().RunAsync(
            graph, new RuntimeContext { RunId = "run-a", MaxRetainedLogs = 0 }, CancellationToken.None);
        await new RuntimeEngine().RunAsync(
            graph, new RuntimeContext { RunId = "run-b", MaxRetainedLogs = 0 }, CancellationToken.None);

        Assert.HasCount(6, keys);
        Assert.AreEqual(6, keys.Distinct(StringComparer.Ordinal).Count(), "run id + order must be unique per drive");
    }

    /// <summary>
    /// A node that writes through a ledger keyed by the idempotency key applies its effect once per logical node,
    /// even though the engine drives one node twice (retry) and another twice (resume).
    /// </summary>
    [TestMethod]
    public async Task AKeyedEffectLedger_YieldsExactlyOnceEffects()
    {
        const int count = 5;
        using var cancellation = new CancellationTokenSource();
        var (start, nodes) = BuildChain(count);
        var ledger = new HashSet<string>(StringComparer.Ordinal);
        var effects = 0;
        var node2Attempts = 0;
        var cancelOnce = true;

        foreach (var node in nodes)
        {
            node.Handler = (context, _) =>
            {
                var key = Key(context);
                if (ledger.Add(key!)) effects++;
                return "ok";
            };
        }

        nodes[2].Handler = (context, _) =>
        {
            var key = Key(context);
            if (ledger.Add(key!)) effects++;
            if (++node2Attempts == 1) throw new InvalidOperationException("fail once");
            return "ok";
        };
        nodes[3].Handler = (context, _) =>
        {
            var key = Key(context);
            if (ledger.Add(key!)) effects++;
            if (cancelOnce)
            {
                cancelOnce = false;
                cancellation.Cancel();
            }

            return "ok";
        };

        var store = new InMemoryCheckpointStore();
        var graph = ProbeGraph.Compile(start);
        var first = new RuntimeContext
        {
            CheckpointStore = store,
            CheckpointInterval = 3,
            RetryPolicy = new ExponentialBackoffRetry(maxAttempts: 2, baseDelayMs: 0),
            MaxRetainedLogs = 0,
        };
        await new RuntimeEngine().RunAsync(graph, first, cancellation.Token);
        Assert.AreEqual(RunOutcome.Cancelled, first.Outcome);

        var checkpoint = await store.LoadAsync(CancellationToken.None);
        Assert.IsNotNull(checkpoint);
        Assert.HasCount(3, checkpoint.Outputs);

        var resumed = new RuntimeContext
        {
            CheckpointStore = store,
            CheckpointInterval = 3,
            MaxRetainedLogs = 0,
        };
        await new RuntimeEngine().RunAsync(graph, resumed, CancellationToken.None, checkpoint);

        Assert.AreEqual(RunOutcome.Completed, resumed.Outcome);
        Assert.AreEqual(count, effects, "each logical node's effect is applied once");
        Assert.HasCount(count, ledger);
        Assert.AreEqual(2, node2Attempts, "the retry happened");
        Assert.AreEqual(2, nodes[3].Calls.Count, "the cancel point was re-driven on resume");
    }

    private static string? Key(ITaskContext context)
        => ((IIdempotentTaskContext)context).CurrentIdempotencyKey;

    private static (ProbeNode Start, List<ProbeNode> Nodes) BuildChain(int count)
    {
        var nodes = new List<ProbeNode>(count);
        for (var index = 0; index < count; index++)
            nodes.Add(new ProbeNode($"n{index}") { Handler = (_, _) => "ok" });

        for (var index = 0; index + 1 < count; index++)
            ProbeGraph.Wire(nodes[index], nodes[index + 1]);

        return (nodes[0], nodes);
    }
}
