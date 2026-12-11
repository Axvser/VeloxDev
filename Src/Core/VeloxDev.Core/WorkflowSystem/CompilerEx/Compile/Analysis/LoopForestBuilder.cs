using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 把一个环分量拆成自然环森林：回边 = 指向支配者的内部边；同一 header 的回边并成一个区域；
// 环体按前驱闭包求出，再把严格包含的小环挂成子区域。不可归约（非嵌套相交或覆盖不全）时退回
// 今天的一整块扁平区域，并标记 IsIrreducibleFallback。
// netstandard2.0：只用手写循环与 HashSet，不用递归、PriorityQueue 或 LINQ 的 ToHashSet。
internal static class LoopForestBuilder
{
    public static IReadOnlyList<LoopForestRegion> Build(
        IGraphTopology topology,
        int componentIndex,
        IGraphComponent component,
        IReadOnlyDictionary<INodeComponent, int> componentOf,
        DominatorTree dominators,
        int nextRegionId)
    {
        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;
        var members = new HashSet<INodeComponent>(component.Nodes, comparer);
        var internalEdges = InternalEdges(topology, componentIndex, componentOf);

        var dominance = HasExternalEntry(topology, componentIndex, component, componentOf)
            ? (IDominance)new GlobalDominance(dominators)
            : new LocalDominance(topology, component, members, component.Nodes[0], comparer);

        var backEdges = new List<TopologyEdge>();
        foreach (var edge in internalEdges)
            if (dominance.Dominates(edge.Receiver, edge.Sender)) backEdges.Add(edge);

        if (backEdges.Count == 0)
            return [Flat(topology, componentIndex, component, componentOf, nextRegionId)];

        var headers = new List<INodeComponent>();
        var tailsOf = new Dictionary<INodeComponent, List<INodeComponent>>(comparer);
        foreach (var edge in backEdges)
        {
            if (!tailsOf.TryGetValue(edge.Receiver, out var tails))
            {
                tails = [];
                tailsOf[edge.Receiver] = tails;
                headers.Add(edge.Receiver);
            }
            if (!ContainsReference(tails, edge.Sender)) tails.Add(edge.Sender);
        }

        headers.Sort((left, right) => topology.IndexOf(left).CompareTo(topology.IndexOf(right)));

        var loops = new List<RawLoop>(headers.Count);
        foreach (var header in headers)
        {
            var body = NaturalLoop(topology, header, tailsOf[header], members, comparer);
            loops.Add(new RawLoop
            {
                Header = header,
                Body = body,
                BodySet = new HashSet<INodeComponent>(body, comparer),
                BackEdges = backEdges.FindAll(edge => ReferenceEquals(edge.Receiver, header)),
            });
        }

        if (!IsNested(loops, members, comparer))
            return [Flat(topology, componentIndex, component, componentOf, nextRegionId)];

        for (var i = 0; i < loops.Count; i++) loops[i].Id = nextRegionId + i;

        // 父区域 = 严格包含本环体、且环体最小的那个；Depth = 严格包含它的环数。
        // 两者都只看环体集合，与遍历顺序无关。
        for (var index = 0; index < loops.Count; index++)
        {
            var loop = loops[index];
            var parent = -1;
            var smallest = int.MaxValue;
            var depth = 0;
            for (var other = 0; other < loops.Count; other++)
            {
                if (other == index) continue;
                var candidate = loops[other];
                if (candidate.Body.Count <= loop.Body.Count) continue;
                if (!candidate.BodySet.IsSupersetOf(loop.BodySet)) continue;
                depth++;
                if (candidate.Body.Count >= smallest) continue;
                smallest = candidate.Body.Count;
                parent = other;
            }

            loop.ParentId = parent < 0 ? -1 : loops[parent].Id;
            loop.Depth = depth;
        }

        var result = new List<LoopForestRegion>(loops.Count);
        foreach (var loop in loops)
        {
            result.Add(new LoopForestRegion
            {
                Id = loop.Id,
                ParentId = loop.ParentId,
                Depth = loop.Depth,
                Header = loop.Header,
                Body = loop.Body,
                BackEdges = loop.BackEdges,
                IsIrreducibleFallback = false,
            });
        }

        result.Sort((left, right) => left.Id.CompareTo(right.Id));
        return result;
    }

    private static bool IsNested(List<RawLoop> loops, HashSet<INodeComponent> members, IEqualityComparer<INodeComponent> comparer)
    {
        var union = new HashSet<INodeComponent>(comparer);
        for (var i = 0; i < loops.Count; i++)
        {
            union.UnionWith(loops[i].BodySet);
            for (var j = i + 1; j < loops.Count; j++)
            {
                var left = loops[i].BodySet;
                var right = loops[j].BodySet;
                if (!left.Overlaps(right)) continue;
                if (left.IsSubsetOf(right) || right.IsSubsetOf(left)) continue;
                return false;
            }
        }

        return union.SetEquals(members);
    }

    // 自然环体：header + 每条回边尾，再沿分量内前驱闭包；header 本身不入栈，
    // 因此不会越过 header 继续向它的前驱扩散。
    private static List<INodeComponent> NaturalLoop(
        IGraphTopology topology,
        INodeComponent header,
        List<INodeComponent> tails,
        HashSet<INodeComponent> members,
        IEqualityComparer<INodeComponent> comparer)
    {
        var body = new HashSet<INodeComponent>(comparer) { header };
        var stack = new Stack<INodeComponent>();

        foreach (var tail in tails)
            if (body.Add(tail)) stack.Push(tail);

        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (!topology.Predecessors.TryGetValue(node, out var predecessors)) continue;
            foreach (var predecessor in predecessors)
            {
                if (!members.Contains(predecessor)) continue;
                if (body.Add(predecessor)) stack.Push(predecessor);
            }
        }

        var ordered = new List<INodeComponent>(body.Count);
        foreach (var node in body) ordered.Add(node);
        ordered.Sort((left, right) => topology.IndexOf(left).CompareTo(topology.IndexOf(right)));
        return ordered;
    }

    // 不可归约时沿用旧算法：从 header 做 BFS 生成树，树外的分量内边全部当回边。
    private static LoopForestRegion Flat(
        IGraphTopology topology,
        int componentIndex,
        IGraphComponent component,
        IReadOnlyDictionary<INodeComponent, int> componentOf,
        int regionId)
    {
        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;
        var header = ChooseRoot(topology, componentIndex, component, componentOf);

        var visited = new HashSet<INodeComponent>(comparer) { header };
        var treeEdges = new HashSet<TopologyEdge>();
        var queue = new Queue<INodeComponent>();
        queue.Enqueue(header);

        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (!topology.OutgoingEdges.TryGetValue(node, out var outgoing)) continue;
            foreach (var edge in outgoing)
            {
                if (componentOf[edge.Receiver] != componentIndex) continue;
                if (!visited.Add(edge.Receiver)) continue;
                treeEdges.Add(edge);
                queue.Enqueue(edge.Receiver);
            }
        }

        var backEdges = InternalEdges(topology, componentIndex, componentOf)
            .FindAll(edge => !treeEdges.Contains(edge));

        return new LoopForestRegion
        {
            Id = regionId,
            ParentId = -1,
            Depth = 0,
            Header = header,
            Body = component.Nodes,
            BackEdges = backEdges,
            IsIrreducibleFallback = true,
        };
    }

    private static INodeComponent ChooseRoot(
        IGraphTopology topology,
        int componentIndex,
        IGraphComponent component,
        IReadOnlyDictionary<INodeComponent, int> componentOf)
    {
        foreach (var node in component.Nodes)
        {
            if (!topology.IncomingEdges.TryGetValue(node, out var incoming)) continue;
            foreach (var edge in incoming)
                if (componentOf[edge.Sender] != componentIndex) return node;
        }

        return component.Nodes[0];
    }

    private static bool HasExternalEntry(
        IGraphTopology topology,
        int componentIndex,
        IGraphComponent component,
        IReadOnlyDictionary<INodeComponent, int> componentOf)
    {
        foreach (var node in component.Nodes)
        {
            if (!topology.IncomingEdges.TryGetValue(node, out var incoming)) continue;
            foreach (var edge in incoming)
                if (componentOf[edge.Sender] != componentIndex) return true;
        }

        return false;
    }

    private static List<TopologyEdge> InternalEdges(
        IGraphTopology topology,
        int componentIndex,
        IReadOnlyDictionary<INodeComponent, int> componentOf)
    {
        var result = new List<TopologyEdge>();
        foreach (var edge in topology.Edges)
            if (componentOf[edge.Sender] == componentIndex && componentOf[edge.Receiver] == componentIndex)
                result.Add(edge);
        return result;
    }

    private static bool ContainsReference(List<INodeComponent> nodes, INodeComponent target)
    {
        foreach (var node in nodes)
            if (ReferenceEquals(node, target)) return true;
        return false;
    }

    private interface IDominance
    {
        bool Dominates(INodeComponent dominator, INodeComponent node);
    }

    private sealed class GlobalDominance : IDominance
    {
        private readonly DominatorTree _dominators;

        public GlobalDominance(DominatorTree dominators) => _dominators = dominators;

        public bool Dominates(INodeComponent dominator, INodeComponent node)
            => ReferenceEquals(dominator, node) || _dominators.Dominates(dominator, node);
    }

    // 闭合分量（没有任何外部入边）没有全局入口，虚拟根的支配表是空的。此时以分量内第一个节点
    // 为根就地算一次支配集：与旧算法「header 用分量首节点」等价，也保证简单环仍是一条回边。
    private sealed class LocalDominance : IDominance
    {
        private readonly Dictionary<INodeComponent, HashSet<INodeComponent>> _sets;

        public LocalDominance(
            IGraphTopology topology,
            IGraphComponent component,
            HashSet<INodeComponent> members,
            INodeComponent root,
            IEqualityComparer<INodeComponent> comparer)
        {
            _sets = new Dictionary<INodeComponent, HashSet<INodeComponent>>(comparer);
            foreach (var node in component.Nodes)
            {
                var set = new HashSet<INodeComponent>(comparer);
                if (ReferenceEquals(node, root)) set.Add(root);
                else set.UnionWith(members);
                _sets[node] = set;
            }

            var changed = true;
            while (changed)
            {
                changed = false;
                foreach (var node in component.Nodes)
                {
                    if (ReferenceEquals(node, root)) continue;

                    var predecessors = topology.Predecessors.TryGetValue(node, out var raw) ? raw : null;
                    HashSet<INodeComponent>? next = null;

                    if (predecessors is not null)
                    {
                        foreach (var predecessor in predecessors)
                        {
                            if (!members.Contains(predecessor)) continue;
                            if (!_sets.TryGetValue(predecessor, out var dominators)) continue;
                            if (next is null) next = new HashSet<INodeComponent>(dominators, comparer);
                            else next.IntersectWith(dominators);
                        }
                    }

                    next ??= new HashSet<INodeComponent>(comparer) { root };
                    next.Add(node);
                    if (_sets[node].SetEquals(next)) continue;
                    _sets[node] = next;
                    changed = true;
                }
            }
        }

        public bool Dominates(INodeComponent dominator, INodeComponent node)
            => ReferenceEquals(dominator, node) ||
               (_sets.TryGetValue(node, out var set) && set.Contains(dominator));
    }

    private sealed class RawLoop
    {
        public int Id;
        public int ParentId = -1;
        public int Depth = -1;
        public INodeComponent Header = null!;
        public List<INodeComponent> Body = [];
        public HashSet<INodeComponent> BodySet = null!;
        public List<TopologyEdge> BackEdges = [];
    }
}

// 编译器内部的森林节点；PlanEdge 要到边表建好之后才有，所以这里只带拓扑边。
internal sealed class LoopForestRegion
{
    public int Id;
    public int ParentId = -1;
    public int Depth;
    public INodeComponent Header = null!;
    public IReadOnlyList<INodeComponent> Body = Array.Empty<INodeComponent>();
    public List<TopologyEdge> BackEdges = [];
    public bool IsIrreducibleFallback;
}
