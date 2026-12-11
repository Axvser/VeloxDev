using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Industrial.CrashHost;

/// <summary>
/// Runs a deterministic chain with a file checkpoint and blocks after a chosen node, so the parent can kill the
/// process and resume from the last durable checkpoint.
/// </summary>
public static class Program
{
    /// <summary>Entry point.</summary>
    /// <param name="args"><c>--checkpoint path --ready path [--nodes 200]</c>.</param>
    public static async Task Main(string[] args)
    {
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

    private static string? Argument(string[] args, string name)
    {
        for (var index = 0; index + 1 < args.Length; index++)
        {
            if (string.Equals(args[index], name, StringComparison.Ordinal)) return args[index + 1];
        }

        return null;
    }

    private static CompiledGraph Compile(ProbeNode start)
    {
        var graphs = ((IPlanCompiler)new CompilerViewModel()).CompileAsync(
            new CompilePlanRequest(start, CompileRole.Root, new WorkflowCompileOptions())).GetAwaiter().GetResult();
        if (graphs.Count == 0) throw new InvalidOperationException("the chain did not compile");
        return graphs[0];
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
            nodes[index].Output.Targets.Add(nodes[index + 1].Input);
            nodes[index + 1].Input.Sources.Add(nodes[index].Output);
        }

        return (nodes[0], nodes);
    }
}
