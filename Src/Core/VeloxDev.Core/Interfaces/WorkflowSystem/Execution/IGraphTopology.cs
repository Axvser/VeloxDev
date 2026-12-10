using System.Collections.Generic;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// A read-only snapshot of a compiled graph's topology: nodes, edges, entries, sinks and adjacency.
/// </summary>
/// <remarks>
/// <para>
/// The topology is the input of an <see cref="IGraphAnalyzer"/>. Ordering is fixed when the topology is built —
/// nodes and edges in discovery order — so two analyses of the same graph report the same order. Implementations
/// must not expose mutable collections; a host may read the view from another thread after the analysis.
/// </para>
/// <para>
/// A host that implements <see cref="IGraphAnalyzer"/> can also implement this contract for the topology it wants
/// to analyze; <see cref="GraphTopologyBuilder"/> is the Core-side producer of the default view.
/// </para>
/// </remarks>
public interface IGraphTopology
{
    /// <summary>All nodes in discovery order.</summary>
    IReadOnlyList<INodeComponent> Nodes { get; }

    /// <summary>All directed edges in discovery order.</summary>
    IReadOnlyList<TopologyEdge> Edges { get; }

    /// <summary>The nodes with no incoming edge, in discovery order.</summary>
    IReadOnlyList<INodeComponent> Entries { get; }

    /// <summary>The nodes with no outgoing edge, in discovery order.</summary>
    IReadOnlyList<INodeComponent> Sinks { get; }

    /// <summary>The incoming node adjacency, keyed by node reference identity.</summary>
    IReadOnlyDictionary<INodeComponent, IReadOnlyList<INodeComponent>> Predecessors { get; }

    /// <summary>The outgoing node adjacency, keyed by node reference identity.</summary>
    IReadOnlyDictionary<INodeComponent, IReadOnlyList<INodeComponent>> Successors { get; }

    /// <summary>The incoming edges, keyed by node reference identity.</summary>
    IReadOnlyDictionary<INodeComponent, IReadOnlyList<TopologyEdge>> IncomingEdges { get; }

    /// <summary>The outgoing edges, keyed by node reference identity.</summary>
    IReadOnlyDictionary<INodeComponent, IReadOnlyList<TopologyEdge>> OutgoingEdges { get; }

    /// <summary>Returns <paramref name="node"/>'s discovery index, or <c>-1</c> when it is not in this topology.</summary>
    /// <param name="node">The node to locate.</param>
    /// <returns>The zero-based discovery index, or <c>-1</c>.</returns>
    int IndexOf(INodeComponent node);

    /// <summary>Returns the number of edges entering <paramref name="node"/>.</summary>
    /// <param name="node">A node of this topology.</param>
    /// <returns>The in-degree; <c>0</c> for an unknown node.</returns>
    int InDegree(INodeComponent node);

    /// <summary>Returns the number of edges leaving <paramref name="node"/>.</summary>
    /// <param name="node">A node of this topology.</param>
    /// <returns>The out-degree; <c>0</c> for an unknown node.</returns>
    int OutDegree(INodeComponent node);
}
