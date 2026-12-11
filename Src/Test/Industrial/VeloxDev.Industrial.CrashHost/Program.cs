using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Industrial.CrashHost;

/// <summary>
/// Runs a deterministic chain with a file checkpoint and blocks after a chosen node, so the parent can kill the
/// process and resume from the last durable checkpoint. In transaction mode it blocks a two-phase commit instead,
/// so the parent can kill a run with an undecided or decided-but-uncommitted transaction record on disk.
/// </summary>
public static class Program
{
    /// <summary>Entry point.</summary>
    /// <param name="args">
    /// <c>--checkpoint path --ready path [--nodes 200]</c>, or
    /// <c>--mode transaction --store path --checkpoint path --ready path --run-id id --phase prepare|commit</c>.
    /// </param>
    public static async Task Main(string[] args)
    {
        var mode = Argument(args, "--mode") ?? "checkpoint";
        if (string.Equals(mode, "transaction", StringComparison.OrdinalIgnoreCase))
        {
            await RunTransactionAsync(args);
            return;
        }

        var checkpoint = Argument(args, "--checkpoint") ?? throw new ArgumentException("--checkpoint is required");
        var ready = Argument(args, "--ready") ?? throw new ArgumentException("--ready is required");
        var count = int.TryParse(Argument(args, "--nodes"), out var parsed) ? parsed : 200;
        var blockAt = Math.Min(51, count - 1);

        var (start, nodes) = BuildChain(count);
        nodes[blockAt].Handler = (_, _) =>
        {
            File.WriteAllText(ready, "ready");
            Thread.Sleep(Timeout.Infinite);
            return "ok";
        };

        var context = new RuntimeContext
        {
            MaxRetainedLogs = 0,
            CheckpointStore = new FileCheckpointStore(checkpoint),
        };

        await new RuntimeEngine().RunAsync(Compile(start), context, CancellationToken.None);
    }

    private static async Task RunTransactionAsync(string[] args)
    {
        var storeRoot = Argument(args, "--store") ?? throw new ArgumentException("--store is required");
        var checkpoint = Argument(args, "--checkpoint") ?? throw new ArgumentException("--checkpoint is required");
        var ready = Argument(args, "--ready") ?? throw new ArgumentException("--ready is required");
        var runId = Argument(args, "--run-id") ?? "run";
        var phase = Argument(args, "--phase") ?? "prepare";

        var (start, nodes) = BuildChain(2);
        var resource = new BlockingResource("r", phase, ready);
        nodes[0].Handler = (_, _) =>
        {
            WorkflowTransaction.Enlist(resource);
            return "row-0";
        };

        var context = new RuntimeContext
        {
            RunId = runId,
            Seed = "S",
            MaxRetainedLogs = 0,
            CheckpointStore = new FileCheckpointStore(checkpoint),
            Transactions = new TransactionCoordinator(
                new FileTransactionStore(storeRoot),
                new TransactionOptions { Enabled = true, CallTimeout = TimeSpan.FromMinutes(5) }),
            TransactionsEnabled = true,
        };

        await new RuntimeEngine().RunAsync(Compile(start), context, CancellationToken.None);
    }

    private static string? Argument(string[] args, string name)
    {
        for (var index = 0; index + 1 < args.Length; index++)
        {
            if (string.Equals(args[index], name, StringComparison.Ordinal)) return args[index + 1];
        }

        return null;
    }

    private static CompiledGraph Compile(ProbeNode start)
        => ((IPlanCompiler)new CompilerViewModel()).CompileAsync(
            new CompilePlanRequest(start, CompileRole.Root, new WorkflowCompileOptions())).GetAwaiter().GetResult();

    private static (ProbeNode Start, List<ProbeNode> Nodes) BuildChain(int count)
    {
        var nodes = new List<ProbeNode>(count);
        for (var index = 0; index < count; index++)
        {
            nodes.Add(new ProbeNode($"n{index}") { Handler = (_, _) => "ok" });
        }

        for (var index = 0; index + 1 < count; index++)
        {
            nodes[index].Output.Targets.Add(nodes[index + 1].Input);
            nodes[index + 1].Input.Sources.Add(nodes[index].Output);
        }

        return (nodes[0], nodes);
    }

    // Blocks inside prepare or commit so the parent can kill the process at a chosen side of the decision.
    private sealed class BlockingResource(string id, string phase, string ready) : IEnlistableResource
    {
        public string ResourceId => id;

        public Task PrepareAsync(TransactionContext context, CancellationToken ct) => BlockIf("prepare", ct);

        public Task CommitAsync(TransactionContext context, CancellationToken ct) => BlockIf("commit", ct);

        public Task RollbackAsync(TransactionContext context, CancellationToken ct) => Task.CompletedTask;

        private async Task BlockIf(string target, CancellationToken ct)
        {
            if (!string.Equals(phase, target, StringComparison.OrdinalIgnoreCase)) return;
            File.WriteAllText(ready, "ready");
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        }
    }
}
