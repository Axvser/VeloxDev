using System;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>
/// Named lookup methods and wrapped-id indexers over <see cref="EngineGraph"/>.
/// </summary>
/// <remarks>
/// <para>
/// The graph intentionally exposes no integer indexer: node, edge, slot and region ids are separate dense
/// spaces and an unqualified <c>graph[id]</c> would have to guess which one was meant. The named methods and the
/// <see cref="EngineNodeId"/> / <see cref="EngineEdgeId"/> / <see cref="EngineSlotId"/> /
/// <see cref="EngineLoopRegionId"/> indexers each name the space and delegate to the corresponding <c>*Of</c>
/// member, which already enforces the range and the empty slots in the id arrays.
/// </para>
/// </remarks>
public static class EngineGraphLookupExtensions
{
    /// <summary>Reads a node by its dense engine id.</summary>
    /// <param name="graph">The engine graph.</param>
    /// <param name="nodeId">The engine node id.</param>
    /// <returns>The node at <paramref name="nodeId"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="graph"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="nodeId"/> is outside the node array.</exception>
    public static EngineNode Node(this EngineGraph graph, int nodeId)
    {
        if (graph is null)
            throw new ArgumentNullException(nameof(graph));

        return graph.NodeOf(nodeId);
    }

    /// <summary>Reads an edge by its plan edge id.</summary>
    /// <param name="graph">The engine graph.</param>
    /// <param name="edgeId">The engine edge id.</param>
    /// <returns>The edge at <paramref name="edgeId"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="graph"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="edgeId"/> is outside the edge array or names no edge.
    /// </exception>
    public static EngineEdge Edge(this EngineGraph graph, int edgeId)
    {
        if (graph is null)
            throw new ArgumentNullException(nameof(graph));

        return graph.EdgeOf(edgeId);
    }

    /// <summary>Reads a slot by its dense engine id.</summary>
    /// <param name="graph">The engine graph.</param>
    /// <param name="slotId">The engine slot id.</param>
    /// <returns>The slot at <paramref name="slotId"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="graph"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slotId"/> is outside the slot array.</exception>
    public static EngineSlot Slot(this EngineGraph graph, int slotId)
    {
        if (graph is null)
            throw new ArgumentNullException(nameof(graph));

        return graph.SlotOf(slotId);
    }

    /// <summary>Reads a loop region by its plan region id.</summary>
    /// <param name="graph">The engine graph.</param>
    /// <param name="regionId">The engine region id.</param>
    /// <returns>The region at <paramref name="regionId"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="graph"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="regionId"/> is outside the region array or names no region.
    /// </exception>
    public static EngineLoopRegion Region(this EngineGraph graph, int regionId)
    {
        if (graph is null)
            throw new ArgumentNullException(nameof(graph));

        return graph.RegionOf(regionId);
    }

    extension(EngineGraph graph)
    {
        /// <summary>Reads a node by its wrapped dense engine id.</summary>
        /// <param name="nodeId">The engine node id.</param>
        /// <returns>The node at <paramref name="nodeId"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="graph"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="nodeId"/> is outside the node array.</exception>
        public EngineNode this[EngineNodeId nodeId] => graph.Node(nodeId.Value);

        /// <summary>Reads an edge by its wrapped plan edge id.</summary>
        /// <param name="edgeId">The engine edge id.</param>
        /// <returns>The edge at <paramref name="edgeId"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="graph"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentOutOfRangeException">
        /// <paramref name="edgeId"/> is outside the edge array or names no edge.
        /// </exception>
        public EngineEdge this[EngineEdgeId edgeId] => graph.Edge(edgeId.Value);

        /// <summary>Reads a slot by its wrapped dense engine id.</summary>
        /// <param name="slotId">The engine slot id.</param>
        /// <returns>The slot at <paramref name="slotId"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="graph"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="slotId"/> is outside the slot array.</exception>
        public EngineSlot this[EngineSlotId slotId] => graph.Slot(slotId.Value);

        /// <summary>Reads a loop region by its wrapped plan region id.</summary>
        /// <param name="regionId">The engine region id.</param>
        /// <returns>The region at <paramref name="regionId"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="graph"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentOutOfRangeException">
        /// <paramref name="regionId"/> is outside the region array or names no region.
        /// </exception>
        public EngineLoopRegion this[EngineLoopRegionId regionId] => graph.Region(regionId.Value);
    }
}
