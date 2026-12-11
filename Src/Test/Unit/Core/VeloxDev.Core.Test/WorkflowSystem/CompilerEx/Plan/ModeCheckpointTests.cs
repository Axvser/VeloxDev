using System;
using System.Collections.Generic;
using System.Linq;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 5: checkpoint v3 on the general path. The fingerprint adds mode and edge keys; loop iterations are keyed by
/// region path; a v1 document is accepted only for PNFJ; a mode or edge mismatch is refused before the session is
/// touched.
/// </summary>
[TestClass]
public class ModeCheckpointTests
{
    private static async Task<(RuntimeContext Session, InMemoryCheckpointStore Store)> RunWithStore(
        CompiledGraph graph, RuntimeContext? context = null)
    {
        var store = new InMemoryCheckpointStore();
        context ??= new RuntimeContext();
        context.CheckpointStore = store;
        await PlanRuntimeHarness.RunAsync(graph, context: context);
        return (context, store);
    }

    [TestMethod]
    public async Task Dag_Checkpoint_RoundTripsModeAndEdgeFingerprint()
    {
        var spec = GraphFixtures.Diamond();
        foreach (var node in spec.Nodes) node.Handler = (_, _) => node.ToString();
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var plan = PlanRuntimeHarness.PlanOf(graph);

        var (_, store) = await RunWithStore(graph);
        var checkpoint = await store.LoadAsync(default);
        Assert.IsNotNull(checkpoint);

        Assert.AreEqual(ExecutionCheckpoint.CurrentFormatVersion, checkpoint!.FormatVersion);
        Assert.AreEqual((int)GraphMode.Dag, checkpoint.Mode);
        Assert.HasCount(plan.Edges.Count, checkpoint.EdgeShape);
        CollectionAssert.AreEqual(plan.Edges.Select(edge => edge.Key).ToArray(), checkpoint.EdgeShape.ToArray());
        Assert.AreEqual(4, checkpoint.ActivationStates.Count);
        Assert.AreEqual(4, checkpoint.Outputs.Count);
        Assert.AreEqual("j", checkpoint.Data);
    }

    [TestMethod]
    public async Task CheckpointModeMismatch_IsRefusedBeforeTheSessionIsTouched()
    {
        var spec = GraphFixtures.Diamond();
        foreach (var node in spec.Nodes) node.Handler = (_, _) => node.ToString();
        var dag = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var (_, store) = await RunWithStore(dag);
        var checkpoint = await store.LoadAsync(default);
        Assert.IsNotNull(checkpoint);

        // The same nodes, compiled PNFJ, have a different mode.
        var pnfj = ProbeGraph.Compile((ProbeNodeBase)spec.Start);
        Assert.AreEqual(GraphMode.Pnfj, pnfj.Mode);

        var resumed = new RuntimeContext();
        Assert.ThrowsExactly<InvalidOperationException>(
            () => new RuntimeEngine().RunAsync(pnfj, resumed, default, checkpoint).GetAwaiter().GetResult());

        Assert.AreEqual("Idle", resumed.Status, "the session is not touched before the mismatch is refused");
        Assert.IsFalse(resumed.IsRunning);
    }

    [TestMethod]
    public async Task SameNodeOrderDifferentEdges_CheckpointIsRefused()
    {
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        var c = new ProbeNode("c");
        a.Handler = (_, _) => "A";
        b.Handler = (_, _) => "B";
        c.Handler = (_, _) => "C";

        var first = BuildGraph(a, b, c, includeAtoC: false);
        var (_, store) = await RunWithStore(first);
        var checkpoint = await store.LoadAsync(default);
        Assert.IsNotNull(checkpoint);

        var second = BuildGraph(a, b, c, includeAtoC: true);
        Assert.AreEqual(first.Mode, second.Mode);

        var resumed = new RuntimeContext();
        Assert.ThrowsExactly<InvalidOperationException>(
            () => new RuntimeEngine().RunAsync(second, resumed, default, checkpoint).GetAwaiter().GetResult());
        Assert.AreEqual("Idle", resumed.Status);
    }

    private static CompiledGraph BuildGraph(ProbeNode a, ProbeNode b, ProbeNode c, bool includeAtoC)
    {
        var ab = new PlanEdge(0, "a->b#0", a, b);
        var bc = new PlanEdge(1, "b->c#0", b, c);
        var ac = new PlanEdge(1, "a->c#0", a, c);

        var aPlan = new NodePlan(a, 0, outgoing: includeAtoC ? new[] { ab, ac } : new[] { ab });
        var bPlan = new NodePlan(
            b, 1, inputNodes: new INodeComponent[] { a }, incoming: new[] { ab },
            outgoing: includeAtoC ? Array.Empty<PlanEdge>() : new[] { bc },
            isSink: includeAtoC);
        var cPlan = new NodePlan(
            c, 2,
            inputNodes: new INodeComponent[] { includeAtoC ? a : b },
            incoming: new[] { includeAtoC ? ac : bc },
            isSink: true);

        var edges = includeAtoC ? new[] { ab, ac } : new[] { ab, bc };
        var plan = new GraphPlan(
            GraphMode.Dag,
            GraphCapabilities.ForkJoin,
            new[] { aPlan, bPlan, cPlan },
            edges,
            Array.Empty<LoopRegion>());

        return CompiledGraph.Create(
            entries: new CompileSegment[] { new PlanSegment { Plan = plan } }, plan: plan);
    }

    [TestMethod]
    public async Task Resume_DagGraph_SkipsCompletedNodes_AndKeepsTheRunData()
    {
        var spec = GraphFixtures.Diamond();
        foreach (var node in spec.Nodes) node.Handler = (_, _) => node.ToString();
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var (first, store) = await RunWithStore(graph);
        var checkpoint = await store.LoadAsync(default);
        Assert.IsNotNull(checkpoint);

        var before = spec.Nodes.ToDictionary(node => node, node => ((ProbeNodeBase)node).Calls.Count);
        var resumed = new RuntimeContext { CheckpointStore = store };
        await PlanRuntimeHarness.RunAsync(graph, context: resumed, resumeFrom: checkpoint);

        foreach (var node in spec.Nodes)
            Assert.AreEqual(before[node], ((ProbeNodeBase)node).Calls.Count,
                "a completed node is not driven again: " + node);
        Assert.AreEqual(first.Result, resumed.Result, "the preserved payload is restored");
        Assert.AreEqual(RunOutcome.Completed, resumed.Outcome);
    }

    [TestMethod]
    public async Task Token_Checkpoint_CarriesRegionIterations()
    {
        var spec = GraphFixtures.TerminatingLoop();
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        a.Handler = (_, _) => "A";
        b.Handler = (_, _) => "B";
        a.AccessGate = access => access.Value is null;
        b.AccessGate = access => access.Value is null;

        var graph = PlanRuntimeHarness.Compile(spec, new CompilePlanOptions { RequestedMode = GraphMode.Cyclic });
        var (_, store) = await RunWithStore(graph);
        var checkpoint = await store.LoadAsync(default);

        Assert.IsNotNull(checkpoint);
        Assert.AreEqual((int)GraphMode.Cyclic, checkpoint!.Mode);
        Assert.IsTrue(checkpoint.RegionIterations.Count > 0, "the loop's current iteration is part of the snapshot");
        Assert.IsEmpty(checkpoint.LoopIterations, "v3 writes path keys, not flat header keys");
        Assert.IsTrue(checkpoint.EdgeShape.Any(key => key.Contains("->")));
    }

    [TestMethod]
    public async Task Resume_TokenGraph_DoesNotReplayCompletedIterations()
    {
        var spec = GraphFixtures.TerminatingLoop();
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        a.Handler = (_, _) => "A";
        b.Handler = (_, _) => "B";
        a.AccessGate = access => access.Value is null;
        b.AccessGate = access => access.Value is null;

        var graph = PlanRuntimeHarness.Compile(spec, new CompilePlanOptions { RequestedMode = GraphMode.Cyclic });
        var (first, store) = await RunWithStore(graph);
        var checkpoint = await store.LoadAsync(default);
        Assert.IsNotNull(checkpoint);

        var beforeA = a.Calls.Count;
        var beforeB = b.Calls.Count;
        var resumed = new RuntimeContext { CheckpointStore = store };
        await PlanRuntimeHarness.RunAsync(graph, context: resumed, resumeFrom: checkpoint);

        Assert.AreEqual(beforeA, a.Calls.Count, "completed iterations are not replayed");
        Assert.AreEqual(beforeB, b.Calls.Count);
        Assert.AreEqual(RunOutcome.Completed, first.Outcome);
        Assert.AreEqual(RunOutcome.Completed, resumed.Outcome);
    }

    [TestMethod]
    public async Task PnfjCheckpoint_StillUsesCurrentFormat_AndResumes()
    {
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        ProbeGraph.Wire(a, b);

        var graph = ProbeGraph.Compile(a);
        var (_, store) = await RunWithStore(graph);
        var checkpoint = await store.LoadAsync(default);
        Assert.IsNotNull(checkpoint);
        Assert.AreEqual(ExecutionCheckpoint.CurrentFormatVersion, checkpoint!.FormatVersion);
        Assert.AreEqual((int)GraphMode.Pnfj, checkpoint.Mode);
        Assert.IsEmpty(checkpoint.EdgeShape, "PNFJ does not carry an edge fingerprint");

        var resumed = new RuntimeContext { CheckpointStore = store };
        await new RuntimeEngine().RunAsync(graph, resumed, default, checkpoint);
        Assert.AreEqual("Completed", resumed.Status);
    }
}
