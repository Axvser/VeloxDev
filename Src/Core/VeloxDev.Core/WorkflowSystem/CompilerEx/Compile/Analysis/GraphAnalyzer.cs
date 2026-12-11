using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The built-in <see cref="IGraphAnalyzer"/>: SCC / PNFJ / series-parallel / DAG detection in that order.
/// </summary>
/// <remarks>
/// The default a compile scope uses when the host registers no analyzer. Hosts may replace it through DI; the
/// analysis is a pure function of the topology and the options.
/// </remarks>
public sealed class GraphAnalyzer : IGraphAnalyzer
{
    /// <summary>The shared stateless instance.</summary>
    public static GraphAnalyzer Instance { get; } = new();

    /// <inheritdoc />
    GraphAnalysis IGraphAnalyzer.Analyze(IGraphTopology topology, WorkflowCompileOptions? options)
        => Analyze(topology, options);

    /// <summary>Analyzes <paramref name="topology"/> with the built-in detector.</summary>
    /// <param name="topology">The topology to analyze.</param>
    /// <param name="options">The compilation options; <see langword="null"/> uses the defaults.</param>
    /// <returns>The analysis.</returns>
    public static GraphAnalysis Analyze(IGraphTopology topology, WorkflowCompileOptions? options = null)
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

        // 归约在 PNFJ 之前算：检测顺序不变（PNFJ 仍先于 SP），但 PNFJ 图也会带上它的 SP 树。
        var reduction = SeriesParallelReducer.Reduce(topology, options);

        var pnfj = PnfjDetector.Detect(topology);
        if (pnfj.IsPnfj)
        {
            var shape = HasFork(topology) ? GraphShape.ForkJoin : GraphShape.Chain;
            return new GraphAnalysis(topology, GraphMode.Pnfj, shape, components, diagnostics, reduction);
        }

        var seriesParallel = reduction.IsSeriesParallel;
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
            var firstNode = FirstUnreducedNode(topology, reduction);
            var nodeText = firstNode is null
                ? string.Empty
                : " The first unreduced node is '" + GraphDiagnosticText.Describe(firstNode) + "'.";

            diagnostics.Add(new PlanDiagnostic(
                WorkflowDiagnosticLevel.Error,
                reduction.LimitExceeded
                    ? PlanDiagnosticCodes.SeriesParallelLimitExceeded
                    : PlanDiagnosticCodes.GraphNotSeriesParallel,
                "The requested series-parallel mode was rejected: the graph does not reduce to a two-terminal " +
                "series-parallel form." + nodeText,
                firstNode));
        }

        return new GraphAnalysis(topology, mode, graphShape, components, diagnostics, reduction);
    }

    private static INodeComponent? FirstUnreducedNode(
        IGraphTopology topology, SeriesParallelReduction reduction)
    {
        if (reduction.UnreducedNodeIndices.Count == 0) return null;

        var index = reduction.UnreducedNodeIndices[0];
        return index >= 0 && index < topology.Nodes.Count ? topology.Nodes[index] : null;
    }

    /// <summary>Whether any node has more than one outgoing edge.</summary>
    /// <param name="topology">The topology to inspect.</param>
    /// <returns><see langword="true"/> when a fork point exists.</returns>
    public static bool HasFork(IGraphTopology topology)
    {
        foreach (var node in topology.Nodes)
            if (topology.OutDegree(node) >= 2) return true;
        return false;
    }

    private static IGraphComponent? FindCyclicComponent(
        IReadOnlyList<IGraphComponent> components)
    {
        foreach (var component in components)
            if (component.IsCyclic) return component;
        return null;
    }

    private static void AddCycleDiagnostic(
        IGraphTopology topology,
        IGraphComponent component,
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
        IGraphTopology topology, IGraphComponent component)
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
