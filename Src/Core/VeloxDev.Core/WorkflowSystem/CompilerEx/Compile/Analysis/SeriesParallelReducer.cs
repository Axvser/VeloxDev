using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 二端子串并联判定：加虚拟源/汇后反复做「串联消去」（入度=出度=1 的内部节点融合）与
// 并行折叠（同一对节点之间只留一条边）。能缩成单条 源→汇 边即为 SP。
// 这里只回答「是不是」，归约树留给计划发射器（Part 4）。
internal static class SeriesParallelReducer
{
    public static bool IsSeriesParallel(IGraphTopology topology)
    {
        var count = topology.Nodes.Count;
        if (count == 0) return true;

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

        void AddEdge(int from, int to)
        {
            if (outgoing[from].Add(to))
                incoming[to].Add(from);
        }

        void RemoveEdge(int from, int to)
        {
            if (outgoing[from].Remove(to))
                incoming[to].Remove(from);
        }

        foreach (var edge in topology.Edges)
        {
            var sender = topology.IndexOf(edge.Sender);
            var receiver = topology.IndexOf(edge.Receiver);
            if (sender == receiver) return false;   // 自环：不是 SP
            AddEdge(sender, receiver);
        }

        foreach (var entry in topology.Entries)
        {
            var index = topology.IndexOf(entry);
            if (index >= 0) AddEdge(source, index);
        }

        foreach (var sinkNode in topology.Sinks)
        {
            var index = topology.IndexOf(sinkNode);
            if (index >= 0) AddEdge(index, sink);
        }

        while (true)
        {
            var reduced = false;
            for (var node = 0; node < count; node++)
            {
                if (!active[node]) continue;
                if (incoming[node].Count != 1 || outgoing[node].Count != 1) continue;

                var before = First(incoming[node]);
                var after = First(outgoing[node]);
                if (before < 0 || after < 0) continue;

                // 串联后若形成自环，说明原图有环，归约不可能成功。
                if (before == after) return false;

                RemoveEdge(before, node);
                RemoveEdge(node, after);
                AddEdge(before, after);
                active[node] = false;
                reduced = true;
            }

            if (!reduced) break;
        }

        for (var node = 0; node < count; node++)
            if (active[node]) return false;

        return active[source] && active[sink] && outgoing[source].Contains(sink);
    }

    private static int First(HashSet<int> set)
    {
        foreach (var item in set) return item;
        return -1;
    }
}
