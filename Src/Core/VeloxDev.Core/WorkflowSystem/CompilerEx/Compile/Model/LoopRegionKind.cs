namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// How a <see cref="LoopRegion"/> decomposes into iterations.
/// </summary>
public enum LoopRegionKind
{
    /// <summary>
    /// A natural loop forest: one header owns the region, and nested regions are separate <see cref="LoopRegion"/> values.
    /// </summary>
    Natural = 0,

    /// <summary>
    /// Several dominance headers whose natural loops share or fail to cover the component. Each entry keeps its own
    /// iteration counter over its own body; the region as a whole is one <see cref="LoopRegion"/>.
    /// </summary>
    MultiEntry = 1,

    /// <summary>
    /// No dominance back edge exists (an irreducible core such as two interchangeable entry nodes). Entries are
    /// synthesized from the external entries of the component and the region is driven as a dataflow fixed point.
    /// </summary>
    CyclicCluster = 2,
}
