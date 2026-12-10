using System;
using System.Collections.Generic;
using System.Linq;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Foundation contracts for the general graph: mode / capability values, the plan model, the external-compiler
/// factory, activation masks and the join / loop result signals. The tests deliberately use only public API, as an
/// out-of-assembly plan compiler would.
/// </summary>
[TestClass]
public class FoundationContractTests
{
    [TestMethod]
    public void GraphMode_KeepsPnfjAtZero()
    {
        Assert.AreEqual(0, (int)GraphMode.Pnfj, "Pnfj must stay 0 so old documents keep their mode");
        Assert.AreEqual(1, (int)GraphMode.SeriesParallel);
        Assert.AreEqual(2, (int)GraphMode.Dag);
        Assert.AreEqual(3, (int)GraphMode.Cyclic);
    }

    [TestMethod]
    public void GraphCapabilities_ComposeAsFlags()
    {
        var capabilities = GraphCapabilities.ForkJoin | GraphCapabilities.Tokens;

        Assert.IsTrue(capabilities.HasFlag(GraphCapabilities.ForkJoin));
        Assert.IsTrue(capabilities.HasFlag(GraphCapabilities.Tokens));
        Assert.IsFalse(capabilities.HasFlag(GraphCapabilities.LoopRegions));
    }

    [TestMethod]
    public void ExternalCompiler_BuildsPlanWithBindingsAndPlanSegment()
    {
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        var edge = new PlanEdge(0, "a->b#0", a, b);

        var aPlan = new NodePlan(a, 0, outgoing: new[] { edge });
        var bPlan = new NodePlan(
            b,
            1,
            inputNodes: new INodeComponent[] { a },
            incoming: new[] { edge },
            isSink: true);

        var plan = new GraphPlan(
            GraphMode.Dag,
            GraphCapabilities.ForkJoin | GraphCapabilities.JoinPolicies,
            new[] { bPlan, aPlan },
            new[] { edge },
            Array.Empty<LoopRegion>());

        var segment = new PlanSegment { Plan = plan };
        var compileBindings = new Dictionary<INodeComponent, NodeCompileInfo>
        {
            [a] = NodeCompileInfo.Create(0),
            [b] = NodeCompileInfo.Create(1, inputNodes: new INodeComponent[] { a }),
        };

        var graph = CompiledGraph.Create(
            entries: new CompileSegment[] { segment },
            plan: plan,
            compileBindings: compileBindings);

        Assert.AreEqual(GraphMode.Dag, graph.Mode);
        Assert.AreEqual(
            GraphCapabilities.ForkJoin | GraphCapabilities.JoinPolicies,
            graph.Capabilities);
        Assert.HasCount(1, graph.Entries);
        Assert.AreSame(segment, graph.Entries[0]);
        Assert.AreSame(plan, segment.Plan);

        Assert.IsTrue(graph.TryGetNodePlan(b, out var nodePlan));
        Assert.AreSame(bPlan, nodePlan);
        Assert.AreEqual(JoinPolicyKind.Single, nodePlan!.JoinPolicy);

        Assert.IsTrue(graph.TryGetCompileInfo(a, out var compileInfo));
        Assert.AreEqual(0, compileInfo!.Order);

        var asInterface = (IExecutionPlan)plan;
        CollectionAssert.AreEqual(new INodeComponent[] { a, b }, asInterface.Nodes.ToArray());
        Assert.HasCount(1, asInterface.Edges);
        Assert.HasCount(0, asInterface.Loops);
    }

    [TestMethod]
    public void ExternalCompiler_FactoryDerivesLegacyBindingsFromPlan()
    {
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        var edge = new PlanEdge(0, "a->b#0", a, b);
        var plan = new GraphPlan(
            GraphMode.SeriesParallel,
            GraphCapabilities.ForkJoin,
            new[]
            {
                new NodePlan(a, 0, outgoing: new[] { edge }),
                new NodePlan(b, 1, inputNodes: new INodeComponent[] { a }, incoming: new[] { edge }),
            },
            new[] { edge },
            Array.Empty<LoopRegion>());

        var graph = CompiledGraph.Create(entries: null, plan: plan);

        Assert.AreEqual(GraphMode.SeriesParallel, graph.Mode);
        Assert.IsTrue(graph.TryGetCompileInfo(b, out var info));
        Assert.AreEqual(1, info!.Order);
        Assert.IsNotNull(info.InputNodes, "a join with one source is still a join input for the legacy table");
        CollectionAssert.AreEqual(new INodeComponent[] { a }, info.InputNodes!.ToArray());
        Assert.IsTrue(graph.TryGetNodePlan(a, out _), "factory should default PlanBindings from the plan");
    }

    [TestMethod]
    public void PnfjCompiledGraph_KeepsModeAndHasNoPlan()
    {
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        ProbeGraph.Wire(a, b);

        var graph = ProbeGraph.Compile(a);

        Assert.AreEqual(GraphMode.Pnfj, graph.Mode);
        Assert.AreEqual(
            GraphCapabilities.ForkJoin | GraphCapabilities.Checkpoint |
            GraphCapabilities.Redirect | GraphCapabilities.ParallelBranches,
            graph.Capabilities);
        Assert.IsFalse(graph.TryGetNodePlan(a, out var plan));
        Assert.IsNull(plan);
        Assert.IsTrue(graph.TryGetCompileInfo(a, out var info), "the legacy identity table still works");
        Assert.IsNotNull(info);
    }

    [TestMethod]
    public void ActivationMask_TracksSetBitsAcrossWords()
    {
        var mask = new ActivationMask(70);

        Assert.AreEqual(70, mask.Capacity);
        Assert.AreEqual(2, mask.Words.Length);
        Assert.IsFalse(mask.Any);
        Assert.IsFalse(mask.All);

        mask.Set(0);
        mask.Set(63);
        mask.Set(64);
        mask.Set(69);

        Assert.AreEqual(4, mask.Count);
        Assert.IsTrue(mask.IsSet(0));
        Assert.IsTrue(mask.IsSet(63));
        Assert.IsTrue(mask.IsSet(64));
        Assert.IsFalse(mask.IsSet(70));
        Assert.IsFalse(mask.All);

        var all = new ActivationMask(2);
        all.Set(0);
        all.Set(1);
        Assert.IsTrue(all.All);
        Assert.AreEqual(2, all.Count);
    }

    [TestMethod]
    public void JoinAndLoopSignals_AreCompileTimeQueries()
    {
        var join = new ProvideJoinPolicySignal();
        Assert.AreEqual(EngineSignalKind.ProvideJoinPolicy, join.Kind);
        Assert.AreEqual(EngineSignalPhase.Compile, join.Phase);
        Assert.AreEqual(EngineSignalDirection.EngineToComponent, join.Direction);
        Assert.IsTrue(typeof(IEngineSignal<JoinPolicyKind?>).IsAssignableFrom(join.GetType()));

        var loop = new ProvideLoopPolicySignal();
        Assert.AreEqual(EngineSignalKind.ProvideLoopPolicy, loop.Kind);
        Assert.AreEqual(EngineSignalPhase.Compile, loop.Phase);
        Assert.AreEqual(EngineSignalDirection.EngineToComponent, loop.Direction);
        Assert.IsTrue(typeof(IEngineSignal<LoopPolicyOptions?>).IsAssignableFrom(loop.GetType()));

        Assert.AreNotEqual((int)EngineSignalKind.NodeProgressReport, (int)EngineSignalKind.ProvideJoinPolicy);
    }

    [TestMethod]
    public void CompilePlanOptions_DefaultsToAutoMode()
    {
        var options = new CompilePlanOptions();

        Assert.IsNull(options.RequestedMode);
        Assert.IsFalse(options.AllowUnboundedCycles);
        Assert.AreEqual(1000, options.DefaultMaxLoopIterations);
        Assert.IsNull(options.JoinPolicyResolver);
        Assert.IsNull(options.LoopPolicyResolver);
    }

    [TestMethod]
    public void TokenRecords_CarryIdentityAndValue()
    {
        var token = new WorkflowToken(TokenId: 7, RootTokenId: 3, Iteration: 2, PassEpoch: 1, EdgeId: 9, SourceNode: null);
        var output = new TokenOutput(token, "value");

        Assert.AreEqual(7, output.Token.TokenId);
        Assert.AreEqual(3, output.Token.RootTokenId);
        Assert.AreEqual(2, output.Token.Iteration);
        Assert.AreEqual(9, output.Token.EdgeId);
        Assert.AreEqual("value", output.Value);
    }
}
