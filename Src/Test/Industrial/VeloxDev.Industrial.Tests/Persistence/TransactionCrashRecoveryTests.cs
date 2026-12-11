using System.Diagnostics;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Industrial.Tests.Support;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Industrial.Tests.Persistence;

/// <summary>
/// A real process is killed inside a two-phase commit, leaving a durable transaction record behind; a second
/// process recovers the record and finishes the run. No in-process simulation: the state that decides the
/// outcome is only the file the killed process wrote.
/// </summary>
[TestClass]
public sealed class TransactionCrashRecoveryTests
{
    private const string RunId = "txn-crash";

    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task KilledBeforeTheCommitDecision_RollsBack_AndRedrivesTheNode()
    {
        var outcome = await KillAndRestartAsync("prepare");
        try
        {
            Assert.AreEqual(TransactionState.Preparing, outcome.RecordBeforeRestart.State,
                "the write-ahead record is Preparing while the resource prepares");
            Assert.AreEqual(RunOutcome.Completed, outcome.Context.Outcome);
            Assert.AreEqual(1, outcome.Resource.Rollbacks, "recovery rolls the undecided attempt back");
            Assert.AreEqual(1, outcome.Resource.Commits, "then the redriven node commits a fresh attempt");
            Assert.AreEqual(1, outcome.FirstNode.Calls.Count, "a record before the decision is redriven");
            Assert.AreEqual(1, outcome.SecondNode.Calls.Count);

            var records = await outcome.Store.LoadOpenAsync(RunId, CancellationToken.None);
            var files = string.Join(", ", Directory.GetFiles(outcome.StoreRoot, "*", SearchOption.AllDirectories));
            Assert.IsTrue(records.Count >= 1, files);
            Assert.IsTrue(records.All(record => record.State == TransactionState.Committed),
                "every attempt that remained open ends committed");

            var checkpoint = await outcome.CheckpointStore.LoadAsync(CancellationToken.None);
            Assert.IsNotNull(checkpoint);
            Assert.AreEqual("row-0", outcome.SecondInput, "the redriven node's result reaches the downstream node");
            Assert.IsTrue(checkpoint.Outputs.ContainsKey("ProbeNode#0"));
            Assert.IsTrue(checkpoint.Outputs.ContainsKey("ProbeNode#1"));

            TestContext.WriteLine("killed during prepare; rolled back and redrove the node");
        }
        finally
        {
            Scratch.Delete(outcome.Directory);
        }
    }

    [TestMethod]
    public async Task KilledAfterTheCommitDecision_CommitsWithoutRedriving()
    {
        var outcome = await KillAndRestartAsync("commit");
        try
        {
            Assert.AreEqual(TransactionState.Committing, outcome.RecordBeforeRestart.State,
                "the durable decision is already written when the resource's commit blocks");
            Assert.IsTrue(outcome.RecordBeforeRestart.HasResult, "and it carries the node's result for replay");
            Assert.AreEqual(RunOutcome.Completed, outcome.Context.Outcome);
            Assert.AreEqual(1, outcome.Resource.Commits, "recovery finishes the recorded decision");
            Assert.AreEqual(0, outcome.Resource.Rollbacks, "a decided transaction is never rolled back");
            Assert.AreEqual(0, outcome.FirstNode.Calls.Count, "a committed-but-uncheckpointed node is not redriven");
            Assert.AreEqual(1, outcome.SecondNode.Calls.Count, "its result is republished to the downstream node");

            var records = await outcome.Store.LoadOpenAsync(RunId, CancellationToken.None);
            var files = string.Join(", ", Directory.GetFiles(outcome.StoreRoot, "*", SearchOption.AllDirectories));
            Assert.IsTrue(records.Count >= 1, files);
            Assert.IsTrue(records.All(record => record.State == TransactionState.Committed),
                "the recovered decision and the downstream attempt both remain committed");

            var checkpoint = await outcome.CheckpointStore.LoadAsync(CancellationToken.None);
            Assert.IsNotNull(checkpoint);
            Assert.AreEqual("row-0", outcome.SecondInput, "the committed result is republished to the downstream node");
            Assert.IsTrue(
                checkpoint.NodeExecutions.Any(entry =>
                    entry.NodeKey == "ProbeNode#0" && Equals(entry.Output, "row-0")),
                "the recovered commit is written back as the node's completed execution");
            Assert.IsTrue(checkpoint.Outputs.ContainsKey("ProbeNode#1"));

            TestContext.WriteLine("killed after the decision; recovery committed without redriving");
        }
        finally
        {
            Scratch.Delete(outcome.Directory);
        }
    }

    private static async Task<ScenarioOutcome> KillAndRestartAsync(string phase)
    {
        var directory = Scratch.Create();
        var storeRoot = Path.Combine(directory, "transactions");
        var checkpointPath = Path.Combine(directory, "run.json");
        var readyPath = Path.Combine(directory, "ready.txt");
        Process? process = null;

        try
        {
            process = StartCrashHost(storeRoot, checkpointPath, readyPath, phase);
            await WaitForReadyAsync(process, readyPath, phase);

            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

            var store = new FileTransactionStore(storeRoot);
            var before = await store.LoadOpenAsync(RunId, CancellationToken.None);
            Assert.HasCount(1, before, "the killed process leaves exactly one open transaction record");

            var resource = new ProbeResource("r");
            var (first, second, graph) = BuildChain(resource);
            object? seenBySecond = null;
            second.Handler = (ctx, _) =>
            {
                seenBySecond = ctx.Input.Value;
                return "row-1";
            };
            var checkpointStore = new FileCheckpointStore(checkpointPath);
            var context = new RuntimeContext
            {
                RunId = RunId,
                Seed = "S",
                MaxRetainedLogs = 0,
                CheckpointStore = checkpointStore,
                Transactions = new TransactionCoordinator(
                    store,
                    new TransactionOptions { Enabled = true, CallTimeout = TimeSpan.FromMinutes(5) },
                    new ProbeResolver(resource)),
                TransactionsEnabled = true,
            };

            await new RuntimeEngine().RunAsync(graph, context, CancellationToken.None);
            return new ScenarioOutcome(
                before[0], context, resource, first, second, seenBySecond, store, checkpointStore, storeRoot, directory);
        }
        finally
        {
            if (process is { HasExited: false }) process.Kill(entireProcessTree: true);
            process?.Dispose();
        }
    }

    private static Process StartCrashHost(string storeRoot, string checkpoint, string ready, string phase)
    {
        var dll = typeof(VeloxDev.Industrial.CrashHost.Program).Assembly.Location;
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(dll);
        start.ArgumentList.Add("--mode");
        start.ArgumentList.Add("transaction");
        start.ArgumentList.Add("--store");
        start.ArgumentList.Add(storeRoot);
        start.ArgumentList.Add("--checkpoint");
        start.ArgumentList.Add(checkpoint);
        start.ArgumentList.Add("--ready");
        start.ArgumentList.Add(ready);
        start.ArgumentList.Add("--run-id");
        start.ArgumentList.Add(RunId);
        start.ArgumentList.Add("--phase");
        start.ArgumentList.Add(phase);

        return Process.Start(start) ?? throw new InvalidOperationException("the transaction crash helper did not start");
    }

    private static async Task WaitForReadyAsync(Process process, string readyPath, string phase)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!File.Exists(readyPath) && !process.HasExited && DateTime.UtcNow < deadline)
            await Task.Delay(50);

        if (!File.Exists(readyPath))
        {
            var error = process.HasExited ? await process.StandardError.ReadToEndAsync() : string.Empty;
            Assert.Fail($"the helper did not block during {phase} (exited={process.HasExited}); {error}");
        }
    }

    private static (ProbeNode First, ProbeNode Second, CompiledGraph Graph) BuildChain(ProbeResource resource)
    {
        var first = new ProbeNode("n0")
        {
            Handler = (_, _) =>
            {
                WorkflowTransaction.Enlist(resource);
                return "row-0";
            },
        };
        var second = new ProbeNode("n1") { Handler = (_, _) => "row-1" };
        ProbeGraph.Wire(first, second);
        return (first, second, ProbeGraph.Compile(first));
    }

    private sealed record ScenarioOutcome(
        TransactionRecord RecordBeforeRestart,
        RuntimeContext Context,
        ProbeResource Resource,
        ProbeNode FirstNode,
        ProbeNode SecondNode,
        object? SecondInput,
        FileTransactionStore Store,
        FileCheckpointStore CheckpointStore,
        string StoreRoot,
        string Directory);

    private sealed class ProbeResolver(ProbeResource resource) : ITransactionResourceResolver
    {
        public IEnlistableResource? Resolve(string resourceId)
            => string.Equals(resourceId, resource.ResourceId, StringComparison.Ordinal) ? resource : null;
    }

    private sealed class ProbeResource(string id) : IEnlistableResource
    {
        public string ResourceId { get; } = id;
        public int Commits { get; private set; }
        public int Rollbacks { get; private set; }

        public Task PrepareAsync(TransactionContext context, CancellationToken ct) => Task.CompletedTask;

        public Task CommitAsync(TransactionContext context, CancellationToken ct)
        {
            Commits++;
            return Task.CompletedTask;
        }

        public Task RollbackAsync(TransactionContext context, CancellationToken ct)
        {
            Rollbacks++;
            return Task.CompletedTask;
        }
    }
}
