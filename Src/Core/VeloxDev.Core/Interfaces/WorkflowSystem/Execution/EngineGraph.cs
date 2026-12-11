using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The immutable, array- and index-based topology an engine schedules a general plan from.
/// </summary>
/// <remarks>
/// <para>
/// Node ids are dense indexes into <see cref="IExecutionPlan.Nodes"/>; edge ids are the plan edge ids; region ids
/// are the plan region ids; slot ids are assigned by first edge occurrence. The same compiled topology therefore
/// always yields the same ids.
/// </para>
/// <para>
/// The graph carries no node or slot components and no observable collections. It is derived from the plan,
/// rebuilt after deserialization, and never written to a checkpoint — checkpoints keep the stable string keys.
/// </para>
/// </remarks>
public sealed class EngineGraph
{
    private readonly ReadOnlyCollection<EngineNode> _nodes;
    private readonly ReadOnlyCollection<EngineSlot> _slots;
    private readonly ReadOnlyCollection<EngineEdge> _edges;
    private readonly ReadOnlyCollection<EngineLoopRegion> _regions;
    private readonly EngineNode[] _nodesById;
    private readonly EngineSlot[] _slotsById;
    private readonly EngineEdge?[] _edgesById;
    private readonly EngineLoopRegion?[] _regionsById;

    internal EngineGraph(
        GraphMode mode,
        GraphCapabilities capabilities,
        EngineNode[] nodes,
        EngineSlot[] slots,
        EngineEdge[] edges,
        EngineLoopRegion[] regions,
        EngineEdge?[] edgesById,
        EngineLoopRegion?[] regionsById)
    {
        Mode = mode;
        Capabilities = capabilities;
        _nodes = new ReadOnlyCollection<EngineNode>(nodes);
        _slots = new ReadOnlyCollection<EngineSlot>(slots);
        _edges = new ReadOnlyCollection<EngineEdge>(edges);
        _regions = new ReadOnlyCollection<EngineLoopRegion>(regions);
        _nodesById = nodes;
        _slotsById = slots;
        _edgesById = edgesById;
        _regionsById = regionsById;
    }

    /// <summary>The execution strategy this graph was compiled for.</summary>
    public GraphMode Mode { get; }

    /// <summary>The graph features the engine may encounter.</summary>
    public GraphCapabilities Capabilities { get; }

    /// <summary>The engine nodes, indexed by <see cref="EngineNode.Id"/>.</summary>
    public IReadOnlyList<EngineNode> Nodes => _nodes;

    /// <summary>The engine slots, indexed by <see cref="EngineSlot.Id"/>.</summary>
    public IReadOnlyList<EngineSlot> Slots => _slots;

    /// <summary>The engine edges, in plan order.</summary>
    public IReadOnlyList<EngineEdge> Edges => _edges;

    /// <summary>The loop regions, in plan order; empty for an acyclic graph.</summary>
    public IReadOnlyList<EngineLoopRegion> Regions => _regions;

    /// <summary>The number of engine nodes.</summary>
    public int NodeCount => _nodes.Count;

    /// <summary>The number of engine slots.</summary>
    public int SlotCount => _slots.Count;

    /// <summary>The number of engine edges.</summary>
    public int EdgeCount => _edges.Count;

    /// <summary>The number of loop regions.</summary>
    public int RegionCount => _regions.Count;

    /// <summary>Whether the graph has no nodes, edges or regions.</summary>
    public bool IsEmpty => NodeCount == 0 && EdgeCount == 0 && RegionCount == 0;

    /// <summary>Reads a node by its dense engine id.</summary>
    /// <param name="nodeId">The engine node id.</param>
    /// <returns>The node at <paramref name="nodeId"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="nodeId"/> is outside the node array.</exception>
    public EngineNode NodeOf(int nodeId)
    {
        if ((uint)nodeId >= (uint)_nodesById.Length)
            throw new ArgumentOutOfRangeException(nameof(nodeId));

        return _nodesById[nodeId];
    }

    /// <summary>Reads a slot by its dense engine id.</summary>
    /// <param name="slotId">The engine slot id.</param>
    /// <returns>The slot at <paramref name="slotId"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slotId"/> is outside the slot array.</exception>
    public EngineSlot SlotOf(int slotId)
    {
        if ((uint)slotId >= (uint)_slotsById.Length)
            throw new ArgumentOutOfRangeException(nameof(slotId));

        return _slotsById[slotId];
    }

    /// <summary>Reads an edge by its plan edge id.</summary>
    /// <param name="edgeId">The engine edge id.</param>
    /// <returns>The edge at <paramref name="edgeId"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="edgeId"/> is outside the edge array or names no edge.
    /// </exception>
    public EngineEdge EdgeOf(int edgeId)
    {
        if ((uint)edgeId >= (uint)_edgesById.Length || _edgesById[edgeId] is null)
            throw new ArgumentOutOfRangeException(nameof(edgeId));

        return _edgesById[edgeId]!;
    }

    /// <summary>Reads a loop region by its plan region id.</summary>
    /// <param name="regionId">The engine region id.</param>
    /// <returns>The region at <paramref name="regionId"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="regionId"/> is outside the region array or names no region.
    /// </exception>
    public EngineLoopRegion RegionOf(int regionId)
    {
        if ((uint)regionId >= (uint)_regionsById.Length || _regionsById[regionId] is null)
            throw new ArgumentOutOfRangeException(nameof(regionId));

        return _regionsById[regionId]!;
    }
}
