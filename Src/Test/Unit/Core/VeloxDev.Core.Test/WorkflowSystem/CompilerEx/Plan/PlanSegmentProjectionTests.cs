using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// PlanSegment is the fourth closed-union member: outline, checkpoint walk, LastNode and engine dispatch must all
/// see it. Unknown segments must fail loudly instead of disappearing.
/// </summary>
[TestClass]
public class PlanSegmentProjectionTests
{
    private static (CompiledGraph Graph, PlanSegment Segment, ProbeNode A, ProbeNode B, GraphPlan Plan) BuildPlan()
    {
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        var edge = new PlanEdge(0, "a->b#0", a, b);
        var aPlan = new NodePlan(a, 0, outgoing: new[] { edge });
        var bPlan = new NodePlan(
            b, 1, inputNodes: new INodeComponent[] { a }, incoming: new[] { edge }, isSink: true);

        var plan = new GraphPlan(
            GraphMode.Dag,
            GraphCapabilities.ForkJoin,
            new[] { bPlan, aPlan },
            new[] { edge },
            Array.Empty<LoopRegion>());

        var segment = new PlanSegment { Plan = plan };
        var graph = CompiledGraph.Create(entries: new CompileSegment[] { segment }, plan: plan);
        return (graph, segment, a, b, plan);
    }

    [TestMethod]
    public void PlanSegment_IsOutlined_AsOneFlatRow()
    {
        var (graph, _, a, b, _) = BuildPlan();

        var rows = CompiledOutline.Of(graph);

        Assert.HasCount(1, rows);
        Assert.AreEqual("Plan", rows[0].Kind);
        Assert.AreEqual(0, rows[0].Depth);
        StringAssert.Contains(rows[0].Label, "Dag");
        StringAssert.Contains(rows[0].Label, "2 nodes");
        StringAssert.Contains(rows[0].Label, "1 edges");
        StringAssert.Contains(rows[0].Label, "0 loops");
        CollectionAssert.AreEqual(
            new INodeComponent[] { a, b }, rows[0].Nodes.ToArray());
    }

    [TestMethod]
    public void PlanSegment_IsWalkedOnceInCanonicalOrder()
    {
        var (graph, _, a, b, _) = BuildPlan();

        var nodes = ExecutionCheckpoint.NodesOf(graph);

        Assert.HasCount(2, nodes);
        Assert.AreSame(a, nodes[0].Node);
        Assert.AreSame(b, nodes[1].Node);
    }

    [TestMethod]
    public void PlanSegment_LastNode_IsThePlanSink()
    {
        var (_, segment, _, b, _) = BuildPlan();

        var method = typeof(CompilerViewModel).GetMethod(
            "LastNode",
            BindingFlags.NonPublic | BindingFlags.Static,
            binder: null,
            types: new[] { typeof(CompileSegment) },
            modifiers: null);

        Assert.IsNotNull(method, "the closed-union LastNode overload must still exist");
        var result = method!.Invoke(null, new object[] { segment });

        Assert.AreSame(b, result, "LastNode must return the plan's sink");
    }

    [TestMethod]
    public async Task PlanSegment_RuntimeDispatch_DrivesThePlan()
    {
        var (graph, _, a, b, _) = BuildPlan();
        a.Handler = (_, _) => "A";
        b.Handler = (_, _) => "B";

        var context = new RuntimeContext();
        await new RuntimeEngine().RunAsync(graph, context, CancellationToken.None);

        Assert.AreEqual("Completed", context.Status);
        Assert.HasCount(1, a.Calls);
        Assert.HasCount(1, b.Calls);
        Assert.AreEqual("B", context.Result);
    }

    [TestMethod]
    public void UnknownSegment_IsRejected_ByOutline()
    {
        var graph = CompiledGraph.Create(entries: new CompileSegment[] { new UnknownSegment() });

        Assert.ThrowsExactly<NotSupportedException>(() => CompiledOutline.Of(graph));
    }

    [TestMethod]
    public void UnknownSegment_IsRejected_ByCheckpointWalk()
    {
        var graph = CompiledGraph.Create(entries: new CompileSegment[] { new UnknownSegment() });

        Assert.ThrowsExactly<NotSupportedException>(() => ExecutionCheckpoint.NodesOf(graph));
    }

    [TestMethod]
    public async Task UnknownSegment_IsRejected_ByTheEngine()
    {
        var graph = CompiledGraph.Create(entries: new CompileSegment[] { new UnknownSegment() });

        await Assert.ThrowsExactlyAsync<NotSupportedException>(
            () => new RuntimeEngine().RunAsync(graph, new RuntimeContext(), CancellationToken.None));
    }

    private sealed class UnknownSegment : CompileSegment
    {
    }
}
