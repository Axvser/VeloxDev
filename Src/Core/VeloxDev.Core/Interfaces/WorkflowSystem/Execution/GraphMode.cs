namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The execution strategy a compiled graph was produced for.
/// </summary>
/// <remarks>
/// <see cref="Pnfj"/> is the legacy structured path and keeps the value <c>0</c>, so documents written before the
/// mode existed deserialize as the path they were compiled with. The other modes are general-graph plans produced
/// by an <see cref="IPlanCompiler"/> and consumed by an <see cref="IPlanExecutor"/>.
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
