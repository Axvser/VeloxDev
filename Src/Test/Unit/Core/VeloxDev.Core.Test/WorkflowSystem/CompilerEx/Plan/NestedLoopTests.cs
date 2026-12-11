using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 1: nested loop regions. The compiler builds a natural-loop forest per cyclic component; the executor
/// drives each region recursively, so an inner loop's counter is independent of its outer loop's and a shared
/// return path is published once per outer iteration.
/// </summary>
[TestClass]
public class NestedLoopTests
{
    private static CompilePlanOptions Cyclic(int maxIterations = 1000)
        => new() { RequestedMode = GraphMode.Cyclic, DefaultMaxLoopIterations = maxIterations };

    private static int IterationOf(ITaskContext ctx)
        => ctx.Input.Count > 0 ? ctx.Input.Arrivals[0].Iteration : -1;

    private static ProbeNodeBase Node(GraphSpec spec, string name)
        => (ProbeNodeBase)PlanRuntimeHarness.Find(spec, name);

    // outer = 外层轮数，inner = 每个外层轮次里内层轮数。回边守卫读取节点自己的业务输出：
    // innerBody 返回它收到的内层迭代号，afterInner 返回跨外层轮次累计的调用次数。
    private static (GraphSpec Spec, CompiledGraph Graph) Nested(int outer, int inner)
    {
        var spec = GraphFixtures.NestedLoops();
        foreach (var node in spec.Nodes) node.Handler = (_, _) => node.ToString();

        var innerBody = Node(spec, "innerBody");
        innerBody.Handler = (ctx, _) => IterationOf(ctx);
        innerBody.AccessGate = access => Convert.ToInt32(access.Value ?? 0) < inner - 1;

        var calls = 0;
        var afterInner = Node(spec, "afterInner");
        afterInner.Handler = (_, _) => ++calls;
        afterInner.AccessGate = access => Convert.ToInt32(access.Value ?? 0) < outer;

        return (spec, PlanRuntimeHarness.Compile(spec, Cyclic()));
    }

    private static (GraphSpec Spec, CompiledGraph Graph) NestedJoin(int outer, int inner)
    {
        var spec = GraphFixtures.NestedLoopsWithJoin();
        foreach (var node in spec.Nodes) node.Handler = (_, _) => node.ToString();

        // 路由器的运行期载荷必须非空，Selection 才会被采用；编译期载荷为 null，两条分支都会保留。
        Node(spec, "router").Handler = (_, _) => "R";
        var calls = 0;
        var afterInner = Node(spec, "afterInner");
        afterInner.Handler = (_, _) => ++calls;
        afterInner.AccessGate = access => Convert.ToInt32(access.Value ?? 0) < outer;

        var join = Node(spec, "join");
        join.Handler = (ctx, _) => IterationOf(ctx);
        join.AccessGate = access => Convert.ToInt32(access.Value ?? 0) < inner - 1;

        return (spec, PlanRuntimeHarness.Compile(spec, Cyclic()));
    }

    [TestMethod]
    public void LoopForest_ComputesParentDepthAndLoopPath()
    {
        var (spec, graph) = Nested(outer: 2, inner: 2);
        var plan = PlanRuntimeHarness.PlanOf(graph);

        Assert.HasCount(2, plan.Loops);
        var outer = plan.Loops.Single(region => region.ParentId == -1);
        var inner = plan.Loops.Single(region => region.ParentId == outer.Id);
        Assert.AreEqual(0, outer.Depth);
        Assert.AreEqual(1, inner.Depth);
        CollectionAssert.AreEqual(
            new[] { inner.Id }, inner.BackEdges.Select(edge => edge.LoopRegionId).Distinct().ToArray());
        CollectionAssert.AreEqual(
            new[] { outer.Id }, outer.BackEdges.Select(edge => edge.LoopRegionId).Distinct().ToArray());

        var innerHead = PlanRuntimeHarness.NodePlanOf(graph, PlanRuntimeHarness.Find(spec, "innerHead"));
        CollectionAssert.AreEqual(new[] { outer.Id, inner.Id }, innerHead.LoopPath.ToArray());
        Assert.AreEqual(inner.Id, innerHead.InnermostLoopRegionId);
        Assert.AreEqual(inner.Id, innerHead.LoopHeaderRegionId);
        Assert.AreEqual(2, innerHead.LoopDepth);
        Assert.IsTrue(innerHead.IsLoopHeader);

        var mid = PlanRuntimeHarness.NodePlanOf(graph, PlanRuntimeHarness.Find(spec, "mid"));
        CollectionAssert.AreEqual(new[] { outer.Id }, mid.LoopPath.ToArray());
        Assert.AreEqual(outer.Id, mid.InnermostLoopRegionId);
        Assert.AreEqual(-1, mid.LoopHeaderRegionId);
        Assert.AreEqual(1, mid.LoopDepth);

        var start = PlanRuntimeHarness.NodePlanOf(graph, PlanRuntimeHarness.Find(spec, "s"));
        Assert.IsEmpty(start.LoopPath);
        Assert.AreEqual(-1, start.InnermostLoopRegionId);
        Assert.AreEqual(0, start.LoopDepth);

        var innerBack = plan.Edges.Single(edge => edge.IsBackEdge &&
                                                  ReferenceEquals(edge.Sender, PlanRuntimeHarness.Find(spec, "innerBody")));
        Assert.AreEqual(inner.Id, innerBack.LoopRegionId);
        var outerBack = plan.Edges.Single(edge => edge.IsBackEdge &&
                                                  ReferenceEquals(edge.Sender, PlanRuntimeHarness.Find(spec, "afterInner")));
        Assert.AreEqual(outer.Id, outerBack.LoopRegionId);

        var innerForward = plan.Edges.Single(edge =>
            ReferenceEquals(edge.Sender, PlanRuntimeHarness.Find(spec, "innerHead")) &&
            ReferenceEquals(edge.Receiver, PlanRuntimeHarness.Find(spec, "innerBody")));
        Assert.AreEqual(inner.Id, innerForward.LoopRegionId, "both endpoints are in the inner loop");
        var outerForward = plan.Edges.Single(edge =>
            ReferenceEquals(edge.Sender, PlanRuntimeHarness.Find(spec, "mid")) &&
            ReferenceEquals(edge.Receiver, PlanRuntimeHarness.Find(spec, "innerHead")));
        Assert.AreEqual(outer.Id, outerForward.LoopRegionId, "the innermost common region is the outer loop");
    }

    [TestMethod]
    public async Task NestedLoops_InnerIteratesWithinEachOuterIteration()
    {
        var spec = GraphFixtures.NestedLoops();
        foreach (var node in spec.Nodes) node.Handler = (_, _) => node.ToString();

        var seen = new List<int>();
        var innerBody = Node(spec, "innerBody");
        innerBody.Handler = (ctx, _) =>
        {
            var iteration = IterationOf(ctx);
            seen.Add(iteration);
            return iteration;
        };
        innerBody.AccessGate = access => Convert.ToInt32(access.Value ?? 0) < 1;

        var calls = 0;
        var afterInner = Node(spec, "afterInner");
        afterInner.Handler = (_, _) => ++calls;
        afterInner.AccessGate = access => Convert.ToInt32(access.Value ?? 0) < 2;

        var graph = PlanRuntimeHarness.Compile(spec, Cyclic());
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        CollectionAssert.AreEqual(new[] { 0, 1, 0, 1 }, seen,
            "the inner iteration restarts at zero for every outer iteration");
    }

    [TestMethod]
    public async Task NestedLoops_InnerAndOuterCountersAreIndependent()
    {
        var (spec, graph) = Nested(outer: 2, inner: 2);
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, Node(spec, "s").Calls);
        Assert.HasCount(2, Node(spec, "outerHead").Calls, "the outer header runs once per outer iteration");
        Assert.HasCount(2, Node(spec, "mid").Calls);
        Assert.HasCount(4, Node(spec, "innerHead").Calls, "the inner header runs twice in each outer iteration");
        Assert.HasCount(4, Node(spec, "innerBody").Calls);
        Assert.HasCount(2, Node(spec, "afterInner").Calls);
        Assert.HasCount(1, Node(spec, "out").Calls);
    }

    [TestMethod]
    public async Task NestedLoops_InnerExitPublishesOncePerOuterIteration()
    {
        var (spec, graph) = Nested(outer: 2, inner: 3);
        await PlanRuntimeHarness.RunAsync(graph);

        Assert.HasCount(6, Node(spec, "innerBody").Calls, "three inner iterations in each of two outer iterations");
        Assert.HasCount(2, Node(spec, "afterInner").Calls,
            "the outer-body node after the inner loop runs once per outer iteration, not once per inner iteration");
        Assert.HasCount(2, Node(spec, "outerHead").Calls);
    }

    [TestMethod]
    public async Task NestedLoops_SharedReturnPath_DoesNotDoubleCount()
    {
        var (spec, graph) = Nested(outer: 3, inner: 2);
        await PlanRuntimeHarness.RunAsync(graph);

        Assert.HasCount(6, Node(spec, "innerBody").Calls);
        Assert.HasCount(3, Node(spec, "afterInner").Calls, "the shared return path is walked once per outer iteration");
        Assert.HasCount(3, Node(spec, "outerHead").Calls, "the outer back edge is fed once per outer iteration");
    }

    [TestMethod]
    public async Task NestedLoops_WithJoinAndConditionalEdges()
    {
        var (spec, graph) = NestedJoin(outer: 2, inner: 2);
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(4, Node(spec, "x").Calls, "the selected branch runs once per inner iteration");
        Assert.IsEmpty(Node(spec, "y").Calls, "the unselected conditional branch is skipped");
        Assert.HasCount(4, Node(spec, "join").Calls, "the join fires once per inner iteration");
        Assert.HasCount(2, Node(spec, "afterInner").Calls);
        Assert.HasCount(1, Node(spec, "out").Calls);
    }

    [TestMethod]
    public async Task NestedLoop_EmitsPerRegionIterationObservations()
    {
        var (spec, graph) = Nested(outer: 2, inner: 2);
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };

        await PlanRuntimeHarness.RunAsync(graph, context: context);

        var outerHead = PlanRuntimeHarness.Find(spec, "outerHead");
        var innerHead = PlanRuntimeHarness.Find(spec, "innerHead");
        Assert.AreEqual(2, CountObservations(sink, PipelineObservationKind.DagLoopIterationStarted, outerHead));
        Assert.AreEqual(2, CountObservations(sink, PipelineObservationKind.DagLoopIterationCompleted, outerHead));
        Assert.AreEqual(4, CountObservations(sink, PipelineObservationKind.DagLoopIterationStarted, innerHead));
        Assert.AreEqual(4, CountObservations(sink, PipelineObservationKind.DagLoopIterationCompleted, innerHead));
    }

    [TestMethod]
    public void IrreducibleScc_FallsBackToFlatRegion_WithWarning()
    {
        var spec = GraphFixtures.IrreducibleScc();
        var graph = PlanRuntimeHarness.Compile(spec, Cyclic());
        var plan = PlanRuntimeHarness.PlanOf(graph);

        Assert.HasCount(1, plan.Loops);
        var region = plan.Loops[0];
        Assert.IsTrue(region.IsIrreducibleFallback);
        Assert.AreEqual(-1, region.ParentId);
        Assert.AreEqual(0, region.Depth);
        Assert.IsTrue(plan.Diagnostics.Any(diagnostic =>
                diagnostic.Code == PlanDiagnosticCodes.LoopForestIrreducible &&
                diagnostic.Level == WorkflowDiagnosticLevel.Warning),
            "the flat fallback is reported as a warning");

        var nodePlan = PlanRuntimeHarness.NodePlanOf(graph, PlanRuntimeHarness.Find(spec, "a"));
        Assert.AreEqual(region.Id, nodePlan.InnermostLoopRegionId);
        Assert.AreEqual(1, nodePlan.LoopDepth);
    }

    [TestMethod]
    public void IrreducibleScc_WithRejectOption_IsACompileError()
    {
        var options = new CompilePlanOptions
        {
            RequestedMode = GraphMode.Cyclic,
            RejectIrreducibleLoops = true,
        };

        var exception = Assert.ThrowsExactly<WorkflowCompilationException>(
            () => PlanRuntimeHarness.Compile(GraphFixtures.IrreducibleScc(), options));

        Assert.IsTrue(exception.Errors.Any(error => error.Code == PlanDiagnosticCodes.LoopForestIrreducible));
    }

    [TestMethod]
    public async Task NestedLoops_CheckpointUsesPathKeyedRegionIterations()
    {
        var (_, graph) = Nested(outer: 2, inner: 2);
        var store = new InMemoryCheckpointStore();
        var context = new RuntimeContext { CheckpointStore = store };

        await PlanRuntimeHarness.RunAsync(graph, context: context);

        var checkpoint = await store.LoadAsync(default);
        Assert.IsNotNull(checkpoint);
        Assert.AreEqual(ExecutionCheckpoint.CurrentFormatVersion, checkpoint!.FormatVersion);
        Assert.HasCount(2, checkpoint.RegionIterations);
        Assert.IsTrue(checkpoint.RegionIterations.Keys.Any(key => key.Contains('/')),
            "nested regions use outer/inner path keys");
        Assert.IsEmpty(checkpoint.LoopIterations, "v3 writes path keys, not flat header keys");
        Assert.IsEmpty(checkpoint.LoopStack, "no region is active after the run completes");
    }

    [TestMethod]
    public void CheckpointV2_MigratesLoopIterationsToRegionPaths_AndRekeysThem()
    {
        var spec = GraphFixtures.TerminatingLoop();
        var graph = PlanRuntimeHarness.Compile(spec, Cyclic());
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var nodes = ExecutionCheckpoint.NodesOf(plan);
        var headerKey = nodes.Single(entry => ReferenceEquals(entry.Node, plan.Loops[0].Header)).Key;

        var checkpoint = new ExecutionCheckpoint
        {
            FormatVersion = 2,
            Mode = (int)GraphMode.Cyclic,
            Shape = nodes.Select(entry => entry.Key).ToList(),
            Types = nodes.Select(entry => entry.Node.GetType().Name).ToList(),
            EdgeShape = plan.Edges.Select(edge => edge.Key).ToList(),
            LoopIterations = new Dictionary<string, int>(StringComparer.Ordinal) { [headerKey] = 2 },
            LoopStack = [headerKey],
        };

        ExecutionCheckpoint.UpgradeToV3(checkpoint);

        Assert.AreEqual(2, checkpoint.RegionIterations[headerKey],
            "a v2 header key is already the top-level path key");
        CollectionAssert.AreEqual(new[] { headerKey }, checkpoint.LoopStack.ToArray());

        var rekeyed = ExecutionCheckpoint.Rekey(checkpoint, graph);
        Assert.AreEqual(2, rekeyed.RegionIterations[headerKey]);
        CollectionAssert.AreEqual(new[] { headerKey }, rekeyed.LoopStack.ToArray());
    }

    private static int CountObservations(
        RecordingObservationSink sink, PipelineObservationKind kind, INodeComponent node)
        => sink.Observations.Count(observation =>
            observation.Kind == kind && ReferenceEquals(observation.Node, node));
}
