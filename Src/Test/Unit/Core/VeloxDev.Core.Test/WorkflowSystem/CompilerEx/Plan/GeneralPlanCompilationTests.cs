using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 4: the general plan compiler. Compilation only — the plan executor does not exist yet, so nothing here
/// drives a plan. The contract is the emitted <see cref="GraphPlan"/>: its canonical order, edge conservation,
/// join policies, activation masks and loop regions.
/// </summary>
[TestClass]
public class GeneralPlanCompilationTests
{
    private static CompiledGraph Compile(GraphSpec spec, CompilePlanOptions options)
        => ((IPlanCompiler)new CompilerViewModel()).CompileAsync(
            new CompilePlanRequest(spec.Start, CompileRole.Root, options)).GetAwaiter().GetResult();

    private static CompiledGraph Compile(GraphSpec spec, GraphMode mode)
        => Compile(spec, new CompilePlanOptions { RequestedMode = mode });

    private static GraphPlan PlanOf(CompiledGraph graph)
    {
        Assert.HasCount(1, graph.Entries, "a general graph carries exactly one PlanSegment");
        Assert.IsTrue(graph.Entries[0] is PlanSegment, "the segment must be a PlanSegment");
        var plan = ((PlanSegment)graph.Entries[0]).Plan;
        Assert.IsNotNull(plan);
        return plan!;
    }

    private static NodePlan NodePlanOf(GraphPlan plan, INodeComponent node)
    {
        Assert.IsTrue(plan.TryGetNodePlan(node, out var nodePlan), "missing plan for " + node);
        Assert.IsNotNull(nodePlan);
        return nodePlan!;
    }

    private static int OrderOf(GraphPlan plan, INodeComponent node) => NodePlanOf(plan, node).Order;

    private static HashSet<(INodeComponent Sender, INodeComponent Receiver)> PlanEdgePairs(GraphPlan plan)
        => plan.Edges.Select(edge => (edge.Sender, edge.Receiver)).ToHashSet();

    private static INodeComponent Find(GraphSpec spec, string name)
        => spec.Nodes.Single(node => node.ToString() == name);

    [TestMethod]
    public void Diamond_InDagMode_EmitsOnePlanWithTopologicalOrder()
    {
        var spec = GraphFixtures.Diamond();
        var graph = Compile(spec, GraphMode.Dag);
        var plan = PlanOf(graph);

        Assert.AreEqual(GraphMode.Dag, graph.Mode);
        Assert.AreEqual(GraphMode.Dag, plan.Mode);
        Assert.HasCount(4, plan.Nodes);
        Assert.HasCount(4, plan.Edges);
        Assert.HasCount(0, plan.Loops);

        Assert.AreEqual(0, OrderOf(plan, spec.Start));
        Assert.IsLessThan(OrderOf(plan, Find(spec, "j")), OrderOf(plan, Find(spec, "a")));
        Assert.IsLessThan(OrderOf(plan, Find(spec, "j")), OrderOf(plan, Find(spec, "b")));
        Assert.IsLessThan(OrderOf(plan, Find(spec, "b")), OrderOf(plan, Find(spec, "a")),
            "tie-break keeps discovery order");
    }

    [TestMethod]
    public void Diamond_InSeriesParallelMode_EmitsPlan()
    {
        var spec = GraphFixtures.Diamond();
        var graph = Compile(spec, GraphMode.SeriesParallel);
        var plan = PlanOf(graph);

        Assert.AreEqual(GraphMode.SeriesParallel, graph.Mode);
        Assert.HasCount(4, plan.Nodes);
        Assert.IsTrue(graph.Capabilities.HasFlag(GraphCapabilities.JoinPolicies));
    }

    [TestMethod]
    public void NestedBypass_InDagMode_KeepsEveryEdge()
    {
        var spec = GraphFixtures.NestedBypass();
        var plan = PlanOf(Compile(spec, GraphMode.Dag));

        Assert.HasCount(8, plan.Edges, "the bypass edge C->F must survive");
        Assert.IsTrue(PlanEdgePairs(plan).Contains((Find(spec, "c"), Find(spec, "f"))));

        Assert.IsLessThan(OrderOf(plan, Find(spec, "e")), OrderOf(plan, Find(spec, "c")));
        Assert.IsLessThan(OrderOf(plan, Find(spec, "e")), OrderOf(plan, Find(spec, "d")));
        Assert.IsLessThan(OrderOf(plan, Find(spec, "f")), OrderOf(plan, Find(spec, "c")));
        Assert.IsLessThan(OrderOf(plan, Find(spec, "f")), OrderOf(plan, Find(spec, "e")));
    }

    [TestMethod]
    public void Wheatstone_InDagMode_KeepsBridgeAndRespectsCB()
    {
        var spec = GraphFixtures.Wheatstone();
        var plan = PlanOf(Compile(spec, GraphMode.Dag));

        Assert.HasCount(6, plan.Edges);
        Assert.IsTrue(PlanEdgePairs(plan).Contains((Find(spec, "c"), Find(spec, "b"))));
        Assert.IsLessThan(OrderOf(plan, Find(spec, "b")), OrderOf(plan, Find(spec, "c")),
            "C->B forces C before B even though S reaches B directly");
        Assert.IsLessThan(OrderOf(plan, Find(spec, "t")), OrderOf(plan, Find(spec, "b")));
    }

    [TestMethod]
    public void CrossEdge_InDagMode_KeepsAToD()
    {
        var spec = GraphFixtures.CrossEdge();
        var plan = PlanOf(Compile(spec, GraphMode.Dag));

        Assert.HasCount(7, plan.Edges);
        Assert.IsTrue(PlanEdgePairs(plan).Contains((Find(spec, "a"), Find(spec, "d"))));
        Assert.IsLessThan(OrderOf(plan, Find(spec, "d")), OrderOf(plan, Find(spec, "a")));
        Assert.IsLessThan(OrderOf(plan, Find(spec, "d")), OrderOf(plan, Find(spec, "b")));
    }

    [TestMethod]
    public void FanOutThree_JoinHasThreeDistinctInputs()
    {
        var spec = GraphFixtures.FanOutThree();
        var plan = PlanOf(Compile(spec, GraphMode.Dag));
        var join = NodePlanOf(plan, Find(spec, "j"));

        CollectionAssert.AreEquivalent(
            new[] { Find(spec, "a"), Find(spec, "b"), Find(spec, "c") }.Cast<INodeComponent>().ToArray(),
            join.InputNodes.ToArray());
        Assert.AreEqual(JoinPolicyKind.WaitAll, join.JoinPolicy);
    }

    [TestMethod]
    public void BranchReconvergence_InferredJoinPolicy_IsWaitAllActive()
    {
        var spec = GraphFixtures.BranchReconvergence();
        var plan = PlanOf(Compile(spec, GraphMode.Dag));

        var join = NodePlanOf(plan, Find(spec, "j"));
        Assert.AreEqual(JoinPolicyKind.WaitAllActive, join.JoinPolicy,
            "a producer that is only conditionally reachable makes the join variable");
        Assert.AreEqual(0, join.Activation.Count,
            "the join's own incoming edges are unconditional");

        // 路由器出边是条件边：目标节点的入边掩码标记它。
        Assert.AreEqual(1, NodePlanOf(plan, Find(spec, "a")).Activation.Count);
        Assert.AreEqual(1, NodePlanOf(plan, Find(spec, "b")).Activation.Count);
    }

    [TestMethod]
    public void ConditionalActivation_InDagMode_TransitiveJoinIsWaitAllActive()
    {
        var spec = GraphFixtures.ConditionalActivation();
        var plan = PlanOf(Compile(spec, GraphMode.Dag));

        Assert.AreEqual(JoinPolicyKind.WaitAllActive, NodePlanOf(plan, Find(spec, "e")).JoinPolicy);
        Assert.AreEqual(0, NodePlanOf(plan, Find(spec, "c")).Activation.Count,
            "the mask marks conditional edges, not conditionally-reachable sources");
        Assert.AreEqual(0, NodePlanOf(plan, Find(spec, "e")).Activation.Count);
    }

    [TestMethod]
    public void JoinPolicyResolver_OverridesInference()
    {
        var spec = GraphFixtures.Diamond();
        var options = new CompilePlanOptions
        {
            RequestedMode = GraphMode.Dag,
            JoinPolicyResolver = (node, _) => node == Find(spec, "j")
                ? JoinPolicyKind.WaitAny
                : JoinPolicyKind.WaitAll,
        };

        var plan = PlanOf(Compile(spec, options));

        Assert.AreEqual(JoinPolicyKind.WaitAny, NodePlanOf(plan, Find(spec, "j")).JoinPolicy);
    }

    [TestMethod]
    public void ProvideJoinPolicySignal_OverridesInference()
    {
        var s = new ProbeNode("s");
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        var j = new JoinPolicyProbeNode("j") { Policy = JoinPolicyKind.WaitAny };
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(s, b);
        ProbeGraph.Wire(a, j);
        ProbeGraph.Wire(b, j);
        var spec = new GraphSpec("WaitAny", s, [s, a, b, j], [(s, a), (s, b), (a, j), (b, j)]);

        var plan = PlanOf(Compile(spec, GraphMode.Dag));

        Assert.AreEqual(JoinPolicyKind.WaitAny, NodePlanOf(plan, j).JoinPolicy);
    }

    [TestMethod]
    public void ProvideJoinPolicySignal_NotHandled_FallsBackToInference()
    {
        var s = new ProbeNode("s");
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        var j = new JoinPolicyProbeNode("j") { Handled = false };
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(s, b);
        ProbeGraph.Wire(a, j);
        ProbeGraph.Wire(b, j);
        var spec = new GraphSpec("DiamondSignalFallback", s, [s, a, b, j], [(s, a), (s, b), (a, j), (b, j)]);

        var plan = PlanOf(Compile(spec, GraphMode.Dag));

        Assert.AreEqual(JoinPolicyKind.WaitAll, NodePlanOf(plan, j).JoinPolicy);
    }

    [TestMethod]
    public void ActivationMask_IsEmptyForAnUnconditionalDiamond()
    {
        var spec = GraphFixtures.Diamond();
        var plan = PlanOf(Compile(spec, GraphMode.Dag));

        var join = NodePlanOf(plan, Find(spec, "j"));
        Assert.AreEqual(0, join.Activation.Count);
        Assert.IsFalse(join.Activation.Any);
    }

    [TestMethod]
    public void AutoMode_PnfjGraph_EmitsAPnfjPlan()
    {
        var spec = GraphFixtures.Diamond();
        var graph = Compile(spec, new CompilePlanOptions());
        var plan = PlanOf(graph);

        Assert.AreEqual(GraphMode.Pnfj, graph.Mode);
        Assert.AreEqual(GraphMode.Pnfj, plan.Mode);
        Assert.HasCount(4, plan.Nodes);
        Assert.HasCount(4, plan.Edges);
        Assert.AreEqual(
            GraphCapabilities.ForkJoin | GraphCapabilities.Checkpoint |
            GraphCapabilities.Redirect | GraphCapabilities.ParallelBranches,
            graph.Capabilities & (
                GraphCapabilities.ForkJoin | GraphCapabilities.Checkpoint |
                GraphCapabilities.Redirect | GraphCapabilities.ParallelBranches));
        Assert.IsTrue(graph.TryGetCompileInfo(spec.Start, out _), "the legacy identity table still works");
        Assert.IsTrue(graph.TryGetNodePlan(spec.Start, out _), "a PNFJ plan carries node plans");
    }

    [TestMethod]
    public void AutoMode_NonPnfjGraph_EmitsTheDetectedMode()
    {
        var spec = GraphFixtures.NestedBypass();
        var graph = Compile(spec, new CompilePlanOptions());
        var plan = PlanOf(graph);

        Assert.AreNotEqual(GraphMode.Pnfj, graph.Mode);
        Assert.AreEqual(GraphFixtures.Analyze(spec).Mode, graph.Mode);
        Assert.HasCount(8, plan.Edges);
    }

    [TestMethod]
    public void ExplicitGeneralMode_OnPnfjGraph_EmitsAPlan()
    {
        var spec = GraphFixtures.Diamond();
        var graph = Compile(spec, GraphMode.Dag);
        var plan = PlanOf(graph);

        Assert.AreEqual(GraphMode.Dag, graph.Mode, "an explicit general mode wins over the detected PNFJ shape");
        Assert.HasCount(4, plan.Nodes);
    }

    [TestMethod]
    public void ExplicitPnfj_OnNonPnfjGraph_IsRejected()
    {
        var exception = Assert.ThrowsExactly<WorkflowCompilationException>(
            () => Compile(GraphFixtures.Wheatstone(), new CompilePlanOptions { RequestedMode = GraphMode.Pnfj }));

        CollectionAssert.Contains(
            exception.Errors.Select(error => error.Code).ToArray(),
            PlanDiagnosticCodes.UnsupportedGraphShape);
    }

    [TestMethod]
    public void ExplicitSeriesParallel_OnNonSpGraph_IsRejected()
    {
        var exception = Assert.ThrowsExactly<WorkflowCompilationException>(
            () => Compile(GraphFixtures.Wheatstone(), new CompilePlanOptions { RequestedMode = GraphMode.SeriesParallel }));

        CollectionAssert.Contains(
            exception.Errors.Select(error => error.Code).ToArray(),
            PlanDiagnosticCodes.GraphNotSeriesParallel);
    }

    [TestMethod]
    public void ExplicitDag_OnCyclicGraph_IsRejected()
    {
        var exception = Assert.ThrowsExactly<WorkflowCompilationException>(
            () => Compile(GraphFixtures.Cycle(), new CompilePlanOptions { RequestedMode = GraphMode.Dag }));

        CollectionAssert.Contains(
            exception.Errors.Select(error => error.Code).ToArray(),
            PlanDiagnosticCodes.GraphContainsCycle);
    }

    [TestMethod]
    public void Cycle_InCyclicMode_EmitsLoopRegionAndBackEdge()
    {
        var spec = GraphFixtures.Cycle();
        var graph = Compile(spec, GraphMode.Cyclic);
        var plan = PlanOf(graph);

        Assert.AreEqual(GraphMode.Cyclic, graph.Mode);
        Assert.IsTrue(graph.Capabilities.HasFlag(GraphCapabilities.LoopRegions));
        Assert.IsTrue(graph.Capabilities.HasFlag(GraphCapabilities.Tokens));
        Assert.IsTrue(graph.Capabilities.HasFlag(GraphCapabilities.Redirect),
            "cyclic plans support arbitrary cross-region redirect");

        Assert.HasCount(1, plan.Loops);
        var loop = plan.Loops[0];
        Assert.AreSame(spec.Start, loop.Header);
        CollectionAssert.AreEquivalent(
            new[] { Find(spec, "a"), Find(spec, "b") }.Cast<INodeComponent>().ToArray(),
            loop.Body.ToArray());
        Assert.HasCount(1, loop.BackEdges);
        Assert.AreSame(Find(spec, "b"), loop.BackEdges[0].Sender);
        Assert.AreSame(Find(spec, "a"), loop.BackEdges[0].Receiver);
        Assert.IsTrue(loop.BackEdges[0].IsBackEdge);
        Assert.AreEqual(8, loop.MaxIterations, "the default loop cap is 8");
        Assert.AreEqual(LoopPolicyKind.While, loop.Policy);
        Assert.IsTrue(NodePlanOf(plan, spec.Start).IsLoopHeader);
    }

    [TestMethod]
    public void SelfLoop_InCyclicMode_EmitsSingleNodeRegion()
    {
        var spec = GraphFixtures.SelfLoop();
        var plan = PlanOf(Compile(spec, GraphMode.Cyclic));

        Assert.HasCount(1, plan.Loops);
        var loop = plan.Loops[0];
        CollectionAssert.AreEqual(
            new INodeComponent[] { Find(spec, "a") }, loop.Body.ToArray());
        Assert.HasCount(1, loop.BackEdges);
        Assert.AreSame(Find(spec, "a"), loop.BackEdges[0].Sender);
        Assert.AreSame(Find(spec, "a"), loop.BackEdges[0].Receiver);
    }

    [TestMethod]
    public void UnguardedCycle_WithoutFiniteBound_IsRejected()
    {
        var options = new CompilePlanOptions
        {
            RequestedMode = GraphMode.Cyclic,
            MaxLoopIterations = 0,
        };

        var exception = Assert.ThrowsExactly<WorkflowCompilationException>(
            () => Compile(GraphFixtures.Cycle(), options));

        CollectionAssert.Contains(
            exception.Errors.Select(error => error.Code).ToArray(),
            PlanDiagnosticCodes.UnboundedCycle);
    }

    [TestMethod]
    public void UnguardedCycle_WithAllowUnbounded_GetsAMandatoryFiniteBound()
    {
        var options = new CompilePlanOptions
        {
            RequestedMode = GraphMode.Cyclic,
            MaxLoopIterations = 0,
            AllowUnboundedCycles = true,
        };

        var plan = PlanOf(Compile(GraphFixtures.Cycle(), options));

        Assert.HasCount(1, plan.Loops);
        Assert.IsGreaterThan(0, plan.Loops[0].MaxIterations,
            "even an allowed unbounded cycle must carry a finite token limit");
    }

    [TestMethod]
    public void CyclicPlan_CarriesTokenLimitsInEveryRegion()
    {
        var plan = PlanOf(Compile(GraphFixtures.TerminatingLoop(), GraphMode.Cyclic));

        Assert.HasCount(1, plan.Loops);
        Assert.IsGreaterThan(0, plan.Loops[0].MaxIterations);
        Assert.IsTrue(plan.Edges.Any(edge => edge.IsBackEdge));
    }

    [TestMethod]
    public void GeneralPlan_FillsLegacyCompileBindings()
    {
        var spec = GraphFixtures.Diamond();
        var graph = Compile(spec, GraphMode.Dag);
        var join = Find(spec, "j");

        Assert.IsTrue(graph.TryGetCompileInfo(join, out var info));
        Assert.IsNotNull(info);
        Assert.AreEqual(3, info!.Order);
        Assert.IsNotNull(info.InputNodes);
        CollectionAssert.AreEquivalent(
            new[] { Find(spec, "a"), Find(spec, "b") }.Cast<INodeComponent>().ToArray(),
            info.InputNodes!.ToArray());
    }

    [TestMethod]
    public void PlanSegment_HoldsThePlanAndCompiledGraphDelegatesToIt()
    {
        var spec = GraphFixtures.Diamond();
        var graph = Compile(spec, GraphMode.Dag);
        var segment = (PlanSegment)graph.Entries[0];

        Assert.IsNotNull(segment.Plan);
        var node = Find(spec, "a");
        Assert.IsTrue(graph.TryGetNodePlan(node, out var fromGraph));
        Assert.AreSame(NodePlanOf(segment.Plan!, node), fromGraph);
    }

    [TestMethod]
    public void TopologicalOrder_IsStableAcrossCompiles()
    {
        var spec = GraphFixtures.NestedBypass();
        var first = PlanOf(Compile(spec, GraphMode.Dag));
        var second = PlanOf(Compile(spec, GraphMode.Dag));

        CollectionAssert.AreEqual(first.Nodes.ToArray(), second.Nodes.ToArray());
        CollectionAssert.AreEqual(
            first.Edges.Select(edge => edge.Key).ToArray(),
            second.Edges.Select(edge => edge.Key).ToArray());
    }

    [TestMethod]
    public void EdgeConservation_AllFixtures_InGeneralMode()
    {
        foreach (var spec in GraphFixtures.All())
        {
            var analysis = GraphFixtures.Analyze(spec);
            var mode = analysis.Mode == GraphMode.Cyclic ? GraphMode.Cyclic : GraphMode.Dag;
            var plan = PlanOf(Compile(spec, mode));
            var reachable = GraphFixtures.Reachable(spec);

            Assert.HasCount(reachable.Nodes.Count, plan.Nodes, spec.Name + ": node count");
            foreach (var node in reachable.Nodes)
                Assert.IsTrue(plan.Nodes.Contains(node), spec.Name + ": missing node " + node);

            var planPairs = PlanEdgePairs(plan);
            Assert.HasCount(reachable.Edges.Count, planPairs, spec.Name + ": edge count");
            foreach (var edge in reachable.Edges)
                Assert.IsTrue(planPairs.Contains(edge),
                    spec.Name + ": dropped edge " + edge.Item1 + "->" + edge.Item2);
        }
    }

    [TestMethod]
    public void TerminalRole_MultiEntryCone_CompilesInDagMode()
    {
        var spec = GraphFixtures.Diamond();
        var graph = ((IPlanCompiler)new CompilerViewModel()).CompileAsync(
            new CompilePlanRequest(
                Find(spec, "j"),
                CompileRole.Terminal,
                new CompilePlanOptions { RequestedMode = GraphMode.Dag }))
            .GetAwaiter()
            .GetResult();

        var plan = PlanOf(graph);
        Assert.AreEqual(GraphMode.Dag, graph.Mode);
        Assert.HasCount(4, plan.Nodes);
        Assert.HasCount(4, plan.Edges);
    }

    [TestMethod]
    public void CompilePlanAsync_Nodes_WithDagMode_ReturnsAPlan()
    {
        var s = new EntryProbeNode("s");
        var a = new ProbeNode("a");
        ProbeGraph.Wire(s, a);
        var tree = new StubTree();
        s.Parent = tree;
        s.OpenEntryPoint();

        var graphs = WorkflowEngine.CompilePlanAsync(
            new INodeComponent[] { s },
            new CompilePlanOptions { RequestedMode = GraphMode.Dag })
            .GetAwaiter()
            .GetResult();

        Assert.HasCount(1, graphs);
        Assert.AreEqual(GraphMode.Dag, graphs[0].Mode);
        Assert.HasCount(2, PlanOf(graphs[0]).Nodes);
    }

    [TestMethod]
    public void CompilePlanAsync_Tree_WithAutoMode_EmitsAPnfjPlan()
    {
        var s = new EntryProbeNode("s");
        var a = new ProbeNode("a");
        ProbeGraph.Wire(s, a);
        var tree = new StubTree();
        s.Parent = tree;
        s.OpenEntryPoint();

        var graphs = WorkflowEngine.CompilePlanAsync(tree).GetAwaiter().GetResult();

        Assert.HasCount(1, graphs);
        Assert.AreEqual(GraphMode.Pnfj, graphs[0].Mode);
        Assert.HasCount(1, graphs[0].Entries.OfType<PlanSegment>());
    }

    private sealed class JoinPolicyProbeNode : ProbeNode
    {
        public JoinPolicyKind Policy { get; set; } = JoinPolicyKind.WaitAny;

        public bool Handled { get; set; } = true;

        public JoinPolicyProbeNode(string? name = null) : base(name)
        {
        }

        public override async Task<EngineSignalResult> HandleEngineSignalAsync(
            EngineSignalContext context, CancellationToken ct)
        {
            if (context.Signal is ProvideJoinPolicySignal)
            {
                return Handled
                    ? EngineSignalResult.Ok<JoinPolicyKind?>(Policy)
                    : EngineSignalResult.NotHandled;
            }

            return await base.HandleEngineSignalAsync(context, ct).ConfigureAwait(false);
        }
    }

    private sealed class EntryProbeNode : ProbeNode, ICompileEntryPoint
    {
        public EntryProbeNode(string? name = null) : base(name)
        {
        }
    }
}
