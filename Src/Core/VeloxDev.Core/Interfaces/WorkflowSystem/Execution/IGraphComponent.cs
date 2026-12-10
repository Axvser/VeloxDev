using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// A strongly connected component of a compiled graph's topology, as reported by <see cref="IGraphAnalyzer"/>.
/// </summary>
/// <remarks>
/// A component with more than one node, or a single node with a self-loop, is cyclic; every other component is an
/// acyclic node. Implementations are read-only: the analyzer owns the lists.
/// </remarks>
public interface IGraphComponent
{
    /// <summary>The component index within the analysis, consistent across one analysis.</summary>
    int Id { get; }

    /// <summary>The component's nodes in the topology's discovery order.</summary>
    IReadOnlyList<INodeComponent> Nodes { get; }

    /// <summary>Whether this component closes at least one cycle.</summary>
    bool IsCyclic { get; }
}
