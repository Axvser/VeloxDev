using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 把环分量归约成区域。可归约时仍是自然环森林；有支配回边但自然环体相交或没有覆盖整个分量时，
// 整个分量编成一个多入口区域；完全没有支配回边的不可约核心编成环簇（按外部入口合成 entry）。
// 两条新路径都按 entry 记录迭代，不再存在扁平回退；真正无法表示的结构（例如空分量）报
// LoopForestIrreducible 错误。
// netstandard2.0：只用手写循环与 HashSet，不用递归、PriorityQueue 或 LINQ 的 ToHashSet。
internal static class LoopForestBuilder
{
    public static IReadOnlyList<LoopForestRegion> Build(
        IGraphTopology topology,
        int componentIndex,
        IGraphComponent component,
        IReadOnlyDictionary<INodeComponent, int> componentOf,
        DominatorTree dominators,
        int nextRegionId,
        List<PlanDiagnostic> diagnostics)
    {
        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;
        var members = new HashSet<INodeComponent>(component.Nodes, comparer);

        // 空分量没有任何节点可以承载 entry；这是真正不可表示的结构，直接报错，不做兜底。
        if (component.Nodes.Count == 0)
        {
            diagnostics.Add(new PlanDiagnostic(
                WorkflowDiagnosticLevel.Error,
                PlanDiagnosticCodes.LoopForestIrreducible,
                "The cyclic component at index " + componentIndex.ToString() +
                " has no nodes, so no loop entry can be built.",
                null,
                LoopRegionId: nextRegionId));
            return [];
        }

        var internalEdges = InternalEdges(topology, componentIndex, componentOf);

        var dominance = HasExternalEntry(topology, componentIndex, component, componentOf)
            ? (IDominance)new GlobalDominance(dominators)
            : new LocalDominance(topology, component, members, component.Nodes[0], comparer);

        var backEdges = new List<TopologyEdge>();
        foreach (var edge in internalEdges)
            if (dominance.Dominates(edge.Receiver, edge.Sender)) backEdges.Add(edge);

        // 没有支配回边 ⇒ 经典的不可约核心（互不支配的多个入口）。按外部入口合成环簇 entry。
        if (backEdges.Count == 0)
            return [Cluster(topology, componentIndex, component, componentOf, members, internalEdges, nextRegionId)];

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

        // 相交但互不包含、或自然环体没有覆盖整个分量：一个多入口区域承载所有 entry。
        if (!IsNested(loops, members, comparer))
            return [MultiEntry(topology, loops, members, nextRegionId)];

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
                Kind = LoopRegionKind.Natural,
                Header = loop.Header,
                Body = loop.Body,
                BackEdges = loop.BackEdges,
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

    // 一个分量一条区域：Body 是全部成员，Entries 是每个 header 的自然环；entry 之间允许重叠。
    private static LoopForestRegion MultiEntry(
        IGraphTopology topology,
        List<RawLoop> loops,
        HashSet<INodeComponent> members,
        int regionId)
    {
        AssignEntryParents(loops);

        var entries = new List<LoopForestEntry>(loops.Count);
        var backEdges = new List<TopologyEdge>();
        foreach (var loop in loops)
        {
            entries.Add(new LoopForestEntry
            {
                Header = loop.Header,
                Body = loop.Body,
                BodySet = loop.BodySet,
                BackEdges = loop.BackEdges,
                ParentIndex = loop.ParentIndex,
            });
            backEdges.AddRange(loop.BackEdges);
        }

        return new LoopForestRegion
        {
            Id = regionId,
            ParentId = -1,
            Depth = 0,
            Kind = LoopRegionKind.MultiEntry,
            Header = entries[0].Header,
            Body = OrderedMembers(topology, members),
            BackEdges = backEdges,
            Entries = entries,
        };
    }

    // 没有支配回边：以分量的外部入口为 entry header，body 是分量内的前向可达集（强连通下即整个分量），
    // 回边是所有返回该 header 的内部边。闭合分量没有外部入口时用发现序最小的成员兜底。
    private static LoopForestRegion Cluster(
        IGraphTopology topology,
        int componentIndex,
        IGraphComponent component,
        IReadOnlyDictionary<INodeComponent, int> componentOf,
        HashSet<INodeComponent> members,
        List<TopologyEdge> internalEdges,
        int regionId)
    {
        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;
        var headerCandidates = new List<INodeComponent>();

        foreach (var node in component.Nodes)
        {
            var hasIncoming = false;
            var hasExternalEntry = false;
            if (topology.IncomingEdges.TryGetValue(node, out var incoming))
            {
                foreach (var edge in incoming)
                {
                    hasIncoming = true;
                    if (componentOf[edge.Sender] != componentIndex)
                    {
                        hasExternalEntry = true;
                        break;
                    }
                }
            }

            if (!hasIncoming || hasExternalEntry) headerCandidates.Add(node);
        }

        if (headerCandidates.Count == 0) headerCandidates.Add(LowestOrderNode(topology, component.Nodes));
        headerCandidates.Sort((left, right) => topology.IndexOf(left).CompareTo(topology.IndexOf(right)));

        var entries = new List<LoopForestEntry>(headerCandidates.Count);
        var backEdges = new List<TopologyEdge>();
        foreach (var header in headerCandidates)
        {
            var body = ForwardReachable(topology, header, members, comparer);
            var own = internalEdges.FindAll(edge => ReferenceEquals(edge.Receiver, header));
            entries.Add(new LoopForestEntry
            {
                Header = header,
                Body = body,
                BodySet = new HashSet<INodeComponent>(body, comparer),
                BackEdges = own,
            });
            backEdges.AddRange(own);
        }

        AssignEntryParents(entries);

        return new LoopForestRegion
        {
            Id = regionId,
            ParentId = -1,
            Depth = 0,
            Kind = LoopRegionKind.CyclicCluster,
            Header = entries[0].Header,
            Body = OrderedMembers(topology, members),
            BackEdges = backEdges,
            Entries = entries,
        };
    }

    // entry 的父 = 严格包含其 body、且 body 最小的那个 entry；只用于恢复嵌套顺序，不影响调度。
    private static void AssignEntryParents(List<RawLoop> loops)
    {
        for (var index = 0; index < loops.Count; index++)
        {
            var parent = -1;
            var smallest = int.MaxValue;
            for (var other = 0; other < loops.Count; other++)
            {
                if (other == index) continue;
                var candidate = loops[other];
                if (candidate.Body.Count <= loops[index].Body.Count) continue;
                if (!candidate.BodySet.IsSupersetOf(loops[index].BodySet)) continue;
                if (candidate.Body.Count >= smallest) continue;
                smallest = candidate.Body.Count;
                parent = other;
            }

            loops[index].ParentIndex = parent;
        }
    }

    private static void AssignEntryParents(List<LoopForestEntry> entries)
    {
        for (var index = 0; index < entries.Count; index++)
        {
            var parent = -1;
            var smallest = int.MaxValue;
            for (var other = 0; other < entries.Count; other++)
            {
                if (other == index) continue;
                var candidate = entries[other];
                if (candidate.Body.Count <= entries[index].Body.Count) continue;
                if (!candidate.BodySet.IsSupersetOf(entries[index].BodySet)) continue;
                if (candidate.Body.Count >= smallest) continue;
                smallest = candidate.Body.Count;
                parent = other;
            }

            entries[index].ParentIndex = parent;
        }
    }

    private static List<INodeComponent> OrderedMembers(
        IGraphTopology topology, HashSet<INodeComponent> members)
    {
        var ordered = new List<INodeComponent>(members.Count);
        foreach (var node in members) ordered.Add(node);
        ordered.Sort((left, right) => topology.IndexOf(left).CompareTo(topology.IndexOf(right)));
        return ordered;
    }

    private static INodeComponent LowestOrderNode(
        IGraphTopology topology, IReadOnlyList<INodeComponent> nodes)
    {
        var best = nodes[0];
        var bestIndex = topology.IndexOf(best);
        for (var i = 1; i < nodes.Count; i++)
        {
            var index = topology.IndexOf(nodes[i]);
            if (index < 0 || (bestIndex >= 0 && index >= bestIndex)) continue;
            best = nodes[i];
            bestIndex = index;
        }

        return best;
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

    // 环簇 entry 的 body：沿分量内的前向边从 header BFS（强连通分量下就是全部成员）。
    private static List<INodeComponent> ForwardReachable(
        IGraphTopology topology,
        INodeComponent header,
        HashSet<INodeComponent> members,
        IEqualityComparer<INodeComponent> comparer)
    {
        var body = new HashSet<INodeComponent>(comparer) { header };
        var queue = new Queue<INodeComponent>();
        queue.Enqueue(header);

        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (!topology.OutgoingEdges.TryGetValue(node, out var outgoing)) continue;
            foreach (var edge in outgoing)
            {
                if (!members.Contains(edge.Receiver)) continue;
                if (body.Add(edge.Receiver)) queue.Enqueue(edge.Receiver);
            }
        }

        var ordered = new List<INodeComponent>(body.Count);
        foreach (var node in body) ordered.Add(node);
        ordered.Sort((left, right) => topology.IndexOf(left).CompareTo(topology.IndexOf(right)));
        return ordered;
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
        public int ParentIndex = -1;
        public int Depth = -1;
        public INodeComponent Header = null!;
        public List<INodeComponent> Body = [];
        public HashSet<INodeComponent> BodySet = null!;
        public List<TopologyEdge> BackEdges = [];
    }
}

// 编译器内部的区域节点；PlanEdge 要到边表建好之后才有，所以这里只带拓扑边。
internal sealed class LoopForestRegion
{
    public int Id;
    public int ParentId = -1;
    public int Depth;
    public LoopRegionKind Kind;
    public INodeComponent Header = null!;
    public IReadOnlyList<INodeComponent> Body = Array.Empty<INodeComponent>();
    public List<TopologyEdge> BackEdges = [];
    public List<LoopForestEntry> Entries = [];
}

// 编译器内部的 entry；Id 由发射器统一分配，ParentIndex 指向同一个区域的 entry 下标。
internal sealed class LoopForestEntry
{
    public INodeComponent Header = null!;
    public IReadOnlyList<INodeComponent> Body = Array.Empty<INodeComponent>();
    public HashSet<INodeComponent> BodySet = null!;
    public List<TopologyEdge> BackEdges = [];
    public int ParentIndex = -1;
}
