using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// One slot of an <see cref="EngineGraph"/>: the owning node, its direction and channel, and the edges it bounds.
/// </summary>
/// <remarks>
/// Ids are assigned by first occurrence in the edge list and then by node slot order, so they stay stable for the
/// same topology. <see cref="NodeId"/> falls back to the edge endpoint when the slot has no parent.
/// </remarks>
public sealed class EngineSlot
{
    private readonly ReadOnlyCollection<int> _incomingEdges;
    private readonly ReadOnlyCollection<int> _outgoingEdges;

    internal EngineSlot(
        int id,
        int nodeId,
        EngineSlotRole role,
        SlotChannel channel,
        int[] incomingEdges,
        int[] outgoingEdges)
    {
        Id = id;
        NodeId = nodeId;
        Role = role;
        Channel = channel;
        _incomingEdges = new ReadOnlyCollection<int>(incomingEdges);
        _outgoingEdges = new ReadOnlyCollection<int>(outgoingEdges);
    }

    /// <summary>The dense engine slot id.</summary>
    public int Id { get; }

    /// <summary>The owning engine node id, or <c>-1</c> when the slot has no known owner.</summary>
    public int NodeId { get; }

    /// <summary>The directions the slot is used in by the compiled edges.</summary>
    public EngineSlotRole Role { get; }

    /// <summary>The slot's connection capacity.</summary>
    public SlotChannel Channel { get; }

    /// <summary>The edge ids that deliver into this slot.</summary>
    public IReadOnlyList<int> IncomingEdges => _incomingEdges;

    /// <summary>The edge ids that leave this slot.</summary>
    public IReadOnlyList<int> OutgoingEdges => _outgoingEdges;
}
