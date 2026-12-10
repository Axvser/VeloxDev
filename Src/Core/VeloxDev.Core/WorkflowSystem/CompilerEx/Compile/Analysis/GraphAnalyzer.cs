using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 检测顺序按设计：SCC/自环 →（无环时）PNFJ 解析 → SP 归约 → DAG。
// 环一律归为 Cyclic；条件回边没有单独成类，因为 Part 2 的语法分析把条件边也当作拓扑边。
internal static class GraphAnalyzer
{
    public static GraphAnalysis Analyze(GraphTopology topology, CompilePlanOptions? options = null)
    {
        var requested = options?.RequestedMode;
        var components = StronglyConnectedComponents.Compute(topology);
        var diagnostics = new List<PlanDiagnostic>();

        var cyclic = FindCyclicComponent(components);
        if (cyclic is not null)
        {
            AddCycleDiagnostic(topology, cyclic, requested, diagnostics);
            return new GraphAnalysis(topology, GraphMode.Cyclic, GraphShape.Cyclic, components, diagnostics);
        }

        var pnfj = PnfjDetector.Detect(topology);
        if (pnfj.IsPnfj)
        {
            var shape = HasFork(topology) ? GraphShape.ForkJoin : GraphShape.Chain;
            return new GraphAnalysis(topology, GraphMode.Pnfj, shape, components, diagnostics);
        }

        var seriesParallel = SeriesParallelReducer.IsSeriesParallel(topology);
        var mode = seriesParallel ? GraphMode.SeriesParallel : GraphMode.Dag;
        var graphShape = seriesParallel ? GraphShape.SeriesParallel : GraphShape.Dag;

        if (requested == GraphMode.Pnfj)
        {
            // P0 契约：显式 PNFJ 下非 PNFJ 图必须带出具体越界边，而不是回退成一张丢边的图。
            var code = string.IsNullOrEmpty(pnfj.Reason)
                ? PlanDiagnosticCodes.GraphNotPnfj
                : PlanDiagnosticCodes.UnsupportedGraphShape;
            var message = string.IsNullOrEmpty(pnfj.Reason)
                ? "The requested PNFJ mode was rejected by the analyzer."
                : pnfj.Reason;
            diagnostics.Add(new PlanDiagnostic(
                WorkflowDiagnosticLevel.Error, code, message, pnfj.FailureNode));
        }
        else if (requested == GraphMode.SeriesParallel && !seriesParallel)
        {
            diagnostics.Add(new PlanDiagnostic(
                WorkflowDiagnosticLevel.Error,
                PlanDiagnosticCodes.GraphNotSeriesParallel,
                "The requested series-parallel mode was rejected: the graph does not reduce to a two-terminal series-parallel form.",
                pnfj.FailureNode));
        }

        return new GraphAnalysis(topology, mode, graphShape, components, diagnostics);
    }

    public static bool HasFork(GraphTopology topology)
    {
        foreach (var node in topology.Nodes)
            if (topology.OutDegree(node) >= 2) return true;
        return false;
    }

    private static StronglyConnectedComponent? FindCyclicComponent(
        IReadOnlyList<StronglyConnectedComponent> components)
    {
        foreach (var component in components)
            if (component.IsCyclic) return component;
        return null;
    }

    private static void AddCycleDiagnostic(
        GraphTopology topology,
        StronglyConnectedComponent component,
        GraphMode? requested,
        List<PlanDiagnostic> diagnostics)
    {
        // Cyclic 请求接受环；其余模式（含 Auto 之外的显式 PNFJ/DAG/SP）都拒绝。
        if (requested is null or GraphMode.Cyclic) return;

        var backEdge = FindBackEdge(topology, component);
        var edgeText = backEdge is { } edge
            ? " The first offending edge is '" + GraphDiagnosticText.DescribeEdge(edge.Sender, edge.Receiver) + "'."
            : string.Empty;

        diagnostics.Add(new PlanDiagnostic(
            WorkflowDiagnosticLevel.Error,
            PlanDiagnosticCodes.GraphContainsCycle,
            "The graph contains a strongly connected component of " + component.Nodes.Count +
            " node(s); cycles require cyclic mode, which this compilation mode does not use." + edgeText,
            backEdge?.Sender ?? component.Nodes[0]));
    }

    private static TopologyEdge? FindBackEdge(
        GraphTopology topology, StronglyConnectedComponent component)
    {
        var members = new HashSet<INodeComponent>(
            component.Nodes, VeloxDev.WorkflowSystem.StandardEx.WorkflowReferenceEqualityComparer<INodeComponent>.Instance);

        TopologyEdge? best = null;
        var bestReceiver = int.MaxValue;

        // 取「回到分量内最早发现节点」的那条边：自环会自然选中自己，普通环会选闭合边。
        foreach (var edge in topology.Edges)
        {
            if (!members.Contains(edge.Sender) || !members.Contains(edge.Receiver)) continue;
            var receiver = topology.IndexOf(edge.Receiver);
            if (receiver >= bestReceiver) continue;
            bestReceiver = receiver;
            best = edge;
        }

        return best;
    }
}
