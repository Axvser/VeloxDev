using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The plan metadata for one node: drive order, join policy, activation mask, SCC and loop placement.
/// </summary>
/// <remarks>
/// This is the richer, parallel table to <see cref="NodeCompileInfo"/>. The legacy compile identity stays in
/// <see cref="CompiledGraph.CompileBindings"/> so every existing reader keeps working in every mode.
/// </remarks>
public sealed class NodePlan
{
    /// <summary>Creates an empty plan entry for the archive reader.</summary>
    public NodePlan()
    {
    }

    /// <summary>Creates a node plan.</summary>
    /// <param name="node">The node this plan describes.</param>
    /// <param name="order">The global drive order.</param>
    /// <param name="inputNodes">The upstream sources a join aggregates.</param>
    /// <param name="incoming">The incoming edges.</param>
    /// <param name="outgoing">The outgoing edges.</param>
    /// <param name="joinPolicy">The join behavior.</param>
    /// <param name="activation">The incoming-edge activation mask.</param>
    /// <param name="sccId">The strongly connected component id, or <c>-1</c> when acyclic.</param>
    /// <param name="isLoopHeader">Whether the node is a loop region header.</param>
    /// <param name="loopDepth">The number of enclosing loop regions.</param>
    /// <param name="isSink">Whether the node has no outgoing edges.</param>
    /// <param name="loopPath">The enclosing region ids, outermost to innermost.</param>
    /// <param name="innermostLoopRegionId">The last id of <paramref name="loopPath"/>, or <c>-1</c> outside loops.</param>
    /// <param name="loopHeaderRegionId">The region this node heads, or <c>-1</c> when it heads none.</param>
    /// <param name="loopEntryIds">The multi-entry region entries whose body contains this node, ordered by entry id.</param>
    public NodePlan(
        INodeComponent node,
        int order,
        IReadOnlyList<INodeComponent>? inputNodes = null,
        IReadOnlyList<PlanEdge>? incoming = null,
        IReadOnlyList<PlanEdge>? outgoing = null,
        JoinPolicyKind joinPolicy = JoinPolicyKind.Single,
        ActivationMask? activation = null,
        int sccId = -1,
        bool isLoopHeader = false,
        int loopDepth = 0,
        bool isSink = false,
        IReadOnlyList<int>? loopPath = null,
        int innermostLoopRegionId = -1,
        int loopHeaderRegionId = -1,
        IReadOnlyList<int>? loopEntryIds = null)
    {
        Node = node;
        Order = order;
        InputNodes = inputNodes ?? [];
        Incoming = incoming ?? [];
        Outgoing = outgoing ?? [];
        JoinPolicy = joinPolicy;
        Activation = activation ?? ActivationMask.Empty;
        SccId = sccId;
        IsLoopHeader = isLoopHeader;
        LoopDepth = loopDepth;
        IsSink = isSink;
        LoopPath = loopPath ?? [];
        InnermostLoopRegionId = innermostLoopRegionId;
        LoopHeaderRegionId = loopHeaderRegionId;
        LoopEntryIds = loopEntryIds ?? [];
    }

    /// <summary>The node this plan describes.</summary>
    public INodeComponent Node { get; set; } = null!;

    /// <summary>The global drive order.</summary>
    public int Order { get; set; }

    /// <summary>The upstream sources a join aggregates into a <see cref="NodeInput"/>.</summary>
    public IReadOnlyList<INodeComponent> InputNodes { get; set; } = [];

    /// <summary>The incoming edges, in plan order.</summary>
    public IReadOnlyList<PlanEdge> Incoming { get; set; } = [];

    /// <summary>The outgoing edges, in plan order.</summary>
    public IReadOnlyList<PlanEdge> Outgoing { get; set; } = [];

    /// <summary>The join behavior the executor applies.</summary>
    public JoinPolicyKind JoinPolicy { get; set; }

    /// <summary>The incoming-edge activation mask built from conditional edges.</summary>
    public ActivationMask Activation { get; set; } = ActivationMask.Empty;

    /// <summary>The strongly connected component id, or <c>-1</c> when the node is acyclic.</summary>
    public int SccId { get; set; } = -1;

    /// <summary>Whether the node is the header of a loop region.</summary>
    public bool IsLoopHeader { get; set; }

    /// <summary>The number of enclosing loop regions.</summary>
    public int LoopDepth { get; set; }

    /// <summary>Whether the node has no outgoing edges.</summary>
    public bool IsSink { get; set; }

    /// <summary>The enclosing loop region ids, outermost to innermost; empty outside every loop.</summary>
    public IReadOnlyList<int> LoopPath { get; set; } = [];

    /// <summary>The innermost enclosing region id, or <c>-1</c> outside every loop.</summary>
    public int InnermostLoopRegionId { get; set; } = -1;

    /// <summary>The region this node heads, or <c>-1</c> when the node heads no region.</summary>
    public int LoopHeaderRegionId { get; set; } = -1;

    /// <summary>
    /// The multi-entry region entries whose body contains this node, ordered by entry id; empty for a natural region.
    /// </summary>
    public IReadOnlyList<int> LoopEntryIds { get; set; } = [];
}
