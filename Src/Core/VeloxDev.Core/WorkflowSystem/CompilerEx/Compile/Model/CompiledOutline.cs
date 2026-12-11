using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>
/// Flattens a compiled graph into a list anyone can bind.
/// <para>
/// A compiled graph is one general plan, so the flat view is one row: the plan's mode, node/edge/loop counts and
/// nodes in canonical order. It exists for the other shape a list view wants — a flat, virtualizable list that shows
/// the whole structure at once (a graph is frozen after compilation, so nothing has to keep the view in step).
/// </para>
/// </summary>
public static class CompiledOutline
{
    /// <summary>Describes <paramref name="graph"/>'s plan as one row.</summary>
    /// <param name="graph">The compiled graph to describe.</param>
    /// <returns>The row, or an empty list when the graph carries no plan.</returns>
    public static IReadOnlyList<CompiledOutlineRow> Of(CompiledGraph graph)
    {
        if (graph?.Plan is not { } plan) return [];

        return [new CompiledOutlineRow(0, "Plan", Describe(plan), plan.Nodes)];
    }

    private static string Describe(GraphPlan plan)
        => $"{plan.Mode} · {plan.Nodes.Count} nodes · {plan.Edges.Count} edges · {plan.Loops.Count} loops";
}
