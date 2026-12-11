using System.Collections.Generic;
using System.Collections.ObjectModel;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// One loop region of an <see cref="EngineGraph"/>: its header, body, back edges, child regions and per-entry
/// iteration state.
/// </summary>
/// <remarks>
/// <see cref="Id"/> is the source <c>LoopRegion.Id</c>; <see cref="Body"/> includes the header and every descendant
/// region's members, so membership is a plain id check on the engine side.
/// </remarks>
public sealed class EngineLoopRegion
{
    private readonly ReadOnlyCollection<int> _body;
    private readonly ReadOnlyCollection<int> _backEdges;
    private readonly ReadOnlyCollection<int> _childRegions;
    private readonly ReadOnlyCollection<EngineLoopEntry> _entries;

    internal EngineLoopRegion(
        int id,
        int headerNodeId,
        int parentId,
        int depth,
        LoopRegionKind kind,
        int[] body,
        int[] backEdges,
        int[] childRegions,
        EngineLoopEntry[] entries,
        int maxIterations,
        LoopPolicyKind policy)
    {
        Id = id;
        HeaderNodeId = headerNodeId;
        ParentId = parentId;
        Depth = depth;
        Kind = kind;
        _body = new ReadOnlyCollection<int>(body);
        _backEdges = new ReadOnlyCollection<int>(backEdges);
        _childRegions = new ReadOnlyCollection<int>(childRegions);
        _entries = new ReadOnlyCollection<EngineLoopEntry>(entries);
        MaxIterations = maxIterations;
        Policy = policy;
    }

    /// <summary>The region id, equal to the source <c>LoopRegion.Id</c>.</summary>
    public int Id { get; }

    /// <summary>The engine node id of the region header, or <c>-1</c> when the header is not in the plan.</summary>
    public int HeaderNodeId { get; }

    /// <summary>The enclosing region id, or <c>-1</c> for a top-level region.</summary>
    public int ParentId { get; }

    /// <summary>The nesting depth; <c>0</c> for a top-level region.</summary>
    public int Depth { get; }

    /// <summary>How the region decomposes into iterations.</summary>
    public LoopRegionKind Kind { get; }

    /// <summary>The engine node ids in the region body, header included, in deterministic order.</summary>
    public IReadOnlyList<int> Body => _body;

    /// <summary>The feedback engine edge ids that close this region.</summary>
    public IReadOnlyList<int> BackEdges => _backEdges;

    /// <summary>The direct child region ids, in plan order.</summary>
    public IReadOnlyList<int> ChildRegions => _childRegions;

    /// <summary>The entries of a multi-entry or cyclic-cluster region; empty for a natural region.</summary>
    public IReadOnlyList<EngineLoopEntry> Entries => _entries;

    /// <summary>The iteration cap.</summary>
    public int MaxIterations { get; }

    /// <summary>The termination behavior.</summary>
    public LoopPolicyKind Policy { get; }
}
