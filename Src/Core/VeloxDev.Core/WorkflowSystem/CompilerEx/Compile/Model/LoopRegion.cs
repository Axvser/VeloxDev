using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// One strongly connected component driven as a loop.
/// </summary>
/// <remarks>
/// <see cref="Body"/> is in deterministic order and includes the header. <see cref="BackEdges"/> are the edges
/// that close the region; they issue the next iteration's tokens.
/// </remarks>
public sealed class LoopRegion
{
    /// <summary>Creates an empty region for the archive reader.</summary>
    public LoopRegion()
    {
        Body = [];
        BackEdges = [];
    }

    /// <summary>Creates a loop region.</summary>
    /// <param name="id">The region id, unique within the plan.</param>
    /// <param name="header">The node that owns the loop decision.</param>
    /// <param name="body">The region members in deterministic order.</param>
    /// <param name="backEdges">The feedback edges.</param>
    /// <param name="maxIterations">The iteration cap.</param>
    /// <param name="policy">The termination behavior.</param>
    public LoopRegion(
        int id,
        INodeComponent header,
        IReadOnlyList<INodeComponent> body,
        IReadOnlyList<PlanEdge> backEdges,
        int maxIterations = 1000,
        LoopPolicyKind policy = LoopPolicyKind.While)
    {
        Id = id;
        Header = header;
        Body = body;
        BackEdges = backEdges;
        MaxIterations = maxIterations;
        Policy = policy;
    }

    /// <summary>The region id, unique within the plan.</summary>
    public int Id { get; set; }

    /// <summary>The node that owns the loop decision.</summary>
    public INodeComponent Header { get; set; } = null!;

    /// <summary>The region members in deterministic order, including the header.</summary>
    public IReadOnlyList<INodeComponent> Body { get; set; }

    /// <summary>The feedback edges that close the region.</summary>
    public IReadOnlyList<PlanEdge> BackEdges { get; set; }

    /// <summary>The iteration cap.</summary>
    public int MaxIterations { get; set; } = 1000;

    /// <summary>The termination behavior.</summary>
    public LoopPolicyKind Policy { get; set; } = LoopPolicyKind.While;
}
