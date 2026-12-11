using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 3: irreducible loops are represented as multi-entry or cyclic-cluster regions instead of a flat fallback.
/// Every node keeps its plan identity; entries carry their own iteration counter, body and guard, and a checkpoint
/// records per-entry iterations under <c>regionPath@entryHeaderKey</c>.
/// </summary>
[TestClass]
public class IrreducibleLoopTests
{
    private static CompilePlanOptions Cyclic(int maxIterations = 1000)
        => new() { RequestedMode = GraphMode.Cyclic, DefaultMaxLoopIterations = maxIterations };

    private static CompilePlanOptions Fixed(int iterations)
        => new()
        {
            RequestedMode = GraphMode.Cyclic,
            LoopPolicyResolver = _ => new LoopPolicyOptions(iterations, LoopPolicyKind.FixedCount),
        };

    private static int IterationOf(ITaskContext ctx)
        => ctx.Input.Count > 0 ? ctx.Input.Arrivals[0].Iteration : -1;

    private static ProbeNodeBase Node(GraphSpec spec, string name)
        => (ProbeNodeBase)PlanRuntimeHarness.Find(spec, name);

    private static int[] Iterations(
        RecordingObservationSink sink, PipelineObservationKind kind, INodeComponent node)
        => sink.Observations
            .Where(observation => observation.Kind == kind && ReferenceEquals(observation.Node, node))
            .Select(observation => Convert.ToInt32(observation.Value))
            .ToArray();

    private static LoopEntry EntryOf(LoopRegion region, INodeComponent header)
        => region.Entries.Single(entry => ReferenceEquals(entry.Header, header));

    private static string KeyOf(GraphPlan plan, INodeComponent node)
    {
        foreach (var (candidate, key) in ExecutionCheckpoint.NodesOf(plan))
            if (ReferenceEquals(candidate, node)) return key;
        throw new InvalidOperationException("the node is not part of the plan");
    }

    // ── 1. 不可约核心：两个外部入口各自成为一个 entry ─────────────────────

    [TestMethod]
    public async Task IrreducibleScc_MultiEntry_RunsBothHeaders()
    {
        var spec = GraphFixtures.IrreducibleScc();
        var s = Node(spec, "s");
        var a = Node(spec, "a");
        var b = Node(spec, "b");
        s.Handler = (_, _) => "S";
        a.Handler = (_, _) => "A";
        b.Handler = (_, _) => "B";

        var graph = PlanRuntimeHarness.Compile(spec, Fixed(1));
        var plan = PlanRuntimeHarness.PlanOf(graph);
        Assert.HasCount(1, plan.Loops);
        var region = plan.Loops[0];
        Assert.AreEqual(LoopRegionKind.CyclicCluster, region.Kind);
        Assert.HasCount(2, region.Entries);
        CollectionAssert.AreEquivalent(
            new[] { a, b }, region.Entries.Select(entry => entry.Header).ToArray());

        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, a.Calls);
        Assert.HasCount(1, b.Calls);
        Assert.HasCount(1, Iterations(sink, PipelineObservationKind.DagLoopIterationStarted, a));
        Assert.HasCount(1, Iterations(sink, PipelineObservationKind.DagLoopIterationStarted, b));
    }

    // ── 2. 重叠环体：两个回边各自推进自己的 entry ─────────────────────────

    private static (GraphSpec Spec, CompiledGraph Graph, GraphPlan Plan, LoopRegion Region,
        INodeComponent C, INodeComponent D, LoopEntry EntryC, LoopEntry EntryD) MultiEntry()
    {
        var spec = GraphFixtures.MultiEntryNested();
        foreach (var node in spec.Nodes) node.Handler = (_, _) => node.ToString();

        var graph = PlanRuntimeHarness.Compile(spec, Fixed(2));
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var region = plan.Loops.Single();
        var c = PlanRuntimeHarness.Find(spec, "c");
        var d = PlanRuntimeHarness.Find(spec, "d");
        return (spec, graph, plan, region, c, d, EntryOf(region, c), EntryOf(region, d));
    }

    [TestMethod]
    public void OverlappingBodies_EachBackEdgeHasItsOwnIteration()
    {
        var f = MultiEntry();
        Assert.AreEqual(LoopRegionKind.MultiEntry, f.Region.Kind);
        Assert.HasCount(2, f.Region.Entries);

        // d 的自然环 {b,d} 严格含于 c 的 {b,c,d}；两个 body 共享 b、d。
        CollectionAssert.Contains(f.EntryD.ParentEntryIds.ToArray(), f.EntryC.Id, "the inner entry names its outer");
        var shared = f.EntryC.Body.Intersect(f.EntryD.Body).Select(node => node.ToString()).ToArray();
        CollectionAssert.AreEquivalent(new[] { "b", "d" }, shared, "the entry bodies overlap");
        CollectionAssert.AreEquivalent(
            new[] { "b", "c", "d" }, f.EntryC.Body.Select(node => node.ToString()).ToArray());
        CollectionAssert.AreEquivalent(
            new[] { "b", "d" }, f.EntryD.Body.Select(node => node.ToString()).ToArray());
    }

    [TestMethod]
    public async Task OverlappingBodies_EachBackEdgeAdvancesItsOwnCounter()
    {
        var f = MultiEntry();
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(f.Graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);

        // FixedCount=2：每个 entry 以自己的回边推进两轮到上限后退出，计数互不借用。
        CollectionAssert.AreEqual(
            new[] { 0, 1 }, Iterations(sink, PipelineObservationKind.DagLoopIterationStarted, f.C));
        CollectionAssert.AreEqual(
            new[] { 0, 1 }, Iterations(sink, PipelineObservationKind.DagLoopIterationStarted, f.D));
        Assert.HasCount(2, Iterations(sink, PipelineObservationKind.DagLoopIterationCompleted, f.C));
        Assert.HasCount(2, Iterations(sink, PipelineObservationKind.DagLoopIterationCompleted, f.D));
    }

    // ── 3. 自然外层 + 不可约内核混合：外层计数不被内层重开改写 ────────────

    [TestMethod]
    public async Task IrreducibleNested_MixedWithReducibleOuter_KeepsOuterCounter()
    {
        var f = MultiEntry();
        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(f.Graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        var outerStarted = Iterations(sink, PipelineObservationKind.DagLoopIterationStarted, f.C);
        Assert.HasCount(2, outerStarted, "the reducible outer entry keeps its own two iterations");
        CollectionAssert.AreEqual(new[] { 0, 1 }, outerStarted);
    }

    // ── 4. 节点身份与计划键 ───────────────────────────────────────────────

    [TestMethod]
    public void IrreducibleCluster_KeepsNodeIdentityAndPlanKeys()
    {
        var f = MultiEntry();
        Assert.HasCount(f.Spec.Nodes.Count, f.Plan.Nodes);

        var seen = new HashSet<INodeComponent>();
        foreach (var node in f.Plan.Nodes)
        {
            Assert.IsTrue(seen.Add(node), "every node appears exactly once");
            Assert.IsTrue(f.Spec.Nodes.Contains(node), "the plan reuses the original node instance");
        }

        CollectionAssert.AreEqual(
            Enumerable.Range(0, f.Plan.Nodes.Count).ToArray(),
            f.Plan.Nodes.Select(node => PlanRuntimeHarness.NodePlanOf(f.Graph, node).Order).OrderBy(order => order).ToArray());

        // entry 归属按 body 包含关系写进 NodePlan，不被环体覆盖的 a 保持为空。
        var cPlan = PlanRuntimeHarness.NodePlanOf(f.Graph, f.C);
        var dPlan = PlanRuntimeHarness.NodePlanOf(f.Graph, f.D);
        var aPlan = PlanRuntimeHarness.NodePlanOf(f.Graph, PlanRuntimeHarness.Find(f.Spec, "a"));
        CollectionAssert.Contains(cPlan.LoopEntryIds.ToArray(), f.EntryC.Id);
        CollectionAssert.Contains(dPlan.LoopEntryIds.ToArray(), f.EntryD.Id);
        Assert.IsEmpty(aPlan.LoopEntryIds);
        CollectionAssert.AreEqual(new[] { f.Region.Id }, cPlan.LoopPath.ToArray());
    }

    // ── 5. 每 entry 守卫与上限 ────────────────────────────────────────────

    [TestMethod]
    public async Task PerEntryGuards_BoundEachEntryIndependently()
    {
        var spec = GraphFixtures.IrreducibleScc();
        var s = Node(spec, "s");
        var a = Node(spec, "a");
        var b = Node(spec, "b");
        s.Handler = (_, _) => "S";
        a.Handler = (_, _) => "A";
        b.Handler = (_, _) => "B";

        // 各自的回边只活一次：a→b 属于 entry b，b→a 属于 entry a，分别由两个节点自己的 Gate 关闭。
        a.AccessGate = _ => a.Calls.Count <= 1;
        b.AccessGate = _ => b.Calls.Count <= 1;

        var graph = PlanRuntimeHarness.Compile(spec, Cyclic());
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.IsTrue(a.Calls.Count <= 3, "entry a stops when its own back edge goes inactive");
        Assert.IsTrue(b.Calls.Count <= 3, "entry b stops when its own back edge goes inactive");
    }

    [TestMethod]
    public void UnboundedEntry_IsACompileError()
    {
        // DefaultMaxLoopIterations = 0 且没有条件边：每个 entry 都必须单独报 UnboundedCycle。
        var exception = Assert.ThrowsExactly<WorkflowCompilationException>(
            () => PlanRuntimeHarness.Compile(GraphFixtures.MultiEntryNested(), Cyclic(maxIterations: 0)));

        Assert.IsTrue(exception.Errors.Any(error => error.Code == PlanDiagnosticCodes.UnboundedCycle));
    }

    // ── 6. 检查点：entry 迭代与恢复 ──────────────────────────────────────

    [TestMethod]
    public async Task IrreducibleCluster_CheckpointRoundTripsEntryIterations()
    {
        var f = MultiEntry();
        var store = new InMemoryCheckpointStore();
        var context = new RuntimeContext { CheckpointStore = store };
        await PlanRuntimeHarness.RunAsync(f.Graph, context: context);

        var checkpoint = await store.LoadAsync(default);
        Assert.IsNotNull(checkpoint);
        Assert.AreEqual(ExecutionCheckpoint.CurrentFormatVersion, checkpoint!.FormatVersion);

        var regionKey = KeyOf(f.Plan, f.Region.Header);
        Assert.IsTrue(checkpoint.RegionIterations.ContainsKey(regionKey), "region-level iteration keeps only topology");
        Assert.IsTrue(checkpoint.EntryIterations.Keys.All(key => key.Contains('@')),
            "entry iterations are keyed regionPath@entryHeaderKey");
        Assert.HasCount(2, checkpoint.EntryIterations);
        Assert.IsTrue(checkpoint.EntryIterations.Keys.Any(key => key.EndsWith("@" + KeyOf(f.Plan, f.EntryC.Header), StringComparison.Ordinal)));
        Assert.IsTrue(checkpoint.EntryIterations.Keys.Any(key => key.EndsWith("@" + KeyOf(f.Plan, f.EntryD.Header), StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task IrreducibleCluster_ResumeDoesNotRedriveCompletedNodes()
    {
        var f = MultiEntry();
        // a 不被任何 entry body 覆盖，永远不会被 entry 重开复位 ⇒ 恢复后应当保持完成、不再驱动。
        var a = PlanRuntimeHarness.Find(f.Spec, "a");

        var nodes = ExecutionCheckpoint.NodesOf(f.Plan);
        var regionKey = KeyOf(f.Plan, f.Region.Header);
        var entryCKey = regionKey + "@" + KeyOf(f.Plan, f.EntryC.Header);

        var checkpoint = new ExecutionCheckpoint
        {
            FormatVersion = ExecutionCheckpoint.CurrentFormatVersion,
            Mode = (int)GraphMode.Cyclic,
            Attempt = 1,
            PassEpoch = 1,
            Shape = nodes.Select(entry => entry.Key).ToList(),
            Types = nodes.Select(entry => entry.Node.GetType().Name).ToList(),
            EdgeShape = f.Plan.Edges.Select(edge => edge.Key).ToList(),
            ActivationStates = nodes.ToDictionary(
                entry => entry.Key,
                entry => (int)NodeActivationState.Inactive),
            Outputs = new Dictionary<string, object?>(),
            RegionIterations = new Dictionary<string, int> { [regionKey] = 0 },
            EntryIterations = new Dictionary<string, int>
            {
                [entryCKey] = 0,
                [regionKey + "@" + KeyOf(f.Plan, f.EntryD.Header)] = 0,
            },
            NodeExecutions =
            [
                // a 已完成且已投递：恢复时既不重驱，也不再补投。
                new NodeExecutionCheckpoint
                {
                    NodeKey = KeyOf(f.Plan, a),
                    RegionPath = regionKey,
                    Iteration = 0,
                    PassEpoch = 1,
                    State = (int)NodeExecutionState.Completed,
                    Output = "A",
                    Published = true,
                },
            ],
            NextTokenId = 1,
        };

        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(f.Graph, context: context, resumeFrom: checkpoint);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(0, a.Calls, "a restored Completed node is never driven again");
    }

    // ── 7. 真正不可表示：空分量报 LoopForestIrreducible ───────────────────

    private sealed class EmptyCyclicComponent : IGraphComponent
    {
        public int Id => 0;
        public IReadOnlyList<INodeComponent> Nodes => Array.Empty<INodeComponent>();
        public bool IsCyclic => true;
    }

    [TestMethod]
    public async Task UnrepresentableComponent_IsALoopForestIrreducibleError()
    {
        var topology = new GraphTopology(
            Array.Empty<INodeComponent>(),
            Array.Empty<TopologyEdge>(),
            Array.Empty<INodeComponent>(),
            Array.Empty<INodeComponent>(),
            new Dictionary<INodeComponent, IReadOnlyList<INodeComponent>>(),
            new Dictionary<INodeComponent, IReadOnlyList<INodeComponent>>(),
            new Dictionary<INodeComponent, IReadOnlyList<TopologyEdge>>(),
            new Dictionary<INodeComponent, IReadOnlyList<TopologyEdge>>());

        var analysis = new GraphAnalysis(
            topology,
            GraphMode.Cyclic,
            GraphShape.Cyclic,
            new IGraphComponent[] { new EmptyCyclicComponent() },
            Array.Empty<PlanDiagnostic>());

        var options = new CompilePlanOptions { RequestedMode = GraphMode.Cyclic };
        var exception = await Assert.ThrowsExactlyAsync<WorkflowCompilationException>(
            () => GraphPlanEmitter.EmitAsync(
                analysis, GraphMode.Cyclic, options, DefaultEngineSignalPort.Instance, default));

        Assert.IsTrue(exception.Errors.Any(error => error.Code == PlanDiagnosticCodes.LoopForestIrreducible),
            "an unrepresentable component fails with the precise error instead of a flat fallback");
    }

    // ── 8. 重定向进环簇：整簇重开并警告一次 ───────────────────────────────

    [TestMethod]
    public async Task IrreducibleCluster_RedirectRestartsWholeCluster_WithWarning()
    {
        var s = new ProbeNode("s");
        var a = new RedirectableNode("a");
        var b = new ProbeNode("b");
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(s, b);
        ProbeGraph.Wire(a, b);
        ProbeGraph.Wire(b, a);
        var spec = new GraphSpec("IrreducibleRedirect", s, [s, a, b], [(s, a), (s, b), (a, b), (b, a)]);

        s.Handler = (_, _) => "S";
        b.Handler = (_, _) => "B";

        var drives = 0;
        a.Handler = (_, _) =>
        {
            drives++;
            if (drives == 1) throw new InvalidOperationException("boom");
            return "A";
        };
        a.Resolve = _ => drives == 1 ? (INodeComponent)b : null;

        var graph = PlanRuntimeHarness.Compile(spec, Fixed(1));
        var plan = PlanRuntimeHarness.PlanOf(graph);
        Assert.IsTrue(plan.Loops.Any(region => region.Kind == LoopRegionKind.CyclicCluster),
            "precondition: a cyclic-cluster region");

        var sink = new RecordingObservationSink();
        var context = new RuntimeContext { ObservationSinks = [sink] };
        await PlanRuntimeHarness.RunAsync(graph, context: context);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.IsTrue(context.Logs.Any(line => line.Contains(PlanDiagnosticCodes.RedirectCoarseScope, StringComparison.Ordinal)),
            "a redirect into the cluster reports the coarse scope");
        Assert.IsTrue(sink.Observations.Any(observation =>
                observation.Kind == PipelineObservationKind.DiagnosticReported &&
                (observation.Message ?? "").Contains(PlanDiagnosticCodes.RedirectCoarseScope, StringComparison.Ordinal)));
        Assert.IsTrue(sink.Has(PipelineObservationKind.RedirectAccepted));
    }
}
