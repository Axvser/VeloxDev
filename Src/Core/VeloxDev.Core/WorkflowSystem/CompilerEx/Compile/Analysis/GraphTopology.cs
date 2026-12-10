using System.Collections.Generic;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 一棵图在编译期的只读快照：节点、边、入口、汇，以及按引用索引的邻接表。
// 顺序在构造时固定：节点按发现顺序，边按发现顺序；分析器与诊断都依赖这个顺序保持可重复。
internal sealed class GraphTopology : IGraphTopology
{
    private readonly Dictionary<INodeComponent, int> _indices;

    public GraphTopology(
        IReadOnlyList<INodeComponent> nodes,
        IReadOnlyList<TopologyEdge> edges,
        IReadOnlyList<INodeComponent> entries,
        IReadOnlyList<INodeComponent> sinks,
        IReadOnlyDictionary<INodeComponent, IReadOnlyList<INodeComponent>> predecessors,
        IReadOnlyDictionary<INodeComponent, IReadOnlyList<INodeComponent>> successors,
        IReadOnlyDictionary<INodeComponent, IReadOnlyList<TopologyEdge>> incomingEdges,
        IReadOnlyDictionary<INodeComponent, IReadOnlyList<TopologyEdge>> outgoingEdges)
    {
        Nodes = nodes;
        Edges = edges;
        Entries = entries;
        Sinks = sinks;
        Predecessors = predecessors;
        Successors = successors;
        IncomingEdges = incomingEdges;
        OutgoingEdges = outgoingEdges;

        _indices = new Dictionary<INodeComponent, int>(
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        for (var i = 0; i < nodes.Count; i++)
            _indices[nodes[i]] = i;
    }

    public IReadOnlyList<INodeComponent> Nodes { get; }

    public IReadOnlyList<TopologyEdge> Edges { get; }

    // 入度为零的节点（Root 编译里就是起点；多入口时按发现顺序）。
    public IReadOnlyList<INodeComponent> Entries { get; }

    // 出度为零的节点。
    public IReadOnlyList<INodeComponent> Sinks { get; }

    public IReadOnlyDictionary<INodeComponent, IReadOnlyList<INodeComponent>> Predecessors { get; }

    public IReadOnlyDictionary<INodeComponent, IReadOnlyList<INodeComponent>> Successors { get; }

    public IReadOnlyDictionary<INodeComponent, IReadOnlyList<TopologyEdge>> IncomingEdges { get; }

    public IReadOnlyDictionary<INodeComponent, IReadOnlyList<TopologyEdge>> OutgoingEdges { get; }

    public int IndexOf(INodeComponent node) => _indices.TryGetValue(node, out var index) ? index : -1;

    public bool Contains(INodeComponent node) => _indices.ContainsKey(node);

    public int OutDegree(INodeComponent node)
        => Successors.TryGetValue(node, out var successors) ? successors.Count : 0;

    public int InDegree(INodeComponent node)
        => Predecessors.TryGetValue(node, out var predecessors) ? predecessors.Count : 0;
}
