using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Text;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 3: the immutable engine graph built from a general plan. These tests pin the structural contract — dense,
/// stable ids, read-only collections, no component references, linear build cost, and a self-healing plan after
/// deserialization — without migrating the executor to it yet.
/// </summary>
[TestClass]
public class EngineGraphTests
{
    private static readonly Type[] GraphTypes =
    [
        typeof(EngineGraph),
        typeof(EngineNode),
        typeof(EngineSlot),
        typeof(EngineEdge),
        typeof(EngineLoopRegion),
        typeof(EngineLoopEntry),
    ];

    private static GraphPlan CompilePlan(GraphSpec spec, GraphMode mode)
        => PlanRuntimeHarness.PlanOf(PlanRuntimeHarness.Compile(spec, mode));

    private static EngineGraph EngineOf(GraphPlan plan) => ((IEngineGraphPlan)plan).EngineGraph;

    // ── 1. id 密集且与计划顺序对齐 ─────────────────────────────────────────

    [TestMethod]
    public void EngineGraph_IdsAreDenseAndMatchPlanOrders()
    {
        var plan = CompilePlan(GraphFixtures.Diamond(), GraphMode.Dag);
        var graph = EngineOf(plan);

        Assert.HasCount(plan.Nodes.Count, graph.Nodes);
        Assert.HasCount(plan.Edges.Count, graph.Edges);
        Assert.AreEqual(plan.Nodes.Count, graph.NodeCount);
        Assert.AreEqual(plan.Edges.Count, graph.EdgeCount);
        Assert.AreEqual(0, graph.RegionCount);
        Assert.IsFalse(graph.IsEmpty);

        for (var i = 0; i < plan.Nodes.Count; i++)
        {
            var node = graph.Nodes[i];
            Assert.AreEqual(i, node.Id, "node id is the dense index");
            Assert.AreSame(node, graph.NodeOf(i));

            Assert.IsTrue(plan.TryGetNodePlan(plan.Nodes[i], out var nodePlan));
            Assert.AreEqual(nodePlan!.Order, node.Order, "Order comes from the node plan");
            Assert.AreEqual(i, node.Order, "a compiled plan normalizes Nodes to Order");
        }

        for (var i = 0; i < plan.Edges.Count; i++)
        {
            var planEdge = plan.Edges[i];
            Assert.AreEqual(planEdge.Id, graph.Edges[i].Id);
            Assert.AreSame(graph.Edges[i], graph.EdgeOf(planEdge.Id));
            Assert.AreEqual(planEdge.Key, graph.EdgeOf(planEdge.Id).Key);
        }

        for (var i = 0; i < graph.SlotCount; i++)
        {
            Assert.AreEqual(i, graph.SlotOf(i).Id);
            Assert.AreSame(graph.Slots[i], graph.SlotOf(i));
        }
    }

    [TestMethod]
    public void EngineGraph_ExternalPlan_KeepsOrderDistinctFromId()
    {
        var a = new PlainNode("a");
        var b = new PlainNode("b");
        var edge = new PlanEdge(0, "a->b#0", a, b);
        var plans = new Dictionary<INodeComponent, NodePlan>(
            VeloxDev.WorkflowSystem.StandardEx.WorkflowReferenceEqualityComparer<INodeComponent>.Instance)
        {
            [a] = new NodePlan(a, order: 0, outgoing: new[] { edge }),
            [b] = new NodePlan(b, order: 1, incoming: new[] { edge }, isSink: true),
        };

        // 节点列表故意逆序：id 是列表下标，Order 仍是节点计划里的逻辑顺序。
        var plan = new ExternalPlan(new INodeComponent[] { b, a }, new[] { edge }, Array.Empty<LoopRegion>(), plans);
        var graph = EngineGraphCompiler.Build(plan);

        Assert.AreEqual(0, graph.NodeOf(0).Id);
        Assert.AreEqual(b, plan.Nodes[0]);
        Assert.AreEqual(1, graph.NodeOf(0).Order, "b's plan order is 1 even though its dense id is 0");
        Assert.AreEqual(0, graph.NodeOf(1).Order, "a's plan order is 0 even though its dense id is 1");
        Assert.AreEqual(1, graph.EdgeOf(0).SenderNodeId, "the sender a has dense id 1");
        Assert.AreEqual(0, graph.EdgeOf(0).ReceiverNodeId, "the receiver b has dense id 0");
    }

    // ── 2. 同一拓扑重新编译得到同一组 id ───────────────────────────────────

    [TestMethod]
    public void EngineGraph_RecompilingTheSameTopology_ProducesIdenticalIds()
    {
        var first = EngineOf(CompilePlan(GraphFixtures.NestedLoopsWithJoin(), GraphMode.Cyclic));
        var second = EngineOf(CompilePlan(GraphFixtures.NestedLoopsWithJoin(), GraphMode.Cyclic));

        Assert.AreEqual(Signature(first), Signature(second),
            "same topology must yield identical node/edge/region/slot ids");
    }

    // ── 3. 公开面不可变 ───────────────────────────────────────────────────

    [TestMethod]
    public void EngineGraph_PublicPropertiesHaveNoSetters()
    {
        foreach (var type in GraphTypes)
        {
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                Assert.IsNull(
                    property.GetSetMethod(nonPublic: false),
                    type.Name + "." + property.Name + " must not have a public setter");
            }
        }
    }

    [TestMethod]
    public void EngineGraph_PublicMethodsAreNotMutationApis()
    {
        string[] verbs = ["Add", "Remove", "Clear", "Insert", "Set", "Update", "Mutate"];

        foreach (var type in GraphTypes)
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (method.IsSpecialName) continue;   // property getters
                foreach (var verb in verbs)
                {
                    Assert.IsFalse(
                        method.Name.Contains(verb, StringComparison.Ordinal),
                        type.Name + "." + method.Name + " looks like a mutation API");
                }
            }
        }
    }

    [TestMethod]
    public void EngineGraph_CollectionsAreReadOnly()
    {
        var graph = EngineOf(CompilePlan(GraphFixtures.IrreducibleScc(), GraphMode.Cyclic));
        Assert.IsGreaterThan(0, graph.RegionCount);
        Assert.IsGreaterThan(0, graph.Regions[0].Entries.Count);

        var instances = new List<object>
        {
            graph,
            graph.Nodes[0],
            graph.Slots[0],
            graph.Edges[0],
            graph.Regions[0],
            graph.Regions[0].Entries[0],
        };

        foreach (var instance in instances)
        {
            foreach (var property in instance.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.PropertyType == typeof(string)) continue;
                if (!typeof(IEnumerable).IsAssignableFrom(property.PropertyType)) continue;
                if (property.GetValue(instance) is not IList list) continue;

                Assert.IsTrue(list.IsReadOnly,
                    instance.GetType().Name + "." + property.Name + " must be read-only");
                Assert.AreEqual(
                    typeof(ReadOnlyCollection<>),
                    list.GetType().GetGenericTypeDefinition(),
                    instance.GetType().Name + "." + property.Name + " must wrap an array in ReadOnlyCollection");
            }
        }

        // 直接向下转型也不能改：底层没有 List<T>。
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList)graph.Nodes).Add(graph.Nodes[0]));
    }

    // ── 4. 公开面不出现组件 / 可观察集合 ───────────────────────────────────

    [TestMethod]
    public void EngineGraph_ContainsNoComponentOrObservableCollectionReferences()
    {
        foreach (var type in GraphTypes)
        {
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                Assert.IsFalse(
                    ReferencesForbiddenType(property.PropertyType),
                    type.Name + "." + property.Name + " exposes " + property.PropertyType);
            }

            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                Assert.IsFalse(
                    ReferencesForbiddenType(method.ReturnType),
                    type.Name + "." + method.Name + " returns " + method.ReturnType);
                foreach (var parameter in method.GetParameters())
                {
                    Assert.IsFalse(
                        ReferencesForbiddenType(parameter.ParameterType),
                        type.Name + "." + method.Name + " takes " + parameter.ParameterType);
                }
            }
        }
    }

    // ── 5. 线性构建 ───────────────────────────────────────────────────────

    [TestMethod]
    public void EngineGraph_BuildsInLinearPasses()
    {
        var plan = CompilePlan(GraphFixtures.NestedLoopsWithJoin(), GraphMode.Cyclic);

        EngineGraphCompiler.BuildCore(plan);

        Assert.AreEqual(2 * plan.Edges.Count, EngineGraphCompiler.LastEdgeVisits,
            "exactly two edge passes: count/endpoints, then fill");
        Assert.AreEqual(plan.Nodes.Count, EngineGraphCompiler.LastNodeVisits,
            "exactly one node-plan pass; no per-node edge scan");
    }

    [TestMethod]
    public void EngineGraph_LargeLinearGraph_BuildsQuicklyAndAllocatesLinearly()
    {
        const int nodeCount = 10_000;
        var nodes = new INodeComponent[nodeCount];
        for (var i = 0; i < nodeCount; i++) nodes[i] = new PlainNode("n" + i);

        var edges = new PlanEdge[nodeCount - 1];
        for (var i = 0; i < edges.Length; i++)
            edges[i] = new PlanEdge(i, "n" + i + "->n" + (i + 1) + "#0", nodes[i], nodes[i + 1]);

        var plan = new ExternalPlan(nodes, edges, Array.Empty<LoopRegion>());
        var before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();

        var graph = EngineGraphCompiler.Build(plan);

        watch.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.AreEqual(nodeCount, graph.NodeCount);
        Assert.AreEqual(nodeCount - 1, graph.EdgeCount);
        Assert.AreEqual(0, graph.NodeOf(0).Order);
        Assert.AreEqual(nodeCount - 1, graph.NodeOf(nodeCount - 1).Order);
        Assert.HasCount(1, graph.NodeOf(0).Outgoing);
        Assert.IsTrue(graph.NodeOf(nodeCount - 1).IsSink);
        Assert.IsLessThan(5_000, watch.ElapsedMilliseconds, "10k nodes must build in seconds, not minutes");
        Assert.IsLessThan(64_000_000L, allocated, "the build must stay linear in memory");
        Assert.AreEqual(2 * edges.Length, EngineGraphCompiler.LastEdgeVisits);
        Assert.AreEqual(nodeCount, EngineGraphCompiler.LastNodeVisits);
    }

    // ── 6. 合成缺失节点计划 / 外部计划首次使用 ─────────────────────────────

    [TestMethod]
    public void EngineGraph_MissingNodePlans_AreSynthesized()
    {
        var a = new PlainNode("a");
        var b = new PlainNode("b");
        var j = new PlainNode("j");
        var conditional = new PlanEdge(0, "a->j#0", a, j, isConditional: true);
        var plain = new PlanEdge(1, "b->j#0", b, j);
        var sa = new PlanEdge(2, "a->b#0", a, b);

        // 无 NodePlan 表：引擎按入边自己合成。
        var plan = new ExternalPlan(
            new INodeComponent[] { a, b, j }, new[] { conditional, plain, sa }, Array.Empty<LoopRegion>());
        var graph = EngineGraphCompiler.Build(plan);

        var join = graph.Nodes[2];
        Assert.AreEqual(JoinPolicyKind.WaitAll, join.JoinPolicy, "two incoming edges default to WaitAll");
        Assert.AreEqual(1, join.Activation.Count, "only the conditional incoming edge is marked");
        Assert.IsTrue(join.Activation.IsSet(0));
        Assert.IsFalse(join.Activation.IsSet(1));
        Assert.AreEqual(2, join.Order, "a synthesized plan uses the dense index as Order");
        CollectionAssert.AreEqual(new[] { 0, 1 }, join.InputNodes.ToArray(), "distinct senders in plan order");
        Assert.IsTrue(join.IsSink);
        Assert.IsFalse(graph.NodeOf(2).Incoming.Count == 0);
        Assert.AreEqual(2, join.Incoming.Count);
    }

    [TestMethod]
    public void EngineGraph_ExternalPlan_BuildsOnFirstUse()
    {
        var a = new PlainNode("a");
        var b = new PlainNode("b");
        var edge = new PlanEdge(0, "a->b#0", a, b);
        var plan = new LazyExternalPlan(new INodeComponent[] { a, b }, new[] { edge });

        Assert.IsNull(plan.CachedGraph, "nothing is built before first use");

        var first = EngineGraphCompiler.Build(plan);
        Assert.IsNotNull(plan.CachedGraph);
        Assert.AreSame(first, plan.CachedGraph);

        var second = EngineGraphCompiler.Build(plan);
        Assert.AreSame(first, second, "the external plan rebuilds nothing on reuse");
    }

    // ── 7. 归档计划读回后重建，缺 LoopPath 时从区域体反推 ─────────────────

    [TestMethod]
    public void EngineGraph_DeserializedPlan_RebuildsTheSameGraph()
    {
        var original = CompilePlan(GraphFixtures.NestedLoopsWithJoin(), GraphMode.Cyclic);
        var originalGraph = EngineOf(original);

        var restored = SimulateArchiveRoundTrip(original);
        var restoredGraph = ((IEngineGraphPlan)restored).EngineGraph;

        Assert.IsNotNull(restoredGraph);
        Assert.AreEqual(originalGraph.NodeCount, restoredGraph.NodeCount);
        Assert.AreEqual(originalGraph.EdgeCount, restoredGraph.EdgeCount);
        Assert.AreEqual(originalGraph.RegionCount, restoredGraph.RegionCount);
        Assert.AreEqual(Signature(originalGraph), Signature(restoredGraph),
            "a deserialized plan rebuilds the same ids and structure");
    }

    [TestMethod]
    public void EngineGraph_ArchivedPlanWithEmptyLoopPath_DerivesPathFromRegionBodies()
    {
        var a = new PlainNode("a");
        var b = new PlainNode("b");
        var ab = new PlanEdge(0, "a->b#0", a, b);
        var ba = new PlanEdge(1, "b->a#0", b, a, isBackEdge: true, loopRegionId: 0);
        var aPlan = new NodePlan(a, order: 0, incoming: new[] { ba }, outgoing: new[] { ab });
        var bPlan = new NodePlan(b, order: 1, incoming: new[] { ab }, outgoing: new[] { ba });
        var plans = new Dictionary<INodeComponent, NodePlan>(
            VeloxDev.WorkflowSystem.StandardEx.WorkflowReferenceEqualityComparer<INodeComponent>.Instance)
        {
            [a] = aPlan,
            [b] = bPlan,
        };

        var region = new LoopRegion(
            0,
            a,
            new INodeComponent[] { a, b },
            new[] { ba },
            maxIterations: 1000,
            policy: LoopPolicyKind.While,
            parentId: -1,
            depth: 0,
            kind: LoopRegionKind.Natural);

        var plan = new ExternalPlan(new INodeComponent[] { a, b }, new[] { ab, ba }, new[] { region }, plans);
        var graph = EngineGraphCompiler.Build(plan);

        CollectionAssert.AreEqual(new[] { 0 }, graph.NodeOf(0).LoopPath.ToArray(), "a is inside region 0");
        CollectionAssert.AreEqual(new[] { 0 }, graph.NodeOf(1).LoopPath.ToArray(), "b is inside region 0");
        Assert.AreEqual(0, graph.NodeOf(0).InnermostRegionId);
        Assert.AreEqual(0, graph.NodeOf(0).HeaderRegionId, "a heads region 0");
        Assert.AreEqual(-1, graph.NodeOf(1).HeaderRegionId);
        Assert.AreEqual(0, graph.RegionOf(0).HeaderNodeId);
        CollectionAssert.AreEqual(new[] { 0, 1 }, graph.RegionOf(0).Body.ToArray());
        CollectionAssert.AreEqual(new[] { 1 }, graph.RegionOf(0).BackEdges.ToArray());
    }

    // ── 8. 槽 id 分配与边共享 ─────────────────────────────────────────────

    [TestMethod]
    public void EngineGraph_SlotIdsAreStableAndSharedByEdges()
    {
        var s = new ProbeNode("s");
        var a = new ProbeNode("a");
        var j = new ProbeNode("j");

        var sa = new PlanEdge(0, "s->a#0", s, a, senderSlot: s.Output, receiverSlot: a.Input);
        var sj = new PlanEdge(1, "s->j#0", s, j, senderSlot: s.Output, receiverSlot: j.Input);
        var aj = new PlanEdge(2, "a->j#0", a, j, senderSlot: a.Output, receiverSlot: j.Input);

        var plans = new Dictionary<INodeComponent, NodePlan>(
            VeloxDev.WorkflowSystem.StandardEx.WorkflowReferenceEqualityComparer<INodeComponent>.Instance)
        {
            [s] = new NodePlan(s, order: 0, outgoing: new[] { sa, sj }),
            [a] = new NodePlan(a, order: 1, incoming: new[] { sa }, outgoing: new[] { aj }),
            [j] = new NodePlan(j, order: 2, incoming: new[] { sj, aj }, isSink: true),
        };

        var plan = new ExternalPlan(
            new INodeComponent[] { s, a, j }, new[] { sa, sj, aj }, Array.Empty<LoopRegion>(), plans);
        var graph = EngineGraphCompiler.Build(plan);

        // 先按边首次出现：s.Output=0, a.Input=1, j.Input=2, a.Output=3；再按节点槽：s.Input=4, j.Output=5。
        Assert.AreEqual(6, graph.SlotCount);
        Assert.AreEqual(0, graph.EdgeOf(0).SenderSlotId);
        Assert.AreEqual(0, graph.EdgeOf(1).SenderSlotId, "one sender slot is shared by both edges");
        Assert.AreEqual(1, graph.EdgeOf(0).ReceiverSlotId);
        Assert.AreEqual(2, graph.EdgeOf(1).ReceiverSlotId);
        Assert.AreEqual(2, graph.EdgeOf(2).ReceiverSlotId, "one receiver slot is shared by both edges");
        Assert.AreEqual(3, graph.EdgeOf(2).SenderSlotId);

        var sharedSender = graph.SlotOf(0);
        Assert.AreEqual(0, sharedSender.NodeId);
        Assert.AreEqual(EngineSlotRole.Source, sharedSender.Role);
        CollectionAssert.AreEqual(new[] { 0, 1 }, sharedSender.OutgoingEdges.ToArray());
        Assert.HasCount(0, sharedSender.IncomingEdges);

        var sharedReceiver = graph.SlotOf(2);
        Assert.AreEqual(2, sharedReceiver.NodeId);
        Assert.AreEqual(EngineSlotRole.Target, sharedReceiver.Role);
        CollectionAssert.AreEqual(new[] { 1, 2 }, sharedReceiver.IncomingEdges.ToArray());

        CollectionAssert.AreEqual(new[] { 0, 4 }, graph.NodeOf(0).Slots.ToArray());
        CollectionAssert.AreEqual(new[] { 2, 5 }, graph.NodeOf(2).Slots.ToArray());
    }

    // ── 9. 节点 / 边 / 区域映射与 loop entry ──────────────────────────────

    [TestMethod]
    public void EngineGraph_MapsNodesEdgesAndRegionsToThePlan()
    {
        var spec = GraphFixtures.NestedLoopsWithJoin();
        var plan = CompilePlan(spec, GraphMode.Cyclic);
        var graph = EngineOf(plan);

        var nodeIdOf = new Dictionary<INodeComponent, int>(
            VeloxDev.WorkflowSystem.StandardEx.WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        for (var i = 0; i < plan.Nodes.Count; i++) nodeIdOf[plan.Nodes[i]] = i;

        Assert.HasCount(plan.Nodes.Count, graph.Nodes);
        for (var i = 0; i < graph.NodeCount; i++)
        {
            var node = graph.Nodes[i];
            foreach (var edgeId in node.Incoming)
                Assert.AreEqual(node.Id, graph.EdgeOf(edgeId).ReceiverNodeId);
            foreach (var edgeId in node.Outgoing)
                Assert.AreEqual(node.Id, graph.EdgeOf(edgeId).SenderNodeId);

            Assert.IsTrue(plan.TryGetNodePlan(plan.Nodes[i], out var nodePlan));
            CollectionAssert.AreEqual(nodePlan!.LoopPath.ToArray(), node.LoopPath.ToArray());
            CollectionAssert.AreEqual(
                nodePlan.InputNodes.Select(input => nodeIdOf[input]).ToArray(), node.InputNodes.ToArray());
        }

        for (var i = 0; i < graph.EdgeCount; i++)
        {
            var planEdge = plan.Edges[i];
            var engineEdge = graph.EdgeOf(planEdge.Id);
            Assert.AreEqual(nodeIdOf[planEdge.Sender], engineEdge.SenderNodeId);
            Assert.AreEqual(nodeIdOf[planEdge.Receiver], engineEdge.ReceiverNodeId);
            Assert.AreEqual(planEdge.IsConditional, engineEdge.IsConditional);
            Assert.AreEqual(planEdge.IsBackEdge, engineEdge.IsBackEdge);
            Assert.AreEqual(planEdge.RequiresRuntimeValidation, engineEdge.RequiresRuntimeValidation);
            Assert.AreEqual(planEdge.LoopRegionId, engineEdge.LoopRegionId);
        }

        for (var i = 0; i < graph.RegionCount; i++)
        {
            var planRegion = plan.Loops[i];
            var engineRegion = graph.RegionOf(planRegion.Id);
            Assert.AreEqual(planRegion.Id, engineRegion.Id);
            Assert.AreEqual(nodeIdOf[planRegion.Header], engineRegion.HeaderNodeId);
            Assert.AreEqual(planRegion.ParentId, engineRegion.ParentId);
            Assert.AreEqual(planRegion.Depth, engineRegion.Depth);
            Assert.AreEqual(planRegion.Kind, engineRegion.Kind);
            CollectionAssert.AreEqual(planRegion.Body.Select(n => nodeIdOf[n]).ToArray(), engineRegion.Body.ToArray());
            CollectionAssert.AreEqual(
                planRegion.BackEdges.Select(e => e.Id).ToArray(), engineRegion.BackEdges.ToArray());

            var children = plan.Loops.Where(r => r.ParentId == planRegion.Id).Select(r => r.Id).ToArray();
            CollectionAssert.AreEqual(children, engineRegion.ChildRegions.ToArray());
        }
    }

    [TestMethod]
    public void EngineGraph_MapsLoopEntries()
    {
        var plan = CompilePlan(GraphFixtures.IrreducibleScc(), GraphMode.Cyclic);
        var graph = EngineOf(plan);

        Assert.AreEqual(LoopRegionKind.CyclicCluster, graph.Regions[0].Kind);
        var planRegion = plan.Loops.Single(region => region.Kind == LoopRegionKind.CyclicCluster);
        var engineRegion = graph.RegionOf(planRegion.Id);

        Assert.HasCount(planRegion.Entries.Count, engineRegion.Entries);
        for (var i = 0; i < planRegion.Entries.Count; i++)
        {
            var planEntry = planRegion.Entries[i];
            var engineEntry = engineRegion.Entries[i];
            Assert.AreEqual(planEntry.Id, engineEntry.Id);
            Assert.AreEqual(planEntry.MaxIterations, engineEntry.MaxIterations);
            Assert.AreEqual(planEntry.Policy, engineEntry.Policy);
            CollectionAssert.AreEqual(planEntry.ParentEntryIds.ToArray(), engineEntry.ParentEntryIds.ToArray());
            CollectionAssert.AreEqual(
                planEntry.BackEdges.Select(e => e.Id).ToArray(), engineEntry.BackEdges.ToArray());
        }

        var nodeWithEntries = plan.Nodes
            .Select((node, index) => (node, index))
            .First(pair => plan.TryGetNodePlan(pair.node, out var np) && np!.LoopEntryIds.Count > 0);

        Assert.IsTrue(plan.TryGetNodePlan(nodeWithEntries.node, out var nodePlan));
        CollectionAssert.AreEqual(
            nodePlan!.LoopEntryIds.ToArray(), graph.NodeOf(nodeWithEntries.index).LoopEntryIds.ToArray());
    }

    // ── 10. 引擎图不进归档 ────────────────────────────────────────────────

    [TestMethod]
    public void EngineGraphField_IsNotArchived()
    {
        var field = typeof(GraphPlan).GetField("_engineGraph", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.IsNotNull(field, "the engine graph lives in a private field");
        Assert.IsNull(
            field!.GetCustomAttribute<VeloxPropertyAttribute>(),
            "the engine graph must not be a [VeloxProperty]; it is derived, not archived");

        var segment = new PlanSegment();
        Assert.IsTrue(typeof(IEngineGraphPlan).IsAssignableFrom(typeof(GraphPlan)),
            "PlanSegment.Plan carries the engine graph through IEngineGraphPlan");
        _ = segment;
    }

    // ── helpers ───────────────────────────────────────────────────────────

    private static GraphPlan SimulateArchiveRoundTrip(GraphPlan original)
    {
        // 归档读回没有构造器：字段已经填好，_bindings 与引擎图靠 [OnDeserialized] 重建。
        var restored = (GraphPlan)RuntimeHelpers.GetUninitializedObject(typeof(GraphPlan));
        foreach (var name in new[] { "_mode", "_capabilities", "_nodes", "_nodePlans", "_edges", "_loops" })
        {
            var field = typeof(GraphPlan).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
            field.SetValue(restored, field.GetValue(original));
        }

        var onDeserialized = typeof(GraphPlan).GetMethod(
            "OnDeserialized", BindingFlags.NonPublic | BindingFlags.Instance)!;
        onDeserialized.Invoke(restored, [new StreamingContext()]);
        return restored;
    }

    private static string Signature(EngineGraph graph)
    {
        var builder = new StringBuilder();
        foreach (var node in graph.Nodes)
        {
            builder.Append("N").Append(node.Id).Append('=').Append(node.Order).Append(';');
            Append(builder, node.Incoming);
            Append(builder, node.Outgoing);
            Append(builder, node.InputNodes);
            Append(builder, node.Slots);
            Append(builder, node.LoopPath);
            Append(builder, node.LoopEntryIds);
            builder.Append((int)node.JoinPolicy).Append(',').Append(node.InnermostRegionId).Append(',')
                .Append(node.HeaderRegionId).Append(',').Append(node.IsSink).Append('|');
        }

        foreach (var edge in graph.Edges)
        {
            builder.Append("E").Append(edge.Id).Append('=').Append(edge.Key).Append(':')
                .Append(edge.SenderNodeId).Append(',').Append(edge.ReceiverNodeId).Append(',')
                .Append(edge.SenderSlotId).Append(',').Append(edge.ReceiverSlotId).Append(',')
                .Append((int)edge.LoopRegionId).Append('|');
        }

        foreach (var region in graph.Regions)
        {
            builder.Append("R").Append(region.Id).Append('=').Append(region.HeaderNodeId).Append(',')
                .Append(region.ParentId).Append(',').Append(region.Depth).Append(',')
                .Append((int)region.Kind).Append(';');
            Append(builder, region.Body);
            Append(builder, region.BackEdges);
            Append(builder, region.ChildRegions);
            foreach (var entry in region.Entries)
            {
                builder.Append("e").Append(entry.Id).Append('=').Append(entry.HeaderNodeId).Append(';');
                Append(builder, entry.Body);
                Append(builder, entry.BackEdges);
                Append(builder, entry.ParentEntryIds);
            }

            builder.Append('|');
        }

        return builder.ToString();
    }

    private static void Append(StringBuilder builder, IReadOnlyList<int> values)
    {
        builder.Append('[');
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0) builder.Append(',');
            builder.Append(values[i]);
        }

        builder.Append(']');
    }

    private static bool ReferencesForbiddenType(Type type)
    {
        if (type.IsArray) return ReferencesForbiddenType(type.GetElementType()!);
        if (type == typeof(INodeComponent) || type == typeof(ISlotComponent) ||
            type == typeof(ITreeComponent) || type == typeof(ILinkComponent)) return true;

        if (type.IsGenericType)
        {
            if (type.GetGenericTypeDefinition() == typeof(ObservableCollection<>)) return true;
            foreach (var argument in type.GetGenericArguments())
                if (ReferencesForbiddenType(argument)) return true;
        }

        return false;
    }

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
                VeloxDev.WorkflowSystem.StandardEx.WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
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

    private sealed class LazyExternalPlan : IExecutionPlan, IEngineGraphPlan
    {
        public LazyExternalPlan(IReadOnlyList<INodeComponent> nodes, IReadOnlyList<PlanEdge> edges)
        {
            Nodes = nodes;
            Edges = edges;
        }

        public EngineGraph? CachedGraph { get; private set; }

        public GraphMode Mode => GraphMode.Dag;

        public GraphCapabilities Capabilities => GraphCapabilities.ForkJoin;

        public IReadOnlyList<INodeComponent> Nodes { get; }

        public IReadOnlyList<PlanEdge> Edges { get; }

        public IReadOnlyList<LoopRegion> Loops => [];

        public IReadOnlyList<PlanDiagnostic> Diagnostics => [];

        public EngineGraph EngineGraph => CachedGraph ??= EngineGraphCompiler.BuildCore(this);

        public bool TryGetNodePlan(INodeComponent node, out NodePlan? plan)
        {
            plan = null;
            return false;
        }
    }
}
