using System.Collections.Generic;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// A compiled execution plan: the immutable topology and metadata an executor drives.
/// </summary>
/// <remarks>
/// <para>
/// A <see cref="CompiledGraph"/> is not an <see cref="IExecutionPlan"/>. It exposes a plan through its own members
/// and can be adapted by an executor, which keeps the view-model and serialization surface small and lets a host
/// supply its own implementation.
/// </para>
/// <para>
/// <see cref="Nodes"/> is in canonical drive order and is stable for the lifetime of the plan. Runtime-only data
/// such as edge buffers and activation tables is not part of this contract.
/// </para>
/// </remarks>
public interface IExecutionPlan
{
    /// <summary>The execution strategy this plan was compiled for.</summary>
    GraphMode Mode { get; }

    /// <summary>The graph features the executor may encounter.</summary>
    GraphCapabilities Capabilities { get; }

    /// <summary>The nodes in canonical drive order.</summary>
    IReadOnlyList<INodeComponent> Nodes { get; }

    /// <summary>The directed edges between nodes.</summary>
    IReadOnlyList<PlanEdge> Edges { get; }

    /// <summary>The loop regions, empty for an acyclic plan.</summary>
    IReadOnlyList<LoopRegion> Loops { get; }

    /// <summary>Diagnostics produced while the plan was built; may be empty.</summary>
    IReadOnlyList<PlanDiagnostic> Diagnostics { get; }

    /// <summary>Reads the plan entry for <paramref name="node"/>.</summary>
    /// <param name="node">A node of this plan.</param>
    /// <param name="plan">The node's plan, when present.</param>
    /// <returns><see langword="true"/> when the node has a plan entry.</returns>
    bool TryGetNodePlan(INodeComponent node, out NodePlan? plan);
}
