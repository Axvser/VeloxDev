using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// PNFJ 的保守判定：只有能证明「每个分叉的分支区域互不交叠、并在同一个后继支配点汇合」时才接受。
// 任何不确定都返回失败并带出第一个越界边；调用方据此显式拒绝，绝不退化成静默丢边。
internal static class PnfjDetector
{
    public static PnfjResult Detect(IGraphTopology topology)
    {
        if (topology.Nodes.Count == 0)
            return PnfjResult.Success;

        var hasFork = false;
        foreach (var node in topology.Nodes)
        {
            if (topology.OutDegree(node) >= 2)
            {
                hasFork = true;
                break;
            }
        }

        if (!hasFork)
            return PnfjResult.Success;

        var postDominators = DominatorTree.BuildPostDominators(topology);

        foreach (var fork in topology.Nodes)
        {
            if (!topology.Successors.TryGetValue(fork, out var successors) || successors.Count < 2)
                continue;

            var join = postDominators.ImmediatePostDominator(fork);
            var joinIndex = join is null ? -1 : topology.IndexOf(join);

            var regions = new List<HashSet<int>>(successors.Count);
            foreach (var successor in successors)
                regions.Add(ReachWithout(topology, topology.IndexOf(successor), joinIndex));

            for (var i = 0; i < regions.Count; i++)
            {
                for (var j = i + 1; j < regions.Count; j++)
                {
                    if (!TryFindOverlap(regions[i], regions[j], out var overlap))
                        continue;

                    var crossing = FindCrossingEdge(topology, regions[i], regions[j], overlap);
                    var bypass = FindBypassEdge(topology, join, regions);
                    return PnfjResult.Failure(
                        crossing?.Sender ?? fork,
                        DescribeCrossing(fork, join, crossing, bypass));
                }
            }

            // 普通节点（非路由分支）直接连到自己的汇，意味着某一支是空的：结构化编译器无法表达，
            // 会静默丢掉这条边。路由的 terminal option 是合法分支，不在此列。
            if (!IsRouter(topology, fork) && join is not null)
            {
                foreach (var edge in topology.OutgoingEdges[fork])
                {
                    if (!ReferenceEquals(edge.Receiver, join)) continue;
                    return PnfjResult.Failure(
                        fork,
                        "The graph is not properly nested fork-join: fork '" +
                        GraphDiagnosticText.Describe(fork) + "' has a direct edge '" +
                        GraphDiagnosticText.DescribeEdge(fork, join) +
                        "' to its own join, leaving an empty branch that the structured compiler cannot represent.");
                }
            }
        }

        return PnfjResult.Success;
    }

    private static HashSet<int> ReachWithout(IGraphTopology topology, int start, int stop)
    {
        var region = new HashSet<int>();
        if (start < 0 || start == stop) return region;

        var stack = new Stack<int>();
        region.Add(start);
        stack.Push(start);

        while (stack.Count > 0)
        {
            var node = stack.Pop();
            foreach (var edge in topology.OutgoingEdges[topology.Nodes[node]])
            {
                var receiver = topology.IndexOf(edge.Receiver);
                if (receiver == stop || receiver < 0) continue;
                if (region.Add(receiver))
                    stack.Push(receiver);
            }
        }

        return region;
    }

    private static bool TryFindOverlap(
        HashSet<int> left, HashSet<int> right, out HashSet<int> overlap)
    {
        overlap = [];
        if (left.Count == 0 || right.Count == 0) return false;

        foreach (var item in left)
            if (right.Contains(item)) overlap.Add(item);

        return overlap.Count > 0;
    }

    private static TopologyEdge? FindCrossingEdge(
        IGraphTopology topology, HashSet<int> left, HashSet<int> right, HashSet<int> overlap)
    {
        // 优先找一条真正跨区间的边：它最接近「被旧编译器丢掉的那条」。
        foreach (var edge in topology.Edges)
        {
            var sender = topology.IndexOf(edge.Sender);
            var receiver = topology.IndexOf(edge.Receiver);

            if ((left.Contains(sender) && right.Contains(receiver)) ||
                (right.Contains(sender) && left.Contains(receiver)))
            {
                return edge;
            }
        }

        // 退一步：只要一条边从某一支进入共享节点，就足以说明两支在汇合前重新交织。
        foreach (var edge in topology.Edges)
        {
            var sender = topology.IndexOf(edge.Sender);
            var receiver = topology.IndexOf(edge.Receiver);
            if (!overlap.Contains(receiver)) continue;
            if (left.Contains(sender) || right.Contains(sender)) return edge;
        }

        return null;
    }

    private static TopologyEdge? FindBypassEdge(
        IGraphTopology topology, INodeComponent? join, List<HashSet<int>> regions)
    {
        if (join is null) return null;

        foreach (var edge in topology.Edges)
        {
            if (!ReferenceEquals(edge.Receiver, join)) continue;
            if (topology.OutDegree(edge.Sender) < 2) continue;

            var sender = topology.IndexOf(edge.Sender);
            foreach (var region in regions)
            {
                if (!region.Contains(sender)) continue;
                return edge;
            }
        }

        return null;
    }

    private static bool IsRouter(IGraphTopology topology, INodeComponent node)
    {
        foreach (var edge in topology.OutgoingEdges[node])
            if (edge.IsConditional) return true;
        return false;
    }

    private static string DescribeCrossing(
        INodeComponent fork, INodeComponent? join, TopologyEdge? crossing, TopologyEdge? bypass)
    {
        var message = "The graph is not properly nested fork-join: fork '" +
                      GraphDiagnosticText.Describe(fork) + "' has branches whose regions cross before the join '" +
                      (join is null ? "(none)" : GraphDiagnosticText.Describe(join)) + "'.";

        if (crossing is { } edge)
        {
            message += " The first offending edge is '" +
                       GraphDiagnosticText.DescribeEdge(edge.Sender, edge.Receiver) + "'.";
        }

        if (bypass is { } direct)
        {
            message += " The direct edge '" +
                       GraphDiagnosticText.DescribeEdge(direct.Sender, direct.Receiver) +
                       "' bypasses the nested join.";
        }

        return message;
    }

    internal readonly record struct PnfjResult(bool IsPnfj, INodeComponent? FailureNode, string Reason)
    {
        public static PnfjResult Success => new(true, null, string.Empty);

        public static PnfjResult Failure(INodeComponent? node, string reason)
            => new(false, node, reason);
    }
}
