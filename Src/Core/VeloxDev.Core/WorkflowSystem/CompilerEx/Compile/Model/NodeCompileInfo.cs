using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The compile identity the compiler assigns to one node: its global order and the upstream sources a join point
/// aggregates.
/// </summary>
/// <remarks>
/// The compiler owns this record. It is stored in the graph's binding table
/// (<see cref="CompiledGraph.TryGetCompileInfo"/>), never on the node; a node receives a
/// <see cref="CompileContext"/> copy through the <see cref="PipelineObservationKind.NodeCompiled"/> observation only.
/// </remarks>
public sealed class NodeCompileInfo
{
    internal NodeCompileInfo(int order, IReadOnlyList<INodeComponent>? inputNodes)
    {
        Order = order;
        InputNodes = inputNodes;
    }

    /// <summary>
    /// Creates a compile identity for an external plan compiler.
    /// </summary>
    /// <param name="order">The global drive order.</param>
    /// <param name="inputNodes">The upstream sources a join aggregates, or <see langword="null"/>.</param>
    /// <returns>The compile identity.</returns>
    public static NodeCompileInfo Create(
        int order,
        IReadOnlyList<INodeComponent>? inputNodes = null)
        => new(order, inputNodes);

    /// <summary>Global execution order.</summary>
    public int Order { get; }

    /// <summary>
    /// The upstream sources a join point aggregates into a <see cref="NodeInput"/>; <see langword="null"/> on
    /// single-input nodes.
    /// </summary>
    public IReadOnlyList<INodeComponent>? InputNodes { get; }
}
