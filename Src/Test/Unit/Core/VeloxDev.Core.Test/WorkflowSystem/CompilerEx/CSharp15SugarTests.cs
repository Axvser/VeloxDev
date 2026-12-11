using System;
using System.Collections.Generic;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx;

/// <summary>
/// The C# 15 indexer sugar over <see cref="NodeInput"/>, <see cref="GraphPlan"/>, <see cref="CompiledGraph"/>,
/// <see cref="EngineGraph"/>, <see cref="ISharedVariables"/> and <see cref="ITreeComponent"/>: it returns the
/// projected value, throws on a failed projection, and leaves the canonical <c>TryGet*</c> members unchanged.
/// </summary>
[TestClass]
public class CSharp15SugarTests
{
    private static InputArrival Arrival(INodeComponent? source, int edgeId, object? value = null)
        => new(source, edgeId, null, value);

    // ── NodeInput ──────────────────────────────────────────────────────────

    [TestMethod]
    public void NodeInput_Indexers_ReturnTheProjectedValues()
    {
        var left = new ProbeNode("left");
        var right = new ProbeNode("right");
        var input = NodeInput.Many(new[] { Arrival(left, 7, "L"), Arrival(right, 8, "R") });

        Assert.AreEqual("L", input[left]);
        Assert.AreEqual("R", input[right]);
        Assert.AreEqual("L", input[7]);
        Assert.AreEqual("R", input[8]);
    }

    [TestMethod]
    public void NodeInput_Indexers_ThrowWhenTheProjectionIsMissingOrAmbiguous()
    {
        var source = new ProbeNode("source");
        var ambiguousNode = NodeInput.Many(new[]
        {
            Arrival(source, 1, "first"),
            Arrival(source, 2, "second"),
        });
        var ambiguousEdge = NodeInput.Many(new[]
        {
            Arrival(source, 4, "x"),
            Arrival(source, 4, "y"),
        });

        Assert.ThrowsExactly<KeyNotFoundException>(() => { _ = ambiguousNode[source]; });
        Assert.ThrowsExactly<KeyNotFoundException>(() => { _ = ambiguousEdge[4]; });
        Assert.ThrowsExactly<KeyNotFoundException>(() => { _ = NodeInput.Empty[source]; });
        Assert.ThrowsExactly<KeyNotFoundException>(() => { _ = NodeInput.Empty[99]; });
    }

    [TestMethod]
    public void NodeInput_TryGetMembers_StillReportFailureInsteadOfThrowing()
    {
        var source = new ProbeNode("source");
        var input = NodeInput.Many(new[]
        {
            Arrival(source, 1, "first"),
            Arrival(source, 2, "second"),
        });

        Assert.IsFalse(input.TryGetNode(source, out var nodeValue));
        Assert.IsNull(nodeValue);
        Assert.IsFalse(input.TryGetEdge(5, out var edgeValue));
        Assert.IsNull(edgeValue);
    }

    // ── GraphPlan / CompiledGraph ──────────────────────────────────────────

    private static GraphPlan BuildPlan(out INodeComponent first, out INodeComponent second, out PlanEdge edge)
    {
        first = new PlainNode("a");
        second = new PlainNode("b");
        edge = new PlanEdge(0, "a->b#0", first, second);

        return new GraphPlan(
            GraphMode.Pnfj,
            GraphCapabilities.None,
            new[]
            {
                new NodePlan(first, order: 0, outgoing: new[] { edge }),
                new NodePlan(second, order: 1, incoming: new[] { edge }, isSink: true),
            },
            new[] { edge },
            Array.Empty<LoopRegion>());
    }

    [TestMethod]
    public void GraphPlan_Indexers_ReturnThePlanEntryAndTheKeyedEdge()
    {
        var plan = BuildPlan(out var first, out var second, out var edge);

        Assert.IsTrue(plan.TryGetNodePlan(first, out var firstPlan));
        Assert.IsTrue(plan.TryGetNodePlan(second, out var secondPlan));
        Assert.AreSame(firstPlan, plan[first]);
        Assert.AreSame(secondPlan, plan[second]);
        Assert.AreSame(edge, plan[edge.Key]);
    }

    [TestMethod]
    public void GraphPlan_Indexers_ThrowWhenTheLookupFails()
    {
        var plan = BuildPlan(out var first, out _, out _);

        Assert.ThrowsExactly<KeyNotFoundException>(() => { _ = plan[new PlainNode("absent")]; });
        Assert.ThrowsExactly<KeyNotFoundException>(() => { _ = plan["no-such-key"]; });
        Assert.IsTrue(plan.TryGetNodePlan(first, out _), "TryGetNodePlan keeps its no-throw contract");
    }

    [TestMethod]
    public void CompiledGraph_Indexer_ReturnsTheNodePlan()
    {
        var plan = BuildPlan(out var first, out var second, out _);
        var graph = CompiledGraph.Create(plan);

        Assert.AreSame(plan[first], graph[first]);
        Assert.AreSame(plan[second], graph[second]);
        Assert.ThrowsExactly<KeyNotFoundException>(() => { _ = graph[new PlainNode("absent")]; });
    }

    // ── EngineGraph ────────────────────────────────────────────────────────

    [TestMethod]
    public void EngineGraph_NamedLookups_MatchTheOfMembers()
    {
        var engine = ((IEngineGraphPlan)PlanRuntimeHarness.PlanOf(
            PlanRuntimeHarness.Compile(GraphFixtures.NestedLoopsWithJoin(), GraphMode.Cyclic))).EngineGraph;

        Assert.AreSame(engine.NodeOf(0), engine.Node(0));
        Assert.AreSame(engine.SlotOf(0), engine.Slot(0));
        Assert.AreSame(engine.EdgeOf(engine.Edges[0].Id), engine.Edge(engine.Edges[0].Id));
        Assert.IsGreaterThan(0, engine.RegionCount);
        Assert.AreSame(engine.RegionOf(0), engine.Region(0));
    }

    [TestMethod]
    public void EngineGraph_NamedLookups_ThrowLikeTheOfMembers()
    {
        var engine = ((IEngineGraphPlan)PlanRuntimeHarness.PlanOf(
            PlanRuntimeHarness.Compile(GraphFixtures.Diamond(), GraphMode.Dag))).EngineGraph;

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = engine.Node(-1); });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = engine.Edge(-1); });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = engine.Slot(-1); });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = engine.Region(-1); });
    }

    [TestMethod]
    public void EngineGraph_WrappedIdIndexers_MatchTheOfMembers()
    {
        var engine = ((IEngineGraphPlan)PlanRuntimeHarness.PlanOf(
            PlanRuntimeHarness.Compile(GraphFixtures.NestedLoopsWithJoin(), GraphMode.Cyclic))).EngineGraph;

        Assert.AreSame(engine.NodeOf(0), engine[new EngineNodeId(0)]);
        Assert.AreSame(engine.SlotOf(0), engine[new EngineSlotId(0)]);
        Assert.AreSame(engine.EdgeOf(engine.Edges[0].Id), engine[new EngineEdgeId(engine.Edges[0].Id)]);
        Assert.AreSame(engine.RegionOf(0), engine[new EngineLoopRegionId(0)]);
    }

    [TestMethod]
    public void EngineGraph_WrappedIdIndexers_ThrowLikeTheOfMembers()
    {
        var engine = ((IEngineGraphPlan)PlanRuntimeHarness.PlanOf(
            PlanRuntimeHarness.Compile(GraphFixtures.Diamond(), GraphMode.Dag))).EngineGraph;

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = engine[new EngineNodeId(-1)]; });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = engine[new EngineEdgeId(-1)]; });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = engine[new EngineSlotId(-1)]; });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = engine[new EngineLoopRegionId(-1)]; });
    }

    // ── Shared variables ───────────────────────────────────────────────────

    [TestMethod]
    public void SharedVariables_Indexer_ReadsAndWrites()
    {
        ISharedVariables variables = new SharedVariables();

        variables["answer"] = 42;
        Assert.AreEqual(42, variables["answer"]);

        variables["nil"] = null;
        Assert.IsNull(variables["nil"]);

        Assert.ThrowsExactly<KeyNotFoundException>(() => { _ = variables["missing"]; });
    }

    [TestMethod]
    public void SharedVariables_Indexer_KeepsTheBclEmptyKeyRule()
    {
        ISharedVariables variables = new SharedVariables();

        variables[string.Empty] = "ignored";
        Assert.ThrowsExactly<KeyNotFoundException>(() => { _ = variables[string.Empty]; });
    }

    private sealed class SharedVariables : ISharedVariables
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

        public void Set(string key, object? value)
        {
            if (string.IsNullOrEmpty(key))
                return;

            _values[key] = value;
        }

        public bool TryGet(string key, out object? value) => _values.TryGetValue(key, out value);
    }

    // ── Tree viewport ──────────────────────────────────────────────────────

    private const double NodeSize = 40d;
    private const double CellSize = 100d;

    [TestMethod]
    public void TreeViewport_Indexer_ReturnsIntersectingNodesReadOnly()
    {
        var tree = Tree((0, 0), (300, 300));

        var picked = tree[new Viewport(-10, -10, 60, 60)];

        Assert.HasCount(1, picked);
        Assert.AreSame(tree.Nodes[0], picked[0]);

        var mutable = (IList<INodeComponent>)picked;
        Assert.IsTrue(mutable.IsReadOnly);
        Assert.ThrowsExactly<NotSupportedException>(() => mutable.Add(tree.Nodes[1]));
    }

    [TestMethod]
    public void TreeViewport_Indexer_EmptyViewportIsEmpty()
    {
        var tree = Tree((0, 0));

        Assert.IsEmpty(tree[new Viewport(0, 0, 0, 0)]);
        Assert.IsEmpty(tree[new Viewport(0, 0, -1, 10)]);
    }

    [TestMethod]
    public void TreeViewport_Indexer_WithoutSpatialMapReportsWhatIsMissing()
    {
        var tree = new TreeDefaultViewModel();

        Assert.ThrowsExactly<ArgumentNullException>(() => { _ = tree[new Viewport(0, 0, 10, 10)]; });
    }

    [TestMethod]
    public void Tree_CreateRunContext_ReturnsTheRunSession()
    {
        var tree = new TreeDefaultViewModel();

        using var run = tree.CreateRunContext();

        Assert.IsNotNull(run.Context);
    }

    // 摆几个节点：左上角在 (left, top)，边长 NodeSize。节点先摆好再开索引，建表时就会把它们收进去。
    private static TreeDefaultViewModel Tree(params (double Left, double Top)[] positions)
    {
        var tree = new TreeDefaultViewModel();
        foreach (var (left, top) in positions)
        {
            tree.Nodes.Add(new NodeDefaultViewModel
            {
                Parent = tree,
                Anchor = new Anchor(left, top, 0),
                Size = new Size { Width = NodeSize, Height = NodeSize },
            });
        }

        tree.EnableMap(CellSize, tree.GetHelper().VisibleItems);
        return tree;
    }
}
