using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 迭代版 Tarjan。节点按拓扑发现顺序入栈，分量成员按索引排序，保证同一张图每次给出同一组结果。
// netstandard2.0 上不引入递归（大图会爆栈），也不依赖 PriorityQueue。
internal static class StronglyConnectedComponents
{
    public static IReadOnlyList<StronglyConnectedComponent> Compute(IGraphTopology topology)
    {
        var count = topology.Nodes.Count;
        var index = new int[count];
        var low = new int[count];
        var parent = new int[count];
        var onStack = new bool[count];
        var hasSelfLoop = new bool[count];
        for (var i = 0; i < count; i++)
        {
            index[i] = -1;
            parent[i] = -1;
        }

        foreach (var edge in topology.Edges)
        {
            var sender = topology.IndexOf(edge.Sender);
            var receiver = topology.IndexOf(edge.Receiver);
            if (sender == receiver && sender >= 0)
                hasSelfLoop[sender] = true;
        }

        var stack = new Stack<int>();
        var frames = new Stack<Frame>();
        var result = new List<StronglyConnectedComponent>();
        var nextIndex = 0;

        for (var root = 0; root < count; root++)
        {
            if (index[root] != -1) continue;

            index[root] = low[root] = nextIndex++;
            stack.Push(root);
            onStack[root] = true;
            frames.Push(new Frame(root, 0));

            while (frames.Count > 0)
            {
                var frame = frames.Pop();
                var node = frame.Node;
                var outgoing = topology.OutgoingEdges[topology.Nodes[node]];

                if (frame.NextEdge < outgoing.Count)
                {
                    frames.Push(new Frame(node, frame.NextEdge + 1));
                    var receiver = topology.IndexOf(outgoing[frame.NextEdge].Receiver);

                    if (index[receiver] == -1)
                    {
                        index[receiver] = low[receiver] = nextIndex++;
                        parent[receiver] = node;
                        stack.Push(receiver);
                        onStack[receiver] = true;
                        frames.Push(new Frame(receiver, 0));
                    }
                    else if (onStack[receiver] && index[receiver] < low[node])
                    {
                        low[node] = index[receiver];
                    }

                    continue;
                }

                if (low[node] == index[node])
                    result.Add(PopComponent(topology, stack, onStack, node, hasSelfLoop, result.Count));

                if (parent[node] != -1 && low[node] < low[parent[node]])
                    low[parent[node]] = low[node];
            }
        }

        return result;
    }

    private static StronglyConnectedComponent PopComponent(
        IGraphTopology topology,
        Stack<int> stack,
        bool[] onStack,
        int root,
        bool[] hasSelfLoop,
        int id)
    {
        var members = new List<INodeComponent>();
        while (true)
        {
            var member = stack.Pop();
            onStack[member] = false;
            members.Add(topology.Nodes[member]);
            if (member == root) break;
        }

        members.Sort((left, right) => topology.IndexOf(left).CompareTo(topology.IndexOf(right)));
        var cyclic = members.Count > 1 ||
                     (members.Count == 1 && hasSelfLoop[topology.IndexOf(members[0])]);
        return new StronglyConnectedComponent(id, members, cyclic);
    }

    private readonly record struct Frame(int Node, int NextEdge);
}
