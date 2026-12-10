using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The graph features a compiled graph and its plan may use.
/// </summary>
/// <remarks>
/// The flags describe what an executor may encounter, not what the graph happens to contain. A <see cref="GraphMode.Pnfj"/>
/// graph advertises <see cref="ForkJoin"/>, <see cref="Checkpoint"/>, <see cref="Redirect"/> and
/// <see cref="ParallelBranches"/>; a general plan adds the flags its mode supports.
/// </remarks>
[Flags]
public enum GraphCapabilities
{
    /// <summary>No optional capability.</summary>
    None = 0,

    /// <summary>Fork / join fan-out and fan-in.</summary>
    ForkJoin = 1 << 0,

    /// <summary>Edges whose presence is decided by a condition or route key.</summary>
    ConditionalEdges = 1 << 1,

    /// <summary>More than one graph entry.</summary>
    MultiEntry = 1 << 2,

    /// <summary>Join nodes resolve a <see cref="JoinPolicyKind"/>.</summary>
    JoinPolicies = 1 << 3,

    /// <summary>Strongly connected components are executed as loop regions.</summary>
    LoopRegions = 1 << 4,

    /// <summary>Runtime state is carried by <see cref="WorkflowToken"/> values.</summary>
    Tokens = 1 << 5,

    /// <summary>The run can be checkpointed and resumed.</summary>
    Checkpoint = 1 << 6,

    /// <summary>The run can redirect to an upstream node.</summary>
    Redirect = 1 << 7,

    /// <summary>Independent branches may run concurrently.</summary>
    ParallelBranches = 1 << 8,
}
