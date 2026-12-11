using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 1 of the one-pipeline refactor: the plan compiler emits a plan for every mode (PNFJ included), the facade
/// exposes one request-based compile call, and a Terminal cone over a cycle is rejected instead of producing a
/// partial plan.
/// </summary>
[TestClass]
public class OnePipelineCompileTests
{
    private static CompiledGraph CompilePlan(GraphSpec spec, WorkflowCompileOptions? options = null)
        => ((IPlanCompiler)new CompilerViewModel()).CompileAsync(
            new CompilePlanRequest(spec.Start, CompileRole.Root, options ?? new WorkflowCompileOptions()))
            .GetAwaiter()
            .GetResult();

    private static CompiledGraph CompileTerminal(
        ProbeNodeBase target, WorkflowCompileOptions? options = null)
        => ((IPlanCompiler)new CompilerViewModel()).CompileAsync(
            new CompilePlanRequest(target, CompileRole.Terminal, options ?? new WorkflowCompileOptions()))
            .GetAwaiter()
            .GetResult();

    private static ProbeNodeBase Find(GraphSpec spec, string name)
        => spec.Nodes.Single(node => node.ToString() == name);

    [TestMethod]
    public void PnfjMode_EmitsAPlanWithPnfjCapabilities()
    {
        var spec = GraphFixtures.Diamond();
        var graph = CompilePlan(spec, new WorkflowCompileOptions { RequestedMode = GraphMode.Pnfj });
        var plan = PlanRuntimeHarness.PlanOf(graph);

        Assert.AreEqual(GraphMode.Pnfj, graph.Mode);
        Assert.AreEqual(GraphMode.Pnfj, plan.Mode);
        Assert.HasCount(4, plan.Nodes);
        Assert.HasCount(4, plan.Edges);
        Assert.IsTrue(graph.Capabilities.HasFlag(GraphCapabilities.ForkJoin));
        Assert.IsTrue(graph.Capabilities.HasFlag(GraphCapabilities.Checkpoint));
        Assert.IsTrue(graph.Capabilities.HasFlag(GraphCapabilities.Redirect));
        Assert.IsTrue(graph.Capabilities.HasFlag(GraphCapabilities.ParallelBranches));
    }

    [TestMethod]
    public void AutoMode_PnfjGraph_EmitsAPlanInsteadOfAStructuredTree()
    {
        var spec = GraphFixtures.Diamond();
        var graph = CompilePlan(spec);
        var plan = PlanRuntimeHarness.PlanOf(graph);

        Assert.AreEqual(GraphMode.Pnfj, graph.Mode);
        Assert.AreSame(plan, graph.Plan, "the plan is the graph's content");
        Assert.HasCount(4, plan.Nodes);
    }

    [TestMethod]
    public void Terminal_PnfjCone_EmitsAPlanAndReachesTheTarget()
    {
        var spec = GraphFixtures.Linear();
        var target = (ProbeNodeBase)Find(spec, "d");
        spec.Start.Handler = (_, _) => "A";
        Find(spec, "c").Handler = (_, _) => "C";
        target.Handler = (_, _) => "D";

        var graph = CompileTerminal(target);
        var plan = PlanRuntimeHarness.PlanOf(graph);
        Assert.AreEqual(GraphMode.Pnfj, graph.Mode);
        Assert.HasCount(3, plan.Nodes);

        var context = new RuntimeContext { Target = target };
        new RuntimeEngine().RunAsync(graph, context, CancellationToken.None).GetAwaiter().GetResult();

        Assert.AreEqual("Completed", context.Status);
        Assert.IsTrue(context.TargetReached, "the target must be reached by the terminal plan");
        Assert.AreEqual("D", context.Result);
    }

    [TestMethod]
    public void Terminal_SeriesParallelCone_EmitsAPlan()
    {
        var spec = GraphFixtures.SpNestedBypass();
        var target = (ProbeNodeBase)Find(spec, "d");

        var graph = CompileTerminal(target, new WorkflowCompileOptions { RequestedMode = GraphMode.SeriesParallel });
        var plan = PlanRuntimeHarness.PlanOf(graph);

        Assert.AreEqual(GraphMode.SeriesParallel, graph.Mode);
        Assert.AreEqual(GraphMode.SeriesParallel, plan.Mode);
        Assert.HasCount(5, plan.Nodes);
    }

    [TestMethod]
    public void Terminal_DagCone_EmitsAPlan()
    {
        var spec = GraphFixtures.NestedBypass();
        var target = (ProbeNodeBase)Find(spec, "f");

        var graph = CompileTerminal(target, new WorkflowCompileOptions { RequestedMode = GraphMode.Dag });
        var plan = PlanRuntimeHarness.PlanOf(graph);

        Assert.AreEqual(GraphMode.Dag, graph.Mode);
        Assert.AreEqual(GraphMode.Dag, plan.Mode);
        Assert.HasCount(7, plan.Nodes, "the cone reaches every ancestor of the target");
    }

    [TestMethod]
    public void Terminal_CyclicCone_IsRejectedWithUnsupportedCompileRole()
    {
        var spec = GraphFixtures.Cycle();
        var target = (ProbeNodeBase)Find(spec, "b");

        var exception = Assert.ThrowsExactly<WorkflowCompilationException>(() => CompileTerminal(target));

        Assert.IsTrue(
            exception.Errors.Any(error => error.Code == PlanDiagnosticCodes.UnsupportedCompileRole),
            "a cyclic terminal must report UnsupportedCompileRole");
        Assert.IsTrue(
            exception.Errors.Any(error => error.Message.Contains("cyclic", StringComparison.OrdinalIgnoreCase)),
            "the diagnostic must say the ancestor cone is cyclic");
    }

    [TestMethod]
    public void MaxLoopIterations_DefaultsToEight()
    {
        var plan = PlanRuntimeHarness.PlanOf(
            PlanRuntimeHarness.Compile(GraphFixtures.TerminatingLoop(), GraphMode.Cyclic));

        Assert.HasCount(1, plan.Loops);
        Assert.AreEqual(8, plan.Loops[0].MaxIterations);
    }

    [TestMethod]
    public void LoopPolicyResolver_WithDefaultOptions_DoesNotRaiseTheCompileCap()
    {
        var options = new WorkflowCompileOptions
        {
            RequestedMode = GraphMode.Cyclic,
            LoopPolicyResolver = _ => new LoopPolicyOptions(),
        };

        var plan = PlanRuntimeHarness.PlanOf(
            PlanRuntimeHarness.Compile(GraphFixtures.TerminatingLoop(), options));

        Assert.HasCount(1, plan.Loops);
        Assert.AreEqual(8, plan.Loops[0].MaxIterations, "a default LoopPolicyOptions falls back to the compile option");
    }

    [TestMethod]
    public void LoopPolicyResolver_WithAnExplicitCap_OverridesTheCompileCap()
    {
        var options = new WorkflowCompileOptions
        {
            RequestedMode = GraphMode.Cyclic,
            LoopPolicyResolver = _ => new LoopPolicyOptions(MaxIterations: 5),
        };

        var plan = PlanRuntimeHarness.PlanOf(
            PlanRuntimeHarness.Compile(GraphFixtures.TerminatingLoop(), options));

        Assert.AreEqual(5, plan.Loops[0].MaxIterations);
    }

    [TestMethod]
    public async Task UnifiedFacade_CancellationInsideTheCompiler_IsNotWrapped()
    {
        var spec = GraphFixtures.Cycle();
        spec.Start.Parent = new StubTree();
        var options = new WorkflowCompileOptions
        {
            LoopPolicyResolver = _ => throw new OperationCanceledException("the compile was cancelled"),
        };

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => WorkflowEngine.CompileAsync(
                WorkflowCompileRequest.ForNode(spec.Start, CompileRole.Root, options),
                CancellationToken.None));
    }

    [TestMethod]
    public async Task UnifiedFacade_TerminalRoleOnATree_IsRejected()
    {
        var entry = new EntryProbeNode("s");
        var a = new ProbeNode("a");
        ProbeGraph.Wire(entry, a);
        var tree = new StubTree();
        entry.Parent = tree;
        entry.OpenEntryPoint();
        var request = WorkflowCompileRequest.ForTree(tree) with { Role = CompileRole.Terminal };

        var error = await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => WorkflowEngine.CompileAsync(request, CancellationToken.None));

        StringAssert.Contains(error.Message, "single Node");
    }

    [TestMethod]
    public async Task UnifiedFacade_Tree_CompilesPlanBearingGraphs()
    {
        var entry = new EntryProbeNode("s");
        var a = new ProbeNode("a");
        ProbeGraph.Wire(entry, a);
        var tree = new StubTree();
        entry.Parent = tree;
        entry.OpenEntryPoint();

        var graphs = await WorkflowEngine.CompileAsync(
            WorkflowCompileRequest.ForTree(tree), CancellationToken.None);

        Assert.HasCount(1, graphs);
        Assert.AreEqual(GraphMode.Pnfj, graphs[0].Mode);
        Assert.IsNotNull(graphs[0].Plan);
    }

    [TestMethod]
    public async Task UnifiedFacade_Nodes_CompilesPlanBearingGraphs()
    {
        var entry = new EntryProbeNode("s");
        var a = new ProbeNode("a");
        ProbeGraph.Wire(entry, a);
        var tree = new StubTree();
        entry.Parent = tree;
        entry.OpenEntryPoint();

        var graphs = await WorkflowEngine.CompileAsync(
            WorkflowCompileRequest.ForNodes(new INodeComponent[] { entry }, new WorkflowCompileOptions
            {
                RequestedMode = GraphMode.Dag,
            }),
            CancellationToken.None);

        Assert.HasCount(1, graphs);
        Assert.AreEqual(GraphMode.Dag, graphs[0].Mode);
        Assert.IsNotNull(graphs[0].Plan);
    }

    [TestMethod]
    public async Task UnifiedFacade_NodeWithTerminalRole_EmitsAPlan()
    {
        var s = new ProbeNode("s");
        var a = new ProbeNode("a");
        ProbeGraph.Wire(s, a);
        var tree = new StubTree();
        a.Parent = tree;

        var graphs = await WorkflowEngine.CompileAsync(
            a, CompileRole.Terminal, mode: null, options: null, ct: CancellationToken.None);

        Assert.HasCount(1, graphs);
        var plan = PlanRuntimeHarness.PlanOf(graphs[0]);
        Assert.HasCount(2, plan.Nodes);
        Assert.AreEqual(a, plan.Nodes[plan.Nodes.Count - 1], "the terminal is the last planned node");
    }

    [TestMethod]
    public async Task PnfjPlan_RunsThroughTheWorkflowEngineFacade()
    {
        var spec = GraphFixtures.Linear();
        spec.Start.Handler = (_, _) => "A";
        Find(spec, "c").Handler = (_, _) => "C";
        Find(spec, "d").Handler = (_, _) => "D";

        var graph = CompilePlan(spec, new WorkflowCompileOptions { RequestedMode = GraphMode.Pnfj });
        using var run = WorkflowEngine.CreateRun();
        await WorkflowEngine.RunAsync(graph, run, CancellationToken.None);

        Assert.AreEqual("Completed", run.Context.Status);
        Assert.AreEqual("D", run.Context.Result);
    }

    [TestMethod]
    public async Task PnfjPlan_RunsThroughTheRuntimeEngine()
    {
        var spec = GraphFixtures.Linear();
        spec.Start.Handler = (_, _) => "A";
        Find(spec, "c").Handler = (_, _) => "C";
        Find(spec, "d").Handler = (_, _) => "D";

        var graph = CompilePlan(spec, new WorkflowCompileOptions { RequestedMode = GraphMode.Pnfj });
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual("Completed", context.Status);
        Assert.AreEqual("D", context.Result);
    }

    private sealed class EntryProbeNode : ProbeNode, ICompileEntryPoint
    {
        public EntryProbeNode(string? name = null) : base(name)
        {
        }
    }
}
