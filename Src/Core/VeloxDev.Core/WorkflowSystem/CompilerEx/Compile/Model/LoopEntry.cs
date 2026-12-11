using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// One entry of a <see cref="LoopRegionKind.MultiEntry"/> or <see cref="LoopRegionKind.CyclicCluster"/> region.
/// </summary>
/// <remarks>
/// <para>
/// Each entry owns an iteration counter: <see cref="Body"/> is reset and re-driven only when one of its own
/// <see cref="BackEdges"/> fires. Bodies may overlap another entry's body; the overlap re-drives the shared nodes
/// when either entry advances.
/// </para>
/// <para>
/// <see cref="ParentEntryIds"/> names the entries whose body strictly contains this entry's body, so a nested entry
/// can be recognized without relying on discovery order.
/// </para>
/// </remarks>
public sealed class LoopEntry
{
    /// <summary>Creates an empty entry for the archive reader.</summary>
    public LoopEntry()
    {
        Body = [];
        BackEdges = [];
        ParentEntryIds = [];
    }

    /// <summary>Creates a loop entry.</summary>
    /// <param name="id">The entry id, unique within the plan.</param>
    /// <param name="header">The node whose back edge advances this entry.</param>
    /// <param name="body">The nodes this entry resets when it advances.</param>
    /// <param name="backEdges">The feedback edges that close this entry.</param>
    /// <param name="maxIterations">The iteration cap for this entry.</param>
    /// <param name="policy">The termination behavior for this entry.</param>
    /// <param name="parentEntryIds">The entries whose body strictly contains this entry's body.</param>
    public LoopEntry(
        int id,
        INodeComponent header,
        IReadOnlyList<INodeComponent> body,
        IReadOnlyList<PlanEdge> backEdges,
        int maxIterations = 1000,
        LoopPolicyKind policy = LoopPolicyKind.While,
        IReadOnlyList<int>? parentEntryIds = null)
    {
        Id = id;
        Header = header;
        Body = body;
        BackEdges = backEdges;
        MaxIterations = maxIterations;
        Policy = policy;
        ParentEntryIds = parentEntryIds ?? [];
    }

    /// <summary>The entry id, unique within the plan.</summary>
    public int Id { get; set; }

    /// <summary>The node whose back edge advances this entry.</summary>
    public INodeComponent Header { get; set; } = null!;

    /// <summary>The nodes this entry resets when it advances; may overlap another entry's body.</summary>
    public IReadOnlyList<INodeComponent> Body { get; set; }

    /// <summary>The feedback edges that close this entry and advance its iteration.</summary>
    public IReadOnlyList<PlanEdge> BackEdges { get; set; }

    /// <summary>The iteration cap for this entry.</summary>
    public int MaxIterations { get; set; } = 1000;

    /// <summary>The termination behavior for this entry.</summary>
    public LoopPolicyKind Policy { get; set; } = LoopPolicyKind.While;

    /// <summary>The entries whose body strictly contains this entry's body, when nested.</summary>
    public IReadOnlyList<int> ParentEntryIds { get; set; }
}
