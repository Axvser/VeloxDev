using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// One entry of a multi-entry or cyclic-cluster <see cref="EngineLoopRegion"/>: its own header, body, back edges and
/// iteration budget.
/// </summary>
public sealed class EngineLoopEntry
{
    private readonly ReadOnlyCollection<int> _body;
    private readonly ReadOnlyCollection<int> _backEdges;
    private readonly ReadOnlyCollection<int> _parentEntryIds;

    internal EngineLoopEntry(
        int id,
        int headerNodeId,
        int[] body,
        int[] backEdges,
        int[] parentEntryIds,
        int maxIterations,
        LoopPolicyKind policy)
    {
        Id = id;
        HeaderNodeId = headerNodeId;
        _body = new ReadOnlyCollection<int>(body);
        _backEdges = new ReadOnlyCollection<int>(backEdges);
        _parentEntryIds = new ReadOnlyCollection<int>(parentEntryIds);
        MaxIterations = maxIterations;
        Policy = policy;
    }

    /// <summary>The entry id, equal to the source <c>LoopEntry.Id</c>.</summary>
    public int Id { get; }

    /// <summary>The engine node id of the header whose back edge advances this entry.</summary>
    public int HeaderNodeId { get; }

    /// <summary>The nodes this entry resets when it advances.</summary>
    public IReadOnlyList<int> Body => _body;

    /// <summary>The feedback engine edge ids that close this entry.</summary>
    public IReadOnlyList<int> BackEdges => _backEdges;

    /// <summary>The entries whose body strictly contains this entry's body.</summary>
    public IReadOnlyList<int> ParentEntryIds => _parentEntryIds;

    /// <summary>The iteration cap for this entry.</summary>
    public int MaxIterations { get; }

    /// <summary>The termination behavior for this entry.</summary>
    public LoopPolicyKind Policy { get; }
}
