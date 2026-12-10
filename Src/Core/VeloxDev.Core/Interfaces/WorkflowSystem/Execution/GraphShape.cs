namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The structural shape an analyzer detected, independent of the requested <see cref="GraphMode"/>.
/// </summary>
/// <remarks>
/// Detection can be finer than execution: a graph may be detected as <see cref="Chain"/> but compiled in
/// <see cref="GraphMode.SeriesParallel"/> when the caller requested that mode. Hosts use this value for diagnostics
/// and tooling; the executor dispatches on <see cref="GraphMode"/>.
/// </remarks>
public enum GraphShape
{
    /// <summary>The shape was not analyzed.</summary>
    Unknown = 0,

    /// <summary>A single linear chain.</summary>
    Chain = 1,

    /// <summary>A fork point whose branches join again.</summary>
    ForkJoin = 2,

    /// <summary>A graph that reduces to series-parallel composition.</summary>
    SeriesParallel = 3,

    /// <summary>A directed acyclic graph with general fan-out / fan-in.</summary>
    Dag = 4,

    /// <summary>A graph containing at least one strongly connected component.</summary>
    Cyclic = 5,
}
