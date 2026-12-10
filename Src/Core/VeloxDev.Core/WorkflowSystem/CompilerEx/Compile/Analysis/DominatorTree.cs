using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 支配 / 后支配树（Cooper-Harvey-Kennedy 迭代法）。图里可能有多个入口或多个汇，
// 所以统一挂一个虚拟根（正向 = 虚拟入口，反向 = 虚拟汇），避免为每个根单独算。
// netstandard2.0 没有 PriorityQueue，这里只用数组与逆后序，复杂度在实际图上接近 O(V+E)。
internal sealed class DominatorTree
{
    private readonly IGraphTopology _topology;
    private readonly int[] _idom;
    private readonly int _virtualRoot;

    private DominatorTree(IGraphTopology topology, int[] idom, int virtualRoot)
    {
        _topology = topology;
        _idom = idom;
        _virtualRoot = virtualRoot;
    }

    public static DominatorTree Build(IGraphTopology topology)
        => BuildCore(topology, reverse: false);

    public static DominatorTree BuildPostDominators(IGraphTopology topology)
        => BuildCore(topology, reverse: true);

    // 返回 immediate dominator；虚拟根（没有共同支配者）返回 null。
    public INodeComponent? ImmediateDominator(INodeComponent node)
        => Resolve(_idom, node);

    // 返回 immediate post-dominator；落到虚拟汇（例如叶子节点）返回 null。
    public INodeComponent? ImmediatePostDominator(INodeComponent node)
        => Resolve(_idom, node);

    public bool Dominates(INodeComponent dominator, INodeComponent node)
    {
        var target = _topology.IndexOf(dominator);
        var current = _topology.IndexOf(node);
        if (target < 0 || current < 0) return false;

        while (current != -1)
        {
            if (current == target) return true;
            if (current == _virtualRoot) break;
            current = _idom[current];
        }

        return false;
    }

    private INodeComponent? Resolve(int[] idom, INodeComponent node)
    {
        var index = _topology.IndexOf(node);
        if (index < 0) return null;

        var dominator = idom[index];
        if (dominator < 0 || dominator == _virtualRoot) return null;
        return _topology.Nodes[dominator];
    }

    private static DominatorTree BuildCore(IGraphTopology topology, bool reverse)
    {
        var count = topology.Nodes.Count;
        var total = count + 1;
        var virtualRoot = count;

        var successors = new List<int>[total];
        var predecessors = new List<int>[total];
        for (var i = 0; i < total; i++)
        {
            successors[i] = [];
            predecessors[i] = [];
        }

        foreach (var edge in topology.Edges)
        {
            var sender = topology.IndexOf(edge.Sender);
            var receiver = topology.IndexOf(edge.Receiver);
            if (sender < 0 || receiver < 0) continue;

            // 反向树：原图的前驱在支配计算里当后继。
            var from = reverse ? receiver : sender;
            var to = reverse ? sender : receiver;
            successors[from].Add(to);
            predecessors[to].Add(from);
        }

        // 根 = 反向图的入度零节点：正向是入口，反向是汇。
        for (var i = 0; i < count; i++)
        {
            var isRoot = reverse ? topology.OutDegree(topology.Nodes[i]) == 0
                                 : topology.InDegree(topology.Nodes[i]) == 0;
            if (!isRoot) continue;
            successors[virtualRoot].Add(i);
            predecessors[i].Add(virtualRoot);
        }

        var reversePostOrder = ComputeReversePostOrder(successors, virtualRoot, total);
        var position = new int[total];
        for (var i = 0; i < total; i++) position[i] = -1;
        for (var i = 0; i < reversePostOrder.Count; i++) position[reversePostOrder[i]] = i;

        var idom = new int[total];
        for (var i = 0; i < total; i++) idom[i] = -1;
        idom[virtualRoot] = virtualRoot;

        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var node in reversePostOrder)
            {
                if (node == virtualRoot) continue;

                var newIdom = -1;
                foreach (var predecessor in predecessors[node])
                {
                    if (idom[predecessor] < 0) continue;
                    newIdom = newIdom < 0
                        ? predecessor
                        : Intersect(predecessor, newIdom, idom, position);
                }

                if (newIdom >= 0 && idom[node] != newIdom)
                {
                    idom[node] = newIdom;
                    changed = true;
                }
            }
        }

        return new DominatorTree(topology, idom, virtualRoot);
    }

    private static List<int> ComputeReversePostOrder(
        List<int>[] successors, int start, int total)
    {
        var visited = new bool[total];
        var postOrder = new List<int>(total);
        var frames = new Stack<(int Node, int Next)>();

        visited[start] = true;
        frames.Push((start, 0));

        while (frames.Count > 0)
        {
            var frame = frames.Pop();
            if (frame.Next < successors[frame.Node].Count)
            {
                frames.Push((frame.Node, frame.Next + 1));
                var next = successors[frame.Node][frame.Next];
                if (!visited[next])
                {
                    visited[next] = true;
                    frames.Push((next, 0));
                }
            }
            else
            {
                postOrder.Add(frame.Node);
            }
        }

        postOrder.Reverse();
        return postOrder;
    }

    private static int Intersect(int left, int right, int[] idom, int[] position)
    {
        while (left != right)
        {
            while (position[left] > position[right])
            {
                if (idom[left] < 0) return right;
                left = idom[left];
            }

            while (position[right] > position[left])
            {
                if (idom[right] < 0) return left;
                right = idom[right];
            }
        }

        return left;
    }
}
