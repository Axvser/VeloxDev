using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// One strongly connected component driven as a loop.
/// </summary>
/// <remarks>
/// <see cref="Body"/> is in deterministic order, includes the header and every descendant region's members.
/// <see cref="BackEdges"/> are the edges that close this region only; they issue the next iteration's tokens.
/// <see cref="ParentId"/> and <see cref="Depth"/> describe the nesting forest without serializing child lists.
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
    /// <param name="parentId">The enclosing region id, or <c>-1</c> for a top-level region.</param>
    /// <param name="depth">The nesting depth; <c>0</c> for a top-level region.</param>
    /// <param name="isIrreducibleFallback">Whether the region is a flat fallback for an irreducible component.</param>
    public LoopRegion(
        int id,
        INodeComponent header,
        IReadOnlyList<INodeComponent> body,
        IReadOnlyList<PlanEdge> backEdges,
        int maxIterations = 1000,
        LoopPolicyKind policy = LoopPolicyKind.While,
        int parentId = -1,
        int depth = 0,
        bool isIrreducibleFallback = false)
    {
        Id = id;
        Header = header;
        Body = body;
        BackEdges = backEdges;
        MaxIterations = maxIterations;
        Policy = policy;
        ParentId = parentId;
        Depth = depth;
        IsIrreducibleFallback = isIrreducibleFallback;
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

    /// <summary>The enclosing region id, or <c>-1</c> for a top-level region.</summary>
    public int ParentId { get; set; } = -1;

    /// <summary>The nesting depth; <c>0</c> for a top-level region.</summary>
    public int Depth { get; set; }

    /// <summary>Whether the region is a flat fallback for a component whose loops do not nest.</summary>
    public bool IsIrreducibleFallback { get; set; }
}
