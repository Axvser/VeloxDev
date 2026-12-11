using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 4: the executor schedules from the immutable <see cref="EngineGraph"/>. These tests pin the engine-id substrate
/// (component table, adapter views, checkpoint keys), engine-slot edge validation, the headless/unbound-slot path,
/// and the loop / redirect / compensation behavior that must survive the migration.
/// </summary>
[TestClass]
public class EngineGraphExecutorTests
{
    // ── 1. 组件表：数组、适配视图、字符串键 ──────────────────────────────

    [TestMethod]
    public void ComponentTable_MapsEngineIdsToComponentsAndCheckpointKeys()
    {
        var plan = PlanRuntimeHarness.PlanOf(
            PlanRuntimeHarness.Compile(GraphFixtures.NestedLoopsWithJoin(), GraphMode.Cyclic));
        var engine = ((IEngineGraphPlan)plan).EngineGraph;
        var table = EngineComponentTable.Create(engine, plan);

        Assert.HasCount(engine.NodeCount, table.NodesByEngineId);
        Assert.HasCount(engine.SlotCount, table.SlotsByEngineId);

        var keys = new Dictionary<INodeComponent, string>(
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        foreach (var (node, key) in ExecutionCheckpoint.NodesOf(plan)) keys[node] = key;

        for (var i = 0; i < engine.NodeCount; i++)
        {
            var node = engine.Nodes[i];
            Assert.AreSame(plan.Nodes[i], table.NodesByEngineId[i]);
            Assert.AreEqual(i, table.NodeIdByComponent[plan.Nodes[i]]);
            Assert.AreEqual(node.Order, table.DriverPlans[i].Order, "the driver view carries the engine order");
            Assert.IsEmpty(table.DriverPlans[i].InputNodes, "the driver view stays Order-only like the old DriverPlan");
            Assert.AreEqual(node.Order, table.JoinPlans[i].Order);
            CollectionAssert.AreEqual(
                node.InputNodes.Select(id => table.NodesByEngineId[id]).ToArray(),
                table.JoinPlans[i].InputNodes.ToArray(),
                "the join view maps engine input ids back to components");
            Assert.AreEqual(node.Incoming.Count, table.IncomingEdgeViews[i].Length);
            CollectionAssert.AreEqual(node.Incoming.ToArray(), table.IncomingEdgeViews[i].Select(edge => edge.Id).ToArray());
            Assert.AreEqual(keys[plan.Nodes[i]], table.NodeKeys[i]);
            Assert.AreEqual(i, table.NodeIdByKey[table.NodeKeys[i]]);
            Assert.AreEqual(i, table.NodeIdByOrder[node.Order]);
        }

        foreach (var edge in engine.Edges)
        {
            Assert.AreEqual(edge.Key, table.EdgeKeys[edge.Id]);
            Assert.AreEqual(edge.Id, table.EdgeIdByKey[edge.Key]);
        }

        foreach (var region in engine.Regions)
        {
            Assert.IsFalse(string.IsNullOrEmpty(table.RegionPathKeys[region.Id]));
            Assert.AreEqual(region.Id, table.RegionIdByPathKey[table.RegionPathKeys[region.Id]]);
            Assert.HasCount(region.Body.Count, table.RegionBodySets[region.Id]);
            foreach (var nodeId in region.Body) Assert.IsTrue(table.RegionBodySets[region.Id].Contains(nodeId));

            var minOrder = region.Body.Count == 0 ? int.MaxValue : region.Body.Min(id => engine.Nodes[id].Order);
            Assert.AreEqual(minOrder, table.RegionMinOrder[region.Id]);

            foreach (var entry in region.Entries)
            {
                Assert.IsFalse(string.IsNullOrEmpty(table.EntryPathKeys[entry.Id]));
                Assert.AreEqual(entry.Id, table.EntryIdByPathKey[table.EntryPathKeys[entry.Id]]);
                Assert.HasCount(entry.Body.Count, table.EntryBodySets[entry.Id]);
            }
        }
    }

    [TestMethod]
    public void ComponentTable_MapsEdgeSlotsForValidation()
    {
        var plan = PlanRuntimeHarness.PlanOf(PlanRuntimeHarness.Compile(GraphFixtures.Diamond(), GraphMode.Dag));
        var engine = ((IEngineGraphPlan)plan).EngineGraph;
        var table = EngineComponentTable.Create(engine, plan);

        foreach (var planEdge in plan.Edges)
        {
            var engineEdge = engine.EdgeOf(planEdge.Id);
            if (planEdge.SenderSlot is { } senderSlot)
                Assert.AreSame(senderSlot, table.SlotsByEngineId[engineEdge.SenderSlotId],
                    "the engine sender slot id resolves to the plan's slot component");
            if (planEdge.ReceiverSlot is { } receiverSlot)
                Assert.AreSame(receiverSlot, table.SlotsByEngineId[engineEdge.ReceiverSlotId],
                    "the engine receiver slot id resolves to the plan's slot component");
        }
    }

    // ── 2. 执行器：从计划的引擎图调度 ───────────────────────────────────

    [TestMethod]
    public async Task Executor_ReusesThePlanEngineGraph_AndRunsTheSameTopology()
    {
        var spec = GraphFixtures.Diamond();
        foreach (var node in spec.Nodes) node.Handler = (_, _) => node.ToString();
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var engine = ((IEngineGraphPlan)plan).EngineGraph;

        var context = new RuntimeContext();
        var outcome = await new GeneralGraphExecutor().ExecuteAsync(plan, context, CancellationToken.None);

        Assert.AreEqual(RunOutcome.Completed, outcome);
        Assert.AreSame(engine, ((IEngineGraphPlan)plan).EngineGraph, "the plan's cached engine graph is reused, not rebuilt");
    }

    [TestMethod]
    public async Task Executor_ExternalPlanWithoutCachedGraph_BuildsOneAndRuns()
    {
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        var edge = new PlanEdge(0, "a->b#0", a, b);
        var plan = new ExternalPlan(
            new INodeComponent[] { a, b }, new[] { edge }, Array.Empty<LoopRegion>(), WithPlans(a, b, edge));

        var context = new RuntimeContext { Seed = "seed" };
        var outcome = await new GeneralGraphExecutor().ExecuteAsync(plan, context, CancellationToken.None);

        Assert.AreEqual(RunOutcome.Completed, outcome);
        Assert.HasCount(1, a.Calls);
        Assert.HasCount(1, b.Calls);
        Assert.AreEqual("B", context.Result);
    }

    // ── 3. 边校验：引擎槽 id → 组件表 ───────────────────────────────────

    [TestMethod]
    public async Task EdgeValidation_UsesEngineSlotIds_AndRejectsWhenTheGateSaysNo()
    {
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        var senderSlot = a.Output;
        var receiverSlot = b.Input;
        var edge = new PlanEdge(
            0, "a->b#0", a, b, senderSlot: senderSlot, receiverSlot: receiverSlot,
            requiresRuntimeValidation: true);
        var plan = new ExternalPlan(
            new INodeComponent[] { a, b }, new[] { edge }, Array.Empty<LoopRegion>(), WithPlans(a, b, edge));

        ISlotComponent? seenSender = null;
        ISlotComponent? seenReceiver = null;
        a.AccessGate = access =>
        {
            seenSender = access.Sender;
            seenReceiver = access.Receiver;
            return false;
        };

        var context = new RuntimeContext { Seed = "seed" };
        var outcome = await new GeneralGraphExecutor().ExecuteAsync(plan, context, CancellationToken.None);

        Assert.AreSame(senderSlot, seenSender, "validation received the sender slot resolved by engine slot id");
        Assert.AreSame(receiverSlot, seenReceiver, "validation received the receiver slot resolved by engine slot id");
        Assert.HasCount(1, a.Calls);
        Assert.IsEmpty(b.Calls, "a rejected edge does not deliver");
        Assert.AreEqual(RunOutcome.Completed, outcome, "an inactive single input skips the node without failing the run");
    }

    [TestMethod]
    public async Task EdgeValidation_UnboundSlots_AreActive_AndSkipTheSignal()
    {
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        var edge = new PlanEdge(0, "a->b#0", a, b, requiresRuntimeValidation: true);
        var plan = new ExternalPlan(
            new INodeComponent[] { a, b }, new[] { edge }, Array.Empty<LoopRegion>(), WithPlans(a, b, edge));

        var gateCalls = 0;
        a.AccessGate = _ => { gateCalls++; return true; };

        var context = new RuntimeContext { Seed = "seed" };
        var outcome = await new GeneralGraphExecutor().ExecuteAsync(plan, context, CancellationToken.None);

        Assert.AreEqual(RunOutcome.Completed, outcome);
        Assert.AreEqual(0, gateCalls, "-1 slot ids mean unbound: the edge is active without asking the component");
        Assert.HasCount(1, b.Calls);
    }

    [TestMethod]
    public async Task HeadlessPlan_NoComponentBehaviorAndNoSlots_StillCompletes()
    {
        // 组件不提供业务行为（Receive 返回 null），边也没有槽：引擎只按拓扑把 null 沿边送到底。
        var a = new PlainNode("a");
        var b = new PlainNode("b");
        var edge = new PlanEdge(0, "a->b#0", a, b, requiresRuntimeValidation: true);
        var plan = new ExternalPlan(
            new INodeComponent[] { a, b }, new[] { edge }, Array.Empty<LoopRegion>(), WithPlans(a, b, edge));

        var context = new RuntimeContext();
        var outcome = await new GeneralGraphExecutor().ExecuteAsync(plan, context, CancellationToken.None);

        Assert.AreEqual(RunOutcome.Completed, outcome);
        Assert.HasCount(1, a.Calls);
        Assert.HasCount(1, b.Calls);
        Assert.IsNull(context.Result, "a component with no behavior returns null, and the engine still advances");
    }

    // ── 4. 循环 / 重定向 / 补偿走引擎 id ────────────────────────────────

    [TestMethod]
    public async Task LoopRegion_RunsAndItsCheckpointUsesRegionPathKeys()
    {
        var spec = GraphFixtures.TerminatingLoop();
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        a.Handler = (ctx, _) => ctx.Input.Count > 0 ? ctx.Input.Arrivals[0].Iteration : -1;
        b.Handler = (ctx, _) => ctx.Input.Count > 0 ? ctx.Input.Arrivals[0].Iteration : -1;
        Func<IAccessContext, bool> guard = access => Convert.ToInt32(access.Value ?? 0) < 2;
        a.AccessGate = guard;
        b.AccessGate = guard;

        var graph = PlanRuntimeHarness.Compile(
            spec, new WorkflowCompileOptions { RequestedMode = GraphMode.Cyclic });
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var engine = ((IEngineGraphPlan)plan).EngineGraph;
        var table = EngineComponentTable.Create(engine, plan);

        var store = new InMemoryCheckpointStore();
        var context = new RuntimeContext { CheckpointStore = store };
        await PlanRuntimeHarness.RunAsync(graph, seed: "seed", context: context);

        Assert.AreEqual("Completed", context.Status);
        var checkpoint = await store.LoadAsync(CancellationToken.None);
        Assert.IsNotNull(checkpoint);
        Assert.IsGreaterThan(0, checkpoint!.RegionIterations.Count);

        foreach (var key in checkpoint.RegionIterations.Keys)
        {
            Assert.IsTrue(table.RegionIdByPathKey.ContainsKey(key),
                $"region iteration key '{key}' is a structural path key, not an engine id");
            Assert.IsFalse(int.TryParse(key, out _), "engine ids are never written to a checkpoint");
        }
    }

    [TestMethod]
    public async Task Redirect_CompensatesAndReDrivesViaEngineIds()
    {
        var s = new CompensableNode("s") { Handler = (_, _) => "S" };
        var a = new CompensableNode("a") { Handler = (_, _) => "A" };
        var b = new CompensableNode("b") { Handler = (_, _) => "B" };
        var c = new CompensableNode("c") { Handler = (_, _) => "C" };
        var d = new RedirectableNode("d");
        d.Resolve = ctx => ctx.Attempt == 1 ? b : null;
        d.Handler = (ctx, _) =>
        {
            if (ctx is IRuntimeContext runtime && runtime.Attempt == 1) ((IRunLog)runtime).Error("retry");
            return "D";
        };

        var compensated = new List<string>();
        b.OnCompensate = (_, _) => { compensated.Add("b"); return Task.CompletedTask; };
        c.OnCompensate = (_, _) => { compensated.Add("c"); return Task.CompletedTask; };

        var spec = Chain("EngineRedirect", s, a, b, c, d);
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = await PlanRuntimeHarness.RunAsync(graph, seed: "seed");

        Assert.AreEqual(RunOutcome.Completed, context.Outcome, "the redirect placed the run");
        Assert.AreEqual(2, context.Attempt);
        Assert.HasCount(2, d.Calls);
        CollectionAssert.AreEqual(new[] { "c", "b" }, compensated,
            "the reset subtree is compensated in reverse order after the engine-id reset");
    }

    // ── 5. 检查点字符串键与稳定恢复 ─────────────────────────────────────

    [TestMethod]
    public async Task Checkpoint_RoundTripsStringKeys_AndResumeDoesNotReDrive()
    {
        var spec = GraphFixtures.Diamond();
        foreach (var node in spec.Nodes) node.Handler = (_, _) => node.ToString();
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var plan = PlanRuntimeHarness.PlanOf(graph);

        var store = new InMemoryCheckpointStore();
        var first = new RuntimeContext { CheckpointStore = store };
        await PlanRuntimeHarness.RunAsync(graph, seed: "seed", context: first);

        var checkpoint = await store.LoadAsync(CancellationToken.None);
        Assert.IsNotNull(checkpoint);
        CollectionAssert.AreEqual(plan.Edges.Select(edge => edge.Key).ToArray(), checkpoint!.EdgeShape.ToArray());

        var nodeKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, key) in ExecutionCheckpoint.NodesOf(plan)) nodeKeys.Add(key);
        foreach (var key in checkpoint.ActivationStates.Keys) Assert.IsTrue(nodeKeys.Contains(key));
        foreach (var name in checkpoint.NodeExecutions) Assert.IsTrue(nodeKeys.Contains(name.NodeKey));

        var callsBefore = spec.Nodes.Select(node => node.Calls.Count).ToArray();
        var resumed = new RuntimeContext();
        await new RuntimeEngine().RunAsync(graph, resumed, CancellationToken.None, checkpoint);

        Assert.AreEqual(RunOutcome.Completed, resumed.Outcome);
        for (var i = 0; i < spec.Nodes.Count; i++)
            Assert.AreEqual(callsBefore[i], spec.Nodes[i].Calls.Count,
                spec.Nodes[i].ToString() + " was already completed and must not be re-driven");
    }

    // ── helpers ──────────────────────────────────────────────────────────

    private static GraphSpec Chain(string name, params ProbeNodeBase[] nodes)
    {
        var edges = new List<(ProbeNodeBase From, ProbeNodeBase To)>();
        for (var i = 0; i < nodes.Length - 1; i++)
        {
            ProbeGraph.Wire(nodes[i], nodes[i + 1]);
            edges.Add((nodes[i], nodes[i + 1]));
        }

        return new GraphSpec(name, nodes[0], nodes, edges);
    }

    private static Dictionary<INodeComponent, NodePlan> WithPlans(
        INodeComponent a, INodeComponent b, PlanEdge edge)
        => new(WorkflowReferenceEqualityComparer<INodeComponent>.Instance)
        {
            [a] = new NodePlan(a, order: 0, outgoing: new[] { edge }),
            [b] = new NodePlan(b, order: 1, incoming: new[] { edge }, isSink: true),
        };

    private sealed class ExternalPlan : IExecutionPlan
    {
        private readonly Dictionary<INodeComponent, NodePlan> _nodePlans;

        public ExternalPlan(
            IReadOnlyList<INodeComponent> nodes,
            IReadOnlyList<PlanEdge> edges,
            IReadOnlyList<LoopRegion> loops,
            IReadOnlyDictionary<INodeComponent, NodePlan>? nodePlans = null)
        {
            Nodes = nodes;
            Edges = edges;
            Loops = loops;
            _nodePlans = new Dictionary<INodeComponent, NodePlan>(
                WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
            if (nodePlans is not null)
                foreach (var pair in nodePlans) _nodePlans[pair.Key] = pair.Value;
        }

        public GraphMode Mode => GraphMode.Dag;

        public GraphCapabilities Capabilities => GraphCapabilities.ForkJoin;

        public IReadOnlyList<INodeComponent> Nodes { get; }

        public IReadOnlyList<PlanEdge> Edges { get; }

        public IReadOnlyList<LoopRegion> Loops { get; }

        public IReadOnlyList<PlanDiagnostic> Diagnostics => [];

        public bool TryGetNodePlan(INodeComponent node, out NodePlan? plan)
            => _nodePlans.TryGetValue(node, out plan);
    }
}
