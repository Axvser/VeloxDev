using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>Compile / run helpers shared by the general-graph runtime tests.</summary>
internal static class PlanRuntimeHarness
{
    public static CompiledGraph Compile(GraphSpec spec, CompilePlanOptions options)
        => ((IPlanCompiler)new CompilerViewModel()).CompileAsync(
            new CompilePlanRequest(spec.Start, CompileRole.Root, options)).GetAwaiter().GetResult();

    public static CompiledGraph Compile(GraphSpec spec, GraphMode mode)
        => Compile(spec, new CompilePlanOptions { RequestedMode = mode });

    public static GraphPlan PlanOf(CompiledGraph graph)
    {
        var segment = graph.Entries.OfType<PlanSegment>().FirstOrDefault();
        Assert.IsNotNull(segment, "a general graph carries a PlanSegment");
        Assert.IsNotNull(segment!.Plan, "the PlanSegment carries a plan");
        return segment.Plan!;
    }

    public static NodePlan NodePlanOf(CompiledGraph graph, INodeComponent node)
    {
        Assert.IsTrue(graph.TryGetNodePlan(node, out var plan), "missing node plan for " + node);
        Assert.IsNotNull(plan);
        return plan!;
    }

    public static ProbeNodeBase Find(GraphSpec spec, string name)
        => spec.Nodes.Single(node => node.ToString() == name);

    public static async Task<RuntimeContext> RunAsync(
        CompiledGraph graph,
        object? seed = null,
        RuntimeContext? context = null,
        CancellationToken ct = default,
        ExecutionCheckpoint? resumeFrom = null)
    {
        context ??= new RuntimeContext();
        if (seed is not null) context.Seed = seed;
        await new RuntimeEngine().RunAsync(graph, context, ct, resumeFrom);
        return context;
    }

    public static INodeComponent? TargetOfEdge(GraphPlan plan, INodeComponent sender, INodeComponent receiver)
        => plan.Edges.FirstOrDefault(edge =>
            ReferenceEquals(edge.Sender, sender) && ReferenceEquals(edge.Receiver, receiver))?.Receiver;
}
