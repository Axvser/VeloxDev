using System.Collections.Generic;
using System.Collections.ObjectModel;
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
        Nodes = WrapList(nodes);
        Edges = WrapList(edges);
        Entries = WrapList(entries);
        Sinks = WrapList(sinks);
        Predecessors = WrapMap(predecessors);
        Successors = WrapMap(successors);
        IncomingEdges = WrapMap(incomingEdges);
        OutgoingEdges = WrapMap(outgoingEdges);

        _indices = new Dictionary<INodeComponent, int>(
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        for (var i = 0; i < nodes.Count; i++)
            _indices[nodes[i]] = i;
    }

    // 公开面只给只读包装：外部即使向下转型到 IList/IReadOnlyList 的底层类型也无法改动快照。
    private static IReadOnlyList<T> WrapList<T>(IReadOnlyList<T> source)
        => source is List<T> list
            ? new ReadOnlyCollection<T>(list)
            : new ReadOnlyCollection<T>(new List<T>(source));

    private static IReadOnlyDictionary<INodeComponent, IReadOnlyList<T>> WrapMap<T>(
        IReadOnlyDictionary<INodeComponent, IReadOnlyList<T>> source)
    {
        var comparer = source is Dictionary<INodeComponent, IReadOnlyList<T>> concrete
            ? concrete.Comparer
            : WorkflowReferenceEqualityComparer<INodeComponent>.Instance;

        var copy = new Dictionary<INodeComponent, IReadOnlyList<T>>(source.Count, comparer);
        foreach (var pair in source)
            copy[pair.Key] = WrapList(pair.Value);

        return new ReadOnlyDictionary<INodeComponent, IReadOnlyList<T>>(copy);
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
