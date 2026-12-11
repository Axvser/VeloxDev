using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 二端子串并联归约：虚拟源/汇 + 并联折叠 + 串联收缩（入度=出度=1 的内部节点）。
// 工作队列只在收缩后重排两端；队列空后再全量扫一遍做防御性定点（重写系统可合流，贪心顺序不会漏解）。
// 自环与大小 > 1 的 SCC 直接拒绝 —— SP 必须无环。
internal static class SeriesParallelReducer
{
    public static SeriesParallelReduction Reduce(IGraphTopology topology, WorkflowCompileOptions? options = null)
    {
        var count = topology.Nodes.Count;
        var edgeCount = topology.Edges.Count;

        // MaxAnalyzedNodes 是防御上限：超限直接判否并标记原因，不进行无界分配。
        var maxNodes = options?.MaxAnalyzedNodes ?? 0;
        if (maxNodes > 0 && count > maxNodes)
            return Failure(count, edgeCount, AllIndices(count), limitExceeded: true);

        if (count == 0)
            return new SeriesParallelReduction(true, null, 0, 0, []);

        foreach (var component in StronglyConnectedComponents.Compute(topology))
        {
            if (!component.IsCyclic) continue;

            var members = new List<int>(component.Nodes.Count);
            foreach (var member in component.Nodes)
                members.Add(topology.IndexOf(member));
            members.Sort();
            return Failure(count, edgeCount, members, limitExceeded: false);
        }

        var source = count;
        var sink = count + 1;
        var total = count + 2;

        var outgoing = new HashSet<int>[total];
        var incoming = new HashSet<int>[total];
        var active = new bool[total];
        for (var i = 0; i < total; i++)
        {
            outgoing[i] = [];
            incoming[i] = [];
            active[i] = true;
        }

        // key = from * total + to；值是该节点对之间的并联备选，按边发现顺序保存（稳定列表，不用 HashSet）。
        var alternatives = new Dictionary<long, List<SeriesParallelReductionNode>>();
        long Key(int from, int to) => (long)from * total + to;

        void AddEdge(int from, int to, SeriesParallelReductionNode tree)
        {
            var key = Key(from, to);
            if (alternatives.TryGetValue(key, out var existing))
            {
                existing.Add(tree);
                return;
            }

            alternatives[key] = new List<SeriesParallelReductionNode> { tree };
            outgoing[from].Add(to);
            incoming[to].Add(from);
        }

        void RemoveEdge(int from, int to)
        {
            if (!alternatives.Remove(Key(from, to))) return;
            outgoing[from].Remove(to);
            incoming[to].Remove(from);
        }

        SeriesParallelReductionNode TreeOf(int from, int to)
        {
            var list = alternatives[Key(from, to)];
            return list.Count == 1 ? list[0] : new SeriesParallelParallel(list);
        }

        for (var i = 0; i < edgeCount; i++)
        {
            var edge = topology.Edges[i];
            var sender = topology.IndexOf(edge.Sender);
            var receiver = topology.IndexOf(edge.Receiver);
            if (sender < 0 || receiver < 0) continue;

            if (sender == receiver)
                return Failure(count, edgeCount, new List<int> { sender }, limitExceeded: false);

            AddEdge(sender, receiver, new SeriesParallelLeaf(i, sender, receiver));
        }

        var virtualEdgeId = -1;
        foreach (var entry in topology.Entries)
        {
            var index = topology.IndexOf(entry);
            if (index >= 0) AddEdge(source, index, new SeriesParallelLeaf(virtualEdgeId--, source, index));
        }

        foreach (var sinkNode in topology.Sinks)
        {
            var index = topology.IndexOf(sinkNode);
            if (index >= 0) AddEdge(index, sink, new SeriesParallelLeaf(virtualEdgeId--, index, sink));
        }

        var queue = new Queue<int>();

        void EnqueueIfReducible(int node)
        {
            if (node < 0 || node >= count || !active[node]) return;
            if (incoming[node].Count == 1 && outgoing[node].Count == 1)
                queue.Enqueue(node);
        }

        for (var node = 0; node < count; node++)
            EnqueueIfReducible(node);

        // 返回 false 表示收缩会形成自环（与已判定的无环前提矛盾，防御性返回）。
        bool TryContract(int node)
        {
            var before = First(incoming[node]);
            var after = First(outgoing[node]);
            if (before < 0 || after < 0) return false;

            // u->v->u 会把两条边并成 u 的自环；无环图上不会出现。
            if (before == after) return false;

            var series = new SeriesParallelSeries(TreeOf(before, node), TreeOf(node, after));
            RemoveEdge(before, node);
            RemoveEdge(node, after);
            AddEdge(before, after, series);
            active[node] = false;
            EnqueueIfReducible(before);
            EnqueueIfReducible(after);
            return true;
        }

        while (true)
        {
            while (queue.Count > 0)
            {
                var node = queue.Dequeue();
                if (node < 0 || node >= count || !active[node]) continue;
                if (incoming[node].Count != 1 || outgoing[node].Count != 1) continue;
                if (!TryContract(node))
                    return Failure(count, edgeCount, new List<int> { node }, limitExceeded: false);
            }

            // 防御性全量定点：队列契约一旦被破坏，这里仍会推进，而不是接受一张没缩完的图。
            var contracted = false;
            for (var node = 0; node < count; node++)
            {
                if (!active[node]) continue;
                if (incoming[node].Count != 1 || outgoing[node].Count != 1) continue;
                if (!TryContract(node))
                    return Failure(count, edgeCount, new List<int> { node }, limitExceeded: false);
                contracted = true;
                break;
            }

            if (!contracted) break;
        }

        var stillActive = new List<int>();
        for (var node = 0; node < count; node++)
            if (active[node]) stillActive.Add(node);

        if (stillActive.Count > 0)
            return Failure(count, edgeCount, stillActive, limitExceeded: false);

        if (!alternatives.ContainsKey(Key(source, sink)))
            return Failure(count, edgeCount, [], limitExceeded: false);

        return new SeriesParallelReduction(true, TreeOf(source, sink), count, edgeCount, []);
    }

    private static int First(HashSet<int> set)
    {
        foreach (var item in set) return item;
        return -1;
    }

    private static SeriesParallelReduction Failure(
        int nodeCount, int edgeCount, IReadOnlyList<int> unreduced, bool limitExceeded)
        => new(false, null, nodeCount, edgeCount, unreduced, limitExceeded);

    private static List<int> AllIndices(int count)
    {
        var indices = new List<int>(count);
        for (var i = 0; i < count; i++) indices.Add(i);
        return indices;
    }
}
