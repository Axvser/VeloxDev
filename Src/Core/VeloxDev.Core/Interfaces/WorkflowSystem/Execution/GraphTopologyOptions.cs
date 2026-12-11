using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>Tuning values for one <see cref="IGraphTopologyBuilder.BuildAsync(GraphTopologyRequest, System.Threading.CancellationToken)"/> call.</summary>
public sealed record GraphTopologyOptions
{
    /// <summary>
    /// Whether each <see cref="TopologyEdge"/> keeps the sender/receiver slot pair. The default is
    /// <see langword="true"/> because runtime edge validation reads those slots.
    /// </summary>
    public bool IncludeSlotPairs { get; init; } = true;

    /// <summary>The maximum number of nodes to discover; <c>0</c> means unlimited.</summary>
    public int MaxNodes { get; init; }

    /// <summary>
    /// When <see langword="true"/>, a start that is absent from <see cref="GraphTopologyRequest.RestrictTo"/> fails the
    /// build instead of producing an empty topology. The default is <see langword="false"/>: a lone node is a one-node
    /// topology.
    /// </summary>
    public bool ThrowOnUnreachableStart { get; init; }
}
