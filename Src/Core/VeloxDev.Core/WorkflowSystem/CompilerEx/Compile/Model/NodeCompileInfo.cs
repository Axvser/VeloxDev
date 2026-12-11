using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The compile identity the compiler assigns to one node: its global order, in-chain index, entry offset, and the
/// upstream sources a join point aggregates.
/// </summary>
/// <remarks>
/// The compiler owns this record. It is stored in the graph's binding table
/// (<see cref="CompiledGraph.TryGetCompileInfo"/>), never on the node; a node receives a
/// <see cref="CompileContext"/> copy through the <see cref="PipelineObservationKind.NodeCompiled"/> observation only.
/// </remarks>
public sealed class NodeCompileInfo
{
    internal NodeCompileInfo(
        int order, int chainIndex, int offset, IReadOnlyList<INodeComponent>? inputNodes)
    {
        Order = order;
        ChainIndex = chainIndex;
        Offset = offset;
        InputNodes = inputNodes;
    }

    /// <summary>
    /// Creates a compile identity for an external plan compiler.
    /// </summary>
    /// <remarks>
    /// The default values match what the general compiler writes: no chain index, no entry offset, and join inputs
    /// only when the node aggregates more than one source.
    /// </remarks>
    /// <param name="order">The global drive order.</param>
    /// <param name="chainIndex">The in-chain index, or <c>-1</c> when the node is not on a structured chain.</param>
    /// <param name="offset">The entry offset of the containing sub-graph.</param>
    /// <param name="inputNodes">The upstream sources a join aggregates, or <see langword="null"/>.</param>
    /// <returns>The compile identity.</returns>
    public static NodeCompileInfo Create(
        int order,
        int chainIndex = -1,
        int offset = 0,
        IReadOnlyList<INodeComponent>? inputNodes = null)
        => new(order, chainIndex, offset, inputNodes);

    /// <summary>Global execution order; <c>-1</c> is the absolute stop state.</summary>
    public int Order { get; }

    /// <summary>Index within the linear segment.</summary>
    public int ChainIndex { get; }

    /// <summary>Entry offset of the sub-graph this node belongs to.</summary>
    public int Offset { get; }

    /// <summary>
    /// The upstream sources a join point aggregates into a <see cref="NodeInput"/>; <see langword="null"/> on chained
    /// and single-input nodes.
    /// </summary>
    public IReadOnlyList<INodeComponent>? InputNodes { get; }
}
