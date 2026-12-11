using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 3/4: recovery of orphaned two-phase transactions. A record stopped before the decision rolls back and the
/// node is redriven; a record stopped after the decision finishes its commit, merges a Completed record that is
/// republished but never redriven; a checkpoint that already has the drive wins over the transaction record.
/// </summary>
[TestClass]
public class TransactionRecoveryTests
{
    private static TransactionOptions Options()
        => new() { Enabled = true, CallTimeout = TimeSpan.FromSeconds(10), RecoveryLease = TimeSpan.FromSeconds(30) };

    private static RuntimeContext RecoveryContext(ITransactionStore store, ITransactionResourceResolver? resolver = null)
        => new()
        {
            RunId = "run",
            Seed = "S",
            Transactions = new TransactionCoordinator(store, Options(), resolver),
            TransactionsEnabled = true,
        };

    private sealed class DictionaryResolver : ITransactionResourceResolver
    {
        private readonly Dictionary<string, IEnlistableResource> _resources = new(StringComparer.Ordinal);

        public DictionaryResolver Add(IEnlistableResource resource)
        {
            _resources[resource.ResourceId] = resource;
            return this;
        }

        public IEnlistableResource? Resolve(string resourceId)
            => _resources.TryGetValue(resourceId, out var resource) ? resource : null;
    }

    private static TransactionRecord Record(
        TransactionState state, string? result = null, bool hasResult = false, params string[] resources)
    {
        var record = new TransactionRecord
        {
            TransactionId = "tx-" + state,
            RunId = "run",
            IdempotencyKey = "run:0:0:1",
            NodeKey = "ProbeNode#0",
            Order = 0,
            RegionPath = "",
            Iteration = 0,
            PassEpoch = 1,
            State = state,
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
            Attempt = 1,
            Result = result,
            HasResult = hasResult,
        };

        for (var index = 0; index < resources.Length; index++)
            record.Resources.Add(new TransactionResourceRecord { ResourceId = resources[index], PrepareOrder = index });

        return record;
    }

    private static GraphSpec Single(ProbeNodeBase node) => new("Single", node, [node], []);

    private static GraphSpec Chain(string name, params ProbeNodeBase[] nodes)
    {
        var edges = new List<(ProbeNodeBase From, ProbeNodeBase To)>();
        for (var index = 0; index < nodes.Length - 1; index++)
        {
            ProbeGraph.Wire(nodes[index], nodes[index + 1]);
            edges.Add((nodes[index], nodes[index + 1]));
        }

        return new GraphSpec(name, nodes[0], nodes, edges);
    }

    private static CompiledGraph Dag(GraphSpec spec) => PlanRuntimeHarness.Compile(spec, GraphMode.Dag);

    private static ExecutionCheckpoint CheckpointWith(
        CompiledGraph graph, string nodeKey, object? output, bool published)
    {
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var nodes = ExecutionCheckpoint.NodesOf(plan);
        var checkpoint = new ExecutionCheckpoint
        {
            FormatVersion = ExecutionCheckpoint.CurrentFormatVersion,
            RunId = "run",
            Attempt = 1,
            PassEpoch = 1,
            Mode = (int)plan.Mode,
            Shape = [.. nodes.Select(entry => entry.Key)],
            Types = [.. nodes.Select(entry => entry.Node.GetType().Name)],
            EdgeShape = [.. plan.Edges.Select(edge => edge.Key)],
        };

        checkpoint.Outputs[nodeKey] = output;
        checkpoint.NodeExecutions.Add(new NodeExecutionCheckpoint
        {
            NodeKey = nodeKey,
            RegionPath = "",
            Iteration = 0,
            PassEpoch = 1,
            State = (int)NodeExecutionState.Completed,
            Output = output,
            Published = published,
        });

        // 已投递的 Completed 意味着产物已经进了出边；恢复时那条到达必须一起在检查点里，否则下游会等一条永远不来的边。
        if (published && plan.Edges.Count > 0)
        {
            checkpoint.EdgeBuffers.Add(new EdgeArrivalCheckpoint
            {
                EdgeKey = plan.Edges[0].Key,
                Value = output,
                TokenId = 1,
                RootTokenId = 1,
                Iteration = 0,
                PassEpoch = 1,
            });
        }

        return checkpoint;
    }

    [TestMethod]
    public async Task Transaction_Coordinates_UseRegionPathAndCheckpointNodeKey()
    {
        var spec = GraphFixtures.TerminatingLoop();
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        Func<IAccessContext, bool> guard = access => Convert.ToInt32(access.Value ?? 0) < 2;
        a.AccessGate = guard;
        b.AccessGate = guard;
        a.Handler = (ctx, _) => ctx.Input.Count > 0 ? ctx.Input.Arrivals[0].Iteration : -1;
        b.Handler = (ctx, _) => ctx.Input.Count > 0 ? ctx.Input.Arrivals[0].Iteration : -1;

        var graph = PlanRuntimeHarness.Compile(
            spec, new WorkflowCompileOptions { RequestedMode = GraphMode.Cyclic });
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var keys = new HashSet<string>(
            ExecutionCheckpoint.NodesOf(plan).Select(entry => entry.Key), StringComparer.Ordinal);

        var store = new InMemoryTransactionStore();
        var context = RecoveryContext(store);
        await PlanRuntimeHarness.RunAsync(graph, seed: "seed", context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        var records = await store.LoadOpenAsync("run", CancellationToken.None);
        Assert.IsGreaterThan(0, records.Count);

        var sawRegion = false;
        foreach (var record in records)
        {
            Assert.IsTrue(keys.Contains(record.NodeKey),
                $"node key '{record.NodeKey}' is the same stable checkpoint key the executor uses");
            if (record.RegionPath.Length > 0) sawRegion = true;
        }

        Assert.IsTrue(sawRegion, "a node driven inside a loop records its innermost region path");
    }

    [TestMethod]
    public async Task Recovery_PreparedRecord_RollsBack_AndRedrivesNode()
    {
        var log = new List<string>();
        var resource = new EnlistableProbeResource("r", log);
        var store = new InMemoryTransactionStore();
        await store.SaveAsync(Record(TransactionState.Prepared, resources: "r"), CancellationToken.None);

        var drives = 0;
        var node = new ProbeNode("a")
        {
            Handler = (_, _) =>
            {
                drives++;
                return "A";
            },
        };

        var context = RecoveryContext(store, new DictionaryResolver().Add(resource));
        await PlanRuntimeHarness.RunAsync(Dag(Single(node)), context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual(1, resource.RollbackCount, "an undecided record rolls its resources back");
        Assert.AreEqual(0, resource.CommitCount);
        Assert.AreEqual(1, drives, "the node is redriven after the rollback");

        var saved = await store.LoadAsync("run", "tx-Prepared", CancellationToken.None);
        Assert.AreEqual(TransactionState.RolledBack, saved!.State);
    }

    [TestMethod]
    public async Task Recovery_CommittingRecord_CommitsAndMergesWithoutRedrive()
    {
        var log = new List<string>();
        var resource = new EnlistableProbeResource("r", log);
        var store = new InMemoryTransactionStore();
        await store.SaveAsync(
            Record(TransactionState.Committing, result: "A-out", hasResult: true, resources: "r"),
            CancellationToken.None);

        var a = new ProbeNode("a") { Handler = (_, _) => "SHOULD-NOT-RUN" };
        object? seenByB = null;
        var b = new ProbeNode("b")
        {
            Handler = (ctx, _) =>
            {
                seenByB = ctx.Input.Value;
                return "B";
            },
        };

        var context = RecoveryContext(store, new DictionaryResolver().Add(resource));
        await PlanRuntimeHarness.RunAsync(Dag(Chain("RecoverCommitting", a, b)), context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual(1, resource.CommitCount, "the durable decision is committed on recovery");
        Assert.AreEqual(0, resource.RollbackCount, "a recorded decision is never rolled back");
        Assert.IsEmpty(a.Calls, "a committed-but-uncheckpointed drive is not redriven");
        Assert.AreEqual("A-out", seenByB, "the committed result is republished to the outgoing edge");

        var saved = await store.LoadAsync("run", "tx-Committing", CancellationToken.None);
        Assert.AreEqual(TransactionState.Committed, saved!.State);
    }

    [TestMethod]
    public async Task Recovery_CommittedRecord_MergesWithoutTouchingResources()
    {
        var store = new InMemoryTransactionStore();
        await store.SaveAsync(
            Record(TransactionState.Committed, result: "A-out", hasResult: true, resources: "r"),
            CancellationToken.None);

        var a = new ProbeNode("a") { Handler = (_, _) => "SHOULD-NOT-RUN" };
        object? seenByB = null;
        var b = new ProbeNode("b")
        {
            Handler = (ctx, _) =>
            {
                seenByB = ctx.Input.Value;
                return "B";
            },
        };

        var context = RecoveryContext(store);
        await PlanRuntimeHarness.RunAsync(Dag(Chain("RecoverCommitted", a, b)), context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.IsEmpty(a.Calls, "a committed record is evidence, not a reason to drive the node again");
        Assert.AreEqual("A-out", seenByB);

        var saved = await store.LoadAsync("run", "tx-Committed", CancellationToken.None);
        Assert.AreEqual(TransactionState.Committed, saved!.State, "a Committed record stays Committed");
    }

    [TestMethod]
    public async Task Recovery_CheckpointRecord_WinsOverTransactionResult()
    {
        var store = new InMemoryTransactionStore();
        await store.SaveAsync(
            Record(TransactionState.Committed, result: "tx-out", hasResult: true),
            CancellationToken.None);

        var a = new ProbeNode("a") { Handler = (_, _) => "SHOULD-NOT-RUN" };
        object? seenByB = null;
        var b = new ProbeNode("b")
        {
            Handler = (ctx, _) =>
            {
                seenByB = ctx.Input.Value;
                return "B";
            },
        };

        var graph = Dag(Chain("RecoverCheckpointWins", a, b));
        var checkpoint = CheckpointWith(graph, "ProbeNode#0", "cp-out", published: true);
        var context = RecoveryContext(store);

        await PlanRuntimeHarness.RunAsync(graph, context: context, resumeFrom: checkpoint);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.IsEmpty(a.Calls);
        Assert.AreEqual("cp-out", seenByB, "the checkpoint's published output wins over the transaction result");
    }

    [TestMethod]
    public async Task Recovery_NoStore_DoesNotRunRecovery()
    {
        var drives = 0;
        var node = new ProbeNode("a")
        {
            Handler = (_, _) =>
            {
                drives++;
                return "A";
            },
        };

        var context = new RuntimeContext { RunId = "run", Seed = "S" };
        await PlanRuntimeHarness.RunAsync(Dag(Single(node)), context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual(1, drives);
    }

    [TestMethod]
    public async Task Begin_CommittingRecord_FinishesCommitAndReplays()
    {
        var log = new List<string>();
        var resource = new EnlistableProbeResource("r", log);
        var store = new InMemoryTransactionStore();
        await store.SaveAsync(
            Record(TransactionState.Committing, result: "OUT", hasResult: true, resources: "r"),
            CancellationToken.None);

        var coordinator = new TransactionCoordinator(store, Options(), new DictionaryResolver().Add(resource));
        var scope = await coordinator.BeginAsync(
            new TransactionCoordinates("run", "run:0:0:1", "ProbeNode#0", 0, "", 0, 1), CancellationToken.None);

        Assert.IsTrue(scope.IsReplay, "a finishable decision is completed and replayed instead of starting a new attempt");
        Assert.AreEqual("OUT", scope.ReplayResult);
        Assert.AreEqual(1, resource.CommitCount);
        Assert.AreEqual(0, resource.RollbackCount);

        var saved = await store.LoadAsync("run", "tx-Committing", CancellationToken.None);
        Assert.AreEqual(TransactionState.Committed, saved!.State);
    }

    [TestMethod]
    public async Task Begin_CommittingRecordWithoutResolver_StillReportsDecisionRecorded()
    {
        var store = new InMemoryTransactionStore();
        await store.SaveAsync(
            Record(TransactionState.Committing, resources: "r"), CancellationToken.None);

        var coordinator = new TransactionCoordinator(store, Options());
        var error = await Assert.ThrowsExactlyAsync<TransactionCommitException>(
            () => coordinator.BeginAsync(
                new TransactionCoordinates("run", "run:0:0:1", "ProbeNode#0", 0, "", 0, 1), CancellationToken.None));

        Assert.IsTrue(error.DecisionRecorded, "an unreachable decision keeps the recorded-decision failure semantics");
        var saved = await store.LoadAsync("run", "tx-Committing", CancellationToken.None);
        Assert.AreEqual(TransactionState.Committing, saved!.State, "the record is left for a later recovery");
    }

    [TestMethod]
    public async Task Recovery_LeaseContention_SecondRecoveryRefuses()
    {
        // 工具启动的进程可能写不进 %TEMP%：与其它探针一致，把临时目录放在测试程序集旁边。
        var directory = Path.Combine(AppContext.BaseDirectory, "veloxdev-txn-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var first = new FileTransactionStore(directory);
            var second = new FileTransactionStore(directory);

            Assert.IsTrue(await first.TryAcquireRecoveryLeaseAsync("run", TimeSpan.FromMinutes(1), CancellationToken.None));
            Assert.IsFalse(
                await second.TryAcquireRecoveryLeaseAsync("run", TimeSpan.FromMinutes(1), CancellationToken.None),
                "a second store cannot recover the same run while the first holds the lease");

            var coordinator = new TransactionCoordinator(second, Options());
            await Assert.ThrowsExactlyAsync<TransactionRecoveryLeaseException>(
                () => coordinator.RecoverAsync("run", CancellationToken.None));

            await ((ITransactionRecoveryLease)first).ReleaseRecoveryLeaseAsync("run", CancellationToken.None);
            Assert.IsTrue(
                await second.TryAcquireRecoveryLeaseAsync("run", TimeSpan.FromMinutes(1), CancellationToken.None),
                "releasing the lease lets the next recovery proceed");
            await ((ITransactionRecoveryLease)second).ReleaseRecoveryLeaseAsync("run", CancellationToken.None);
        }
        finally
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
        }
    }
}
