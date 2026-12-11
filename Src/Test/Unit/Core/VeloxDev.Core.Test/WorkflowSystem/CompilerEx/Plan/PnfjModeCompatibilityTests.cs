using System;
using System.Collections.Generic;
using System.Linq;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Requested-PNFJ diagnostics: a graph that is not PNFJ is rejected with a diagnostic naming the offending edge,
/// never silently truncated. Accepted PNFJ graphs emit a plan that keeps every reachable node and edge.
/// </summary>
[TestClass]
public class PnfjModeCompatibilityTests
{
    private static readonly WorkflowCompileOptions Pnfj =
        new() { RequestedMode = GraphMode.Pnfj };

    private static CompiledGraph Compile(GraphSpec spec)
        => ((IPlanCompiler)new CompilerViewModel()).CompileAsync(
            new CompilePlanRequest(spec.Start, CompileRole.Root, Pnfj)).GetAwaiter().GetResult();

    private static string[] CompileErrorCodes(GraphSpec spec)
    {
        var exception = Assert.ThrowsExactly<WorkflowCompilationException>(() => Compile(spec));
        Assert.IsNotEmpty(exception.Errors, "a rejected compile must explain itself");
        return exception.Errors.Select(e => e.Code).ToArray();
    }

    private static string CompileErrorMessage(GraphSpec spec)
    {
        var exception = Assert.ThrowsExactly<WorkflowCompilationException>(() => Compile(spec));
        Assert.IsNotEmpty(exception.Errors);
        return string.Join("\n", exception.Errors.Select(e => e.Message));
    }

    [TestMethod]
    public void Diamond_InPnfjMode_CompilesAPlanWithEveryNodeAndEdge()
    {
        var spec = GraphFixtures.Diamond();
        var graph = Compile(spec);

        Assert.AreEqual(GraphMode.Pnfj, graph.Mode);
        Assert.IsNotNull(graph.Plan);
        Assert.HasCount(4, graph.Plan!.Nodes);
        Assert.HasCount(4, graph.Plan.Edges);
        Assert.AreEqual(0, AssertOrder(graph, spec.Start), "the entry keeps Order 0");
    }

    [TestMethod]
    public void NestedAfterJoin_InPnfjMode_CompilesAPlan()
    {
        var spec = GraphFixtures.NestedAfterJoin();
        var graph = Compile(spec);
        var reachable = GraphFixtures.Reachable(spec);

        Assert.AreEqual(GraphMode.Pnfj, graph.Mode);
        Assert.IsNotNull(graph.Plan);
        Assert.HasCount(reachable.Nodes.Count, graph.Plan!.Nodes);
        Assert.HasCount(reachable.Edges.Count, graph.Plan.Edges);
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
                graph = Compile(spec);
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

            Assert.IsNotNull(graph.Plan, spec.Name);
            var compiled = new HashSet<INodeComponent>(
                graph.Plan!.Nodes,
                VeloxDev.WorkflowSystem.StandardEx.WorkflowReferenceEqualityComparer<INodeComponent>.Instance);

            Assert.AreEqual(reachable.Nodes.Count, compiled.Count,
                spec.Name + ": compiled node count must equal the reachable set");
            foreach (var node in reachable.Nodes)
                Assert.IsTrue(compiled.Contains(node), spec.Name + ": missing reachable node " + node);

            Assert.AreEqual(reachable.Edges.Count, graph.Plan.Edges.Count,
                spec.Name + ": the plan must keep every reachable edge");
        }
    }

    private static int AssertOrder(CompiledGraph graph, INodeComponent node)
    {
        Assert.IsTrue(graph.TryGetCompileInfo(node, out var info));
        return info!.Order;
    }
}
