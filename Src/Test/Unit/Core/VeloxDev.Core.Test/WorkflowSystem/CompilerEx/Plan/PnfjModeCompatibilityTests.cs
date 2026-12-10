using System;
using System.Collections.Generic;
using System.Linq;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// The P0 contract: the structured (PNFJ) compiler either produces the whole accepted graph or throws with a
/// diagnostic that names the offending edge. It must never return a graph that silently omits a reachable edge.
/// </summary>
[TestClass]
public class PnfjModeCompatibilityTests
{
    private static string[] CompileErrorCodes(GraphSpec spec)
    {
        var exception = Assert.ThrowsExactly<WorkflowCompilationException>(
            () => ProbeGraph.Compile(spec.Start));
        Assert.IsNotEmpty(exception.Errors, "a rejected compile must explain itself");
        return exception.Errors.Select(e => e.Code).ToArray();
    }

    private static string CompileErrorMessage(GraphSpec spec)
    {
        var exception = Assert.ThrowsExactly<WorkflowCompilationException>(
            () => ProbeGraph.Compile(spec.Start));
        Assert.IsNotEmpty(exception.Errors);
        return string.Join("\n", exception.Errors.Select(e => e.Message));
    }

    [TestMethod]
    public void Diamond_InPnfjMode_StillCompilesWithSameSegmentOrders()
    {
        var spec = GraphFixtures.Diamond();
        var graph = ProbeGraph.Compile(spec.Start);

        Assert.AreEqual(GraphMode.Pnfj, graph.Mode);
        Assert.HasCount(3, graph.Entries, "Chain, Parallel, Chain");

        var head = ProbeGraph.AsChain(graph.Entries[0]);
        var parallel = ProbeGraph.AsParallel(graph.Entries[1]);
        var tail = ProbeGraph.AsChain(graph.Entries[2]);

        Assert.IsNotNull(head);
        Assert.IsNotNull(parallel);
        Assert.IsNotNull(tail);
        Assert.HasCount(1, head!.Nodes);
        Assert.HasCount(2, parallel!.Branches);
        Assert.HasCount(1, tail!.Nodes);
        Assert.AreSame(spec.Start, head.Nodes[0], "the head chain starts at the entry");
        Assert.AreEqual(0, AssertOrder(graph, spec.Start), "the entry keeps Order 0");
    }

    [TestMethod]
    public void NestedAfterJoin_InPnfjMode_StillCompilesWithSameSegmentOrders()
    {
        var spec = GraphFixtures.NestedAfterJoin();
        var graph = ProbeGraph.Compile(spec.Start);

        Assert.AreEqual(GraphMode.Pnfj, graph.Mode);
        Assert.HasCount(5, graph.Entries, "Chain, Parallel, Chain, Parallel, Chain");
        Assert.IsNotNull(ProbeGraph.AsChain(graph.Entries[0]));
        Assert.IsNotNull(ProbeGraph.AsParallel(graph.Entries[1]));
        Assert.IsNotNull(ProbeGraph.AsChain(graph.Entries[2]));
        Assert.IsNotNull(ProbeGraph.AsParallel(graph.Entries[3]));
        Assert.IsNotNull(ProbeGraph.AsChain(graph.Entries[4]));
    }

    [TestMethod]
    public void NestedBypass_InPnfjMode_ThrowsUnsupportedGraphShape_NamingTheDroppedEdge()
    {
        var codes = CompileErrorCodes(GraphFixtures.NestedBypass());
        CollectionAssert.Contains(codes, PlanDiagnosticCodes.UnsupportedGraphShape);

        var message = CompileErrorMessage(GraphFixtures.NestedBypass());
        StringAssert.Contains(message, "c->f", "the diagnostic must name the direct edge the old compiler dropped");
    }

    [TestMethod]
    public void Wheatstone_InPnfjMode_ThrowsUnsupportedGraphShape_NamingBridgeEdge()
    {
        var codes = CompileErrorCodes(GraphFixtures.Wheatstone());
        CollectionAssert.Contains(codes, PlanDiagnosticCodes.UnsupportedGraphShape);

        var message = CompileErrorMessage(GraphFixtures.Wheatstone());
        StringAssert.Contains(message, "c->b", "the diagnostic must name the bridge edge");
    }

    [TestMethod]
    public void CrossEdge_InPnfjMode_ThrowsUnsupportedGraphShape_NamingAToD()
    {
        var codes = CompileErrorCodes(GraphFixtures.CrossEdge());
        CollectionAssert.Contains(codes, PlanDiagnosticCodes.UnsupportedGraphShape);

        var message = CompileErrorMessage(GraphFixtures.CrossEdge());
        StringAssert.Contains(message, "a->d", "the cross edge is the offending one");
    }

    [TestMethod]
    public void Cycle_InPnfjMode_ThrowsGraphContainsCycle()
    {
        var codes = CompileErrorCodes(GraphFixtures.Cycle());
        CollectionAssert.Contains(codes, PlanDiagnosticCodes.GraphContainsCycle);

        var message = CompileErrorMessage(GraphFixtures.Cycle());
        StringAssert.Contains(message, "b->a", "the cycle-closing edge should be named");
    }

    [TestMethod]
    public void SelfLoop_InPnfjMode_ThrowsGraphContainsCycle()
    {
        var codes = CompileErrorCodes(GraphFixtures.SelfLoop());
        CollectionAssert.Contains(codes, PlanDiagnosticCodes.GraphContainsCycle);

        var message = CompileErrorMessage(GraphFixtures.SelfLoop());
        StringAssert.Contains(message, "a->a", "the self-loop should be named");
    }

    [TestMethod]
    public void NoSilentTruncation_AnyFixture_EitherKeepsEveryReachableNodeAndEdge_OrThrowsExplicitDiagnostic()
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            PlanDiagnosticCodes.UnsupportedGraphShape,
            PlanDiagnosticCodes.GraphContainsCycle,
            PlanDiagnosticCodes.GraphNotPnfj,
        };

        foreach (var spec in GraphFixtures.All())
        {
            var reachable = GraphFixtures.Reachable(spec);

            CompiledGraph graph;
            try
            {
                graph = ProbeGraph.Compile(spec.Start);
            }
            catch (WorkflowCompilationException exception)
            {
                Assert.IsNotEmpty(exception.Errors, spec.Name + ": a rejection must carry errors");
                foreach (var error in exception.Errors)
                {
                    Assert.IsTrue(allowed.Contains(error.Code),
                        spec.Name + ": unexpected diagnostic code '" + error.Code + "'");
                }
                continue;
            }

            var compiled = new HashSet<INodeComponent>(
                GraphFixtures.CompiledNodes(graph),
                VeloxDev.WorkflowSystem.StandardEx.WorkflowReferenceEqualityComparer<INodeComponent>.Instance);

            Assert.AreEqual(reachable.Nodes.Count, compiled.Count,
                spec.Name + ": compiled node count must equal the reachable set");
            foreach (var node in reachable.Nodes)
                Assert.IsTrue(compiled.Contains(node), spec.Name + ": missing reachable node " + node);

            // 编译成功时分析器应判定为 PNFJ，且拓扑里保留每一条可达边。
            var analysis = GraphFixtures.Analyze(spec);
            Assert.AreEqual(GraphMode.Pnfj, analysis.Mode, spec.Name);
            Assert.IsFalse(analysis.HasErrors, spec.Name);

            var topologyEdges = new HashSet<(INodeComponent, INodeComponent)>();
            foreach (var edge in analysis.Topology.Edges)
                topologyEdges.Add((edge.Sender, edge.Receiver));

            foreach (var edge in reachable.Edges)
                Assert.IsTrue(topologyEdges.Contains(edge),
                    spec.Name + ": the topology dropped reachable edge " + edge.Item1 + "->" + edge.Item2);
        }
    }

    private static int AssertOrder(CompiledGraph graph, INodeComponent node)
    {
        Assert.IsTrue(graph.TryGetCompileInfo(node, out var info));
        return info!.Order;
    }
}
