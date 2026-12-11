using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 2/4: the node-drive two-phase commit. A clean drive prepares then commits its enlisted resources before the
/// engine records the node as completed; a failed drive rolls them back; a committed decision is never rolled back
/// or retried, and a committed record replays its stored result instead of driving the node again.
/// </summary>
[TestClass]
public class TransactionTests
{
    private static TransactionOptions Options()
        => new() { Enabled = true, CallTimeout = TimeSpan.FromSeconds(10) };

    private static RuntimeContext TransactionContext(
        ITransactionStore store, string runId = "run", INodeRetryPolicy? retry = null)
        => new()
        {
            RunId = runId,
            Seed = "S",
            Transactions = new TransactionCoordinator(store, Options()),
            TransactionsEnabled = true,
            RetryPolicy = retry,
        };

    private static TransactionCoordinates Coordinates(string key = "run:0:0:1", string runId = "run")
        => new(runId, key, "node", 0, "", 0, 1);

    private static GraphSpec Single(ProbeNodeBase node)
        => new("Single", node, [node], []);

    private static GraphSpec Chain(string name, params ProbeNodeBase[] nodes)
    {
        var edges = new List<(ProbeNodeBase From, ProbeNodeBase To)>();
        for (var i = 0; i < nodes.Length - 1; i++)
        {
            ProbeGraph.Wire(nodes[i], nodes[i + 1]);
            edges.Add((nodes[i], nodes[i + 1]));
        }

        return new GraphSpec(name, nodes[0], nodes, edges);
    }

    private static CompiledGraph Dag(GraphSpec spec) => PlanRuntimeHarness.Compile(spec, GraphMode.Dag);

    // ── 提交 / 回滚顺序 ───────────────────────────────────────────────────

    [TestMethod]
    public async Task Transaction_Commit_CallsPrepareThenCommitInEnlistmentOrder()
    {
        var log = new List<string>();
        var r1 = new EnlistableProbeResource("r1", log);
        var r2 = new EnlistableProbeResource("r2", log);
        var node = new ProbeNode("a")
        {
            Handler = (_, _) =>
            {
                WorkflowTransaction.Enlist(r1);
                WorkflowTransaction.Enlist(r2);
                return "A";
            },
        };

        var store = new InMemoryTransactionStore();
        var context = TransactionContext(store);
        await PlanRuntimeHarness.RunAsync(Dag(Single(node)), context: context);

        CollectionAssert.AreEqual(
            new[] { "prepare:r1", "prepare:r2", "commit:r1", "commit:r2" }, log,
            "prepare and commit follow enlistment order");
        Assert.AreEqual(RunOutcome.Completed, context.Outcome);

        var open = await store.LoadOpenAsync("run", CancellationToken.None);
        Assert.HasCount(1, open);
        Assert.AreEqual(TransactionState.Committed, open[0].State);
        Assert.IsTrue(open[0].HasResult);
        Assert.AreEqual("A", open[0].Result);
    }

    [TestMethod]
    public async Task Transaction_NoEnlistment_CommitsEmptyScope()
    {
        var node = new ProbeNode("a") { Handler = (_, _) => "A" };
        var store = new InMemoryTransactionStore();
        var context = TransactionContext(store);

        await PlanRuntimeHarness.RunAsync(Dag(Single(node)), context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        var open = await store.LoadOpenAsync("run", CancellationToken.None);
        Assert.HasCount(1, open);
        Assert.AreEqual(TransactionState.Committed, open[0].State);
        Assert.IsEmpty(open[0].Resources);
    }

    [TestMethod]
    public async Task Transaction_Failure_RollsBackInReverseEnlistmentOrder()
    {
        var log = new List<string>();
        var r1 = new EnlistableProbeResource("r1", log);
        var r2 = new EnlistableProbeResource("r2", log);
        var node = new ProbeNode("a")
        {
            Handler = (_, _) =>
            {
                WorkflowTransaction.Enlist(r1);
                WorkflowTransaction.Enlist(r2);
                throw new InvalidOperationException("node failed");
            },
        };

        var store = new InMemoryTransactionStore();
        var context = TransactionContext(store);
        await PlanRuntimeHarness.RunAsync(Dag(Single(node)), context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        CollectionAssert.AreEqual(
            new[] { "rollback:r2", "rollback:r1" }, log,
            "a failed drive rolls back in reverse enlistment order");
        Assert.AreEqual(0, r1.CommitCount);
        Assert.AreEqual(0, r2.CommitCount);

        var open = await store.LoadOpenAsync("run", CancellationToken.None);
        Assert.IsEmpty(open, "a rolled-back transaction is terminal and not reported as open");
    }

    [TestMethod]
    public async Task Transaction_PrepareFailure_RollsBackPreparedResources_AndFailsNode()
    {
        var log = new List<string>();
        var r1 = new EnlistableProbeResource("r1", log);
        var r2 = new EnlistableProbeResource("r2", log) { PrepareFailure = new InvalidOperationException("prepare failed") };
        var node = new ProbeNode("a")
        {
            Handler = (_, _) =>
            {
                WorkflowTransaction.Enlist(r1);
                WorkflowTransaction.Enlist(r2);
                return "A";
            },
        };

        var store = new InMemoryTransactionStore();
        var context = TransactionContext(store);
        await PlanRuntimeHarness.RunAsync(Dag(Single(node)), context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        CollectionAssert.AreEqual(
            new[] { "prepare:r1", "prepare:r2", "rollback:r1" }, log,
            "only the prepared subset is rolled back, and commit never runs");
        Assert.AreEqual(0, r2.RollbackCount);
        Assert.AreEqual(0, r1.CommitCount);
        Assert.AreEqual(0, r2.CommitCount);
    }

    [TestMethod]
    public async Task Transaction_WriteAheadStates_ArePersistedInOrder()
    {
        var resource = new EnlistableProbeResource("r");
        var node = new ProbeNode("a")
        {
            Handler = (_, _) =>
            {
                WorkflowTransaction.Enlist(resource);
                return "A";
            },
        };

        var store = new RecordingTransactionStore();
        var context = TransactionContext(store);
        await PlanRuntimeHarness.RunAsync(Dag(Single(node)), context: context);

        CollectionAssert.AreEqual(
            new[]
            {
                TransactionState.Open,
                TransactionState.Preparing,
                TransactionState.Prepared,
                TransactionState.Committing,
                TransactionState.Committed,
            },
            store.States,
            "the durable record advances one write-ahead state at a time");
    }

    // ── 提交失败：决策已写，不回滚、不重试 ────────────────────────────────

    [TestMethod]
    public async Task Transaction_CommitFailure_KeepsCommittingRecord_AndFailsRun()
    {
        var log = new List<string>();
        var resource = new EnlistableProbeResource("r", log) { CommitFailure = new InvalidOperationException("commit failed") };
        var retry = new CountingRetryPolicy(maxAttempts: 4);
        var node = new ProbeNode("a")
        {
            Handler = (_, _) =>
            {
                WorkflowTransaction.Enlist(resource);
                return "A";
            },
        };

        var store = new InMemoryTransactionStore();
        var context = TransactionContext(store, retry: retry);
        await PlanRuntimeHarness.RunAsync(Dag(Single(node)), context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.HasCount(1, node.Calls, "the node is never driven again after the decision");
        Assert.AreEqual(0, retry.Calls, "the node retry policy is never consulted for a recorded decision");
        CollectionAssert.AreEqual(new[] { "prepare:r", "commit:r" }, log);

        var open = await store.LoadOpenAsync("run", CancellationToken.None);
        Assert.HasCount(1, open);
        Assert.AreEqual(TransactionState.Committing, open[0].State,
            "a commit failure after the decision keeps the record committed-to-commit");
        Assert.AreEqual(0, resource.RollbackCount);
    }

    // ── 取消：决策之前回滚，决策之后仍提交 ────────────────────────────────

    [TestMethod]
    public async Task Transaction_Cancellation_BeforeDecision_RollsBack()
    {
        var log = new List<string>();
        var r1 = new EnlistableProbeResource("r1", log);
        var r2 = new EnlistableProbeResource("r2", log);
        var firstPrepared = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        r1.PrepareHook = (_, _) =>
        {
            firstPrepared.TrySetResult(true);
            return Task.CompletedTask;
        };
        r2.PrepareHook = async (_, token) => await Task.Delay(Timeout.Infinite, token);

        var store = new InMemoryTransactionStore();
        var coordinator = new TransactionCoordinator(store, Options());
        var scope = await coordinator.BeginAsync(Coordinates(), CancellationToken.None);
        scope.Enlist(r1);
        scope.Enlist(r2);

        using var cts = new CancellationTokenSource();
        var commit = coordinator.CommitAsync(scope, cts.Token);
        await firstPrepared.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        try
        {
            await commit;
            Assert.Fail("the commit should surface the caller's cancellation");
        }
        catch (OperationCanceledException)
        {
        }

        Assert.AreEqual(1, r1.RollbackCount, "an already prepared resource is rolled back");
        Assert.AreEqual(0, r2.RollbackCount);
        Assert.AreEqual(0, r1.CommitCount);

        var record = await store.LoadAsync("run", scope.TransactionId, CancellationToken.None);
        Assert.AreEqual(TransactionState.RolledBack, record!.State);
    }

    [TestMethod]
    public async Task Transaction_Cancellation_AfterDecision_StillCommits()
    {
        var log = new List<string>();
        var resource = new EnlistableProbeResource("r", log);
        var committing = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        resource.CommitHook = async (_, _) =>
        {
            committing.TrySetResult(true);
            await release.Task;
        };

        var store = new InMemoryTransactionStore();
        var coordinator = new TransactionCoordinator(store, Options());
        var scope = await coordinator.BeginAsync(Coordinates(), CancellationToken.None);
        scope.Enlist(resource);

        using var cts = new CancellationTokenSource();
        var commit = coordinator.CommitAsync(scope, cts.Token);
        await committing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();   // 决策已经落盘：提交继续
        release.TrySetResult(true);

        await commit;
        Assert.AreEqual(1, resource.CommitCount);
        Assert.AreEqual(0, resource.RollbackCount);
        CollectionAssert.AreEqual(new[] { "prepare:r", "commit:r" }, log);

        var record = await store.LoadAsync("run", scope.TransactionId, CancellationToken.None);
        Assert.AreEqual(TransactionState.Committed, record!.State);
    }

    // ── 回放与幂等键 ──────────────────────────────────────────────────────

    [TestMethod]
    public async Task Transaction_Resume_CommittedScope_ReplaysStoredResult()
    {
        var store = new InMemoryTransactionStore();
        var coordinator = new TransactionCoordinator(store, Options());
        var scope = await coordinator.BeginAsync(Coordinates(), CancellationToken.None);
        scope.SetResult("OUT");
        await coordinator.CommitAsync(scope, CancellationToken.None);

        var replay = await new TransactionCoordinator(store, Options()).BeginAsync(Coordinates(), CancellationToken.None);

        Assert.IsTrue(replay.IsReplay);
        Assert.AreEqual("OUT", replay.ReplayResult);
        Assert.AreEqual(scope.TransactionId, replay.TransactionId);
    }

    [TestMethod]
    public async Task Transaction_Replay_DoesNotDriveTheNodeAgain()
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

        var graph = Dag(Single(node));
        var store = new InMemoryTransactionStore();
        await PlanRuntimeHarness.RunAsync(graph, context: TransactionContext(store));
        Assert.AreEqual(1, drives);

        var second = TransactionContext(store);
        await PlanRuntimeHarness.RunAsync(graph, context: second);

        Assert.AreEqual(1, drives, "a committed key replays its stored result instead of driving the node");
        Assert.AreEqual(RunOutcome.Completed, second.Outcome);
    }

    [TestMethod]
    public async Task Transaction_IdempotencyKey_IsStableAcrossRetries_WithNewTransactionId()
    {
        var keys = new List<string>();
        var transactionIds = new List<string>();
        var attempts = 0;
        var node = new ProbeNode("a");
        node.Handler = (ctx, _) =>
        {
            keys.Add(((IIdempotentTaskContext)ctx).CurrentIdempotencyKey ?? "");
            transactionIds.Add(WorkflowTransaction.Current?.TransactionId ?? "");
            attempts++;
            if (attempts == 1) throw new InvalidOperationException("retry me");
            return "A";
        };

        var store = new InMemoryTransactionStore();
        var context = TransactionContext(store, retry: new CountingRetryPolicy(maxAttempts: 2));
        await PlanRuntimeHarness.RunAsync(Dag(Single(node)), context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual(2, attempts);
        Assert.AreEqual("run:0:0:1", keys[0]);
        Assert.AreEqual(keys[0], keys[1], "a retry keeps the same idempotency key");
        Assert.AreNotEqual(transactionIds[0], transactionIds[1], "a retry is a new transaction id");
    }

    // ── 重定向：提交前回滚，提交后走补偿器 ────────────────────────────────

    [TestMethod]
    public async Task Transaction_Redirect_BeforeCommit_RollsBack()
    {
        var log = new List<string>();
        var resource = new EnlistableProbeResource("r", log);
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var c = new RedirectableNode("c");
        c.Handler = (ctx, _) =>
        {
            if (((IRuntimeContext)ctx).Attempt == 1)
            {
                WorkflowTransaction.Enlist(resource);
                ((IRunLog)ctx).Error("fail the first pass");
                return null;
            }

            return "C";
        };
        c.Resolve = ctx => ctx.Attempt == 1 ? a : null;

        var store = new InMemoryTransactionStore();
        var context = TransactionContext(store);
        await PlanRuntimeHarness.RunAsync(Dag(Chain("RedirectBefore", a, c)), context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual(0, resource.PrepareCount, "the failed drive never reaches prepare");
        Assert.AreEqual(0, resource.CommitCount);
        Assert.AreEqual(1, resource.RollbackCount, "the failed drive's scope is rolled back before the redirect");
        Assert.HasCount(2, c.Calls);
    }

    [TestMethod]
    public async Task Transaction_Redirect_AfterCommit_UsesCompensator_Not2PC()
    {
        var log = new List<string>();
        var resource = new EnlistableProbeResource("r", log);
        var transactionIds = new List<string>();

        var a = new CompensableNode("a");
        a.Handler = (_, _) =>
        {
            WorkflowTransaction.Enlist(resource);
            transactionIds.Add(WorkflowTransaction.Current!.TransactionId);
            return "A";
        };

        var c = new RedirectableNode("c");
        c.Handler = (ctx, _) =>
        {
            if (((IRuntimeContext)ctx).Attempt == 1)
            {
                ((IRunLog)ctx).Error("fail after a committed node");
                return null;
            }

            return "C";
        };
        c.Resolve = ctx => ctx.Attempt == 1 ? a : null;

        var store = new InMemoryTransactionStore();
        var context = TransactionContext(store);
        await PlanRuntimeHarness.RunAsync(Dag(Chain("RedirectAfter", a, c)), context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.IsTrue(a.Compensations.Count > 0, "a committed node in the reset subtree is compensated");
        Assert.AreEqual(transactionIds[0], a.Compensations[0].Record.TransactionId,
            "the compensator sees the committed transaction id");
        Assert.AreEqual(0, resource.RollbackCount, "2PC does not roll back a committed decision; only the compensator may");
    }

    [TestMethod]
    public async Task Transaction_RunFailure_CompensatorSeesTransactionId()
    {
        var log = new List<string>();
        var resource = new EnlistableProbeResource("r", log);
        var transactionIds = new List<string>();

        var a = new CompensableNode("a");
        a.Handler = (_, _) =>
        {
            WorkflowTransaction.Enlist(resource);
            transactionIds.Add(WorkflowTransaction.Current!.TransactionId);
            return "A";
        };

        var c = new ProbeNode("c") { Handler = (_, _) => throw new InvalidOperationException("fail with no redirect") };

        var store = new InMemoryTransactionStore();
        var context = TransactionContext(store);
        await PlanRuntimeHarness.RunAsync(Dag(Chain("RunFailure", a, c)), context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.IsTrue(a.Compensations.Count > 0);
        Assert.AreEqual(transactionIds[0], a.Compensations[0].Record.TransactionId);
    }

    // ── 未启用事务 / 分支门面 ─────────────────────────────────────────────

    [TestMethod]
    public async Task Transaction_NoStore_NoAmbientScope()
    {
        var ambientWasNull = false;
        var enlisted = true;
        var node = new ProbeNode("a");
        node.Handler = (_, _) =>
        {
            ambientWasNull = WorkflowTransaction.Current is null;
            enlisted = WorkflowTransaction.TryEnlist(new EnlistableProbeResource("r"));
            return "A";
        };

        var context = new RuntimeContext { Seed = "S" };
        await PlanRuntimeHarness.RunAsync(Dag(Single(node)), context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.IsTrue(ambientWasNull, "no store means no ambient transaction");
        Assert.IsFalse(enlisted, "TryEnlist reports that no transaction is active");
    }

    [TestMethod]
    public void Transaction_BranchContext_ForwardsHost_WithBranchLocalCurrentId()
    {
        var session = new RuntimeContext
        {
            Transactions = new TransactionCoordinator(new InMemoryTransactionStore(), Options()),
            TransactionsEnabled = true,
        };

        var branch = new BranchRuntimeContext(session);
        ITransactionHost host = branch;

        Assert.AreSame(session.Transactions, host.Transactions);
        Assert.IsTrue(host.TransactionsEnabled);

        host.CurrentTransactionId = "tx-branch";
        Assert.AreEqual("tx-branch", host.CurrentTransactionId);
        Assert.IsNull(session.CurrentTransactionId, "the current transaction id is branch-local");
    }
}
