using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// One node of an <see cref="EngineGraph"/>: a dense engine id plus the read-only structural metadata the engine
/// schedules from.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Id"/> is the index in <see cref="IExecutionPlan.Nodes"/>; <see cref="Order"/> is the node plan's
/// logical drive order. They coincide for a compiled plan and differ only when an external plan lists nodes out of
/// <c>Order</c> sequence.
/// </para>
/// <para>
/// Every collection wraps a private array allocated once by the compiler. The engine graph never exposes the node
/// component itself.
/// </para>
/// </remarks>
public sealed class EngineNode
{
    private readonly ReadOnlyCollection<int> _incoming;
    private readonly ReadOnlyCollection<int> _outgoing;
    private readonly ReadOnlyCollection<int> _inputNodes;
    private readonly ReadOnlyCollection<int> _slots;
    private readonly ReadOnlyCollection<int> _loopPath;
    private readonly ReadOnlyCollection<int> _loopEntryIds;

    internal EngineNode(
        int id,
        int order,
        int[] incoming,
        int[] outgoing,
        int[] inputNodes,
        int[] slots,
        int[] loopPath,
        int innermostRegionId,
        int headerRegionId,
        int[] loopEntryIds,
        JoinPolicyKind joinPolicy,
        IActivationMask activation,
        bool isSink)
    {
        Id = id;
        Order = order;
        _incoming = new ReadOnlyCollection<int>(incoming);
        _outgoing = new ReadOnlyCollection<int>(outgoing);
        _inputNodes = new ReadOnlyCollection<int>(inputNodes);
        _slots = new ReadOnlyCollection<int>(slots);
        _loopPath = new ReadOnlyCollection<int>(loopPath);
        _loopEntryIds = new ReadOnlyCollection<int>(loopEntryIds);
        InnermostRegionId = innermostRegionId;
        HeaderRegionId = headerRegionId;
        JoinPolicy = joinPolicy;
        Activation = activation;
        IsSink = isSink;
    }

    /// <summary>The dense engine id, equal to the node's index in <see cref="IExecutionPlan.Nodes"/>.</summary>
    public int Id { get; }

    /// <summary>The logical drive order from the node plan; equals <see cref="Id"/> for a compiled plan.</summary>
    public int Order { get; }

    /// <summary>The incoming engine edge ids, in plan order.</summary>
    public IReadOnlyList<int> Incoming => _incoming;

    /// <summary>The outgoing engine edge ids, in plan order.</summary>
    public IReadOnlyList<int> Outgoing => _outgoing;

    /// <summary>The distinct sender node ids a join aggregates, in first-occurrence plan order.</summary>
    public IReadOnlyList<int> InputNodes => _inputNodes;

    /// <summary>The engine slot ids owned by this node.</summary>
    public IReadOnlyList<int> Slots => _slots;

    /// <summary>The enclosing region ids, outermost to innermost.</summary>
    public IReadOnlyList<int> LoopPath => _loopPath;

    /// <summary>The innermost enclosing region id, or <c>-1</c> outside every loop.</summary>
    public int InnermostRegionId { get; }

    /// <summary>The region this node heads, or <c>-1</c> when it heads none.</summary>
    public int HeaderRegionId { get; }

    /// <summary>The multi-entry region entries whose body contains this node, ordered by entry id.</summary>
    public IReadOnlyList<int> LoopEntryIds => _loopEntryIds;

    /// <summary>The join behavior the engine applies at this node.</summary>
    public JoinPolicyKind JoinPolicy { get; }

    /// <summary>The incoming-edge activation mask; treated as immutable by the engine.</summary>
    public IActivationMask Activation { get; }

    /// <summary>Whether the node has no outgoing edges.</summary>
    public bool IsSink { get; }
}
