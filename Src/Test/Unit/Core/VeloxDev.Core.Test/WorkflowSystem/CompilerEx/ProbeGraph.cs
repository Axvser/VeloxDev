using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx;

/// <summary>Shared helpers for the CompilerEx contract tests: wiring / compile / run / graph inspection.</summary>
internal static class ProbeGraph
{
    /// <summary>Connects from's output slot to to's input slot (maintains only the Targets/Sources/Parent the compiler consumes).</summary>
    public static void Wire(ProbeNodeBase from, ProbeNodeBase to)
    {
        from.Output.Targets.Add(to.Input);
        to.Input.Sources.Add(from.Output);
    }

    /// <summary>Compiles the reachable sub-graph rooted at start through the one plan compiler.</summary>
    public static CompiledGraph Compile(ProbeNodeBase start)
        => ((IPlanCompiler)new CompilerViewModel()).CompileAsync(
            new CompilePlanRequest(start, CompileRole.Root, new WorkflowCompileOptions()))
            .GetAwaiter()
            .GetResult();

    /// <summary>Drives a compiled graph with the runtime engine and returns the session (for Status/Attempt/logs asserts). Optionally tracks a target node.</summary>
    public static async Task<RuntimeContext> RunAsync(
        CompiledGraph graph, object? seed = null, CancellationToken ct = default, ProbeNodeBase? target = null)
    {
        var context = new RuntimeContext { Seed = seed, Target = target };
        await new RuntimeEngine().RunAsync(graph, context, ct);
        return context;
    }
}
