namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The execution strategy a compiled graph was produced for.
/// </summary>
/// <remarks>
/// <see cref="Pnfj"/> keeps the value <c>0</c>, so documents written before the mode existed deserialize as the path
/// they were compiled with. An <see cref="IPlanCompiler"/> emits a general plan for every mode, PNFJ included; the
/// structured segment tree is the separate legacy compilation path.
/// </remarks>
public enum GraphMode
{
    /// <summary>The structured chain / branch / parallel fast path.</summary>
    Pnfj = 0,

    /// <summary>A graph that reduces to series-parallel composition.</summary>
    SeriesParallel = 1,

    /// <summary>A directed acyclic graph that is not series-parallel.</summary>
    Dag = 2,

    /// <summary>A graph with strongly connected components, driven by tokens and loop regions.</summary>
    Cyclic = 3,
}
