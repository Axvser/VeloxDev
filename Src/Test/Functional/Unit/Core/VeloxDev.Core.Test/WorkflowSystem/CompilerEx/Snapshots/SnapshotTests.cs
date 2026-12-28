using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Snapshots;
using VeloxDev.Extensions.DependencyInjection;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Snapshots;

[TestClass]
public class SnapshotTests
{
    // ── engine scope: shape, exclusions, round trip ──────────────────────────

    [TestMethod]
    public void SnapshotEngineScope_ContainsOnlyPlanNodesAndReferencedSlots()
    {
        var (graph, first, second, output, input) = SnapshotProbeGraph.Linear();
        var extra = new SnapshotNode { Tag = "extra" };
        var tree = SnapshotProbeGraph.TreeWith(graph, first, second, output, input);
        tree.Nodes.Add(extra);

        var snapshot = graph.CaptureEngine();

        Assert.AreEqual(2, snapshot.Components.Count, "only the two plan nodes are captured");
        Assert.AreEqual(2, snapshot.Slots.Count, "only the plan's slots are captured");
        Assert.IsNull(snapshot.Tree);
        Assert.IsEmpty(snapshot.Links);
        Assert.AreEqual(SnapshotScope.Engine, snapshot.Scope);
    }

    [TestMethod]
    public void SnapshotEngineScope_ExcludesTreeLinksAndUiState()
    {
        var (graph, first, second, output, input) = SnapshotProbeGraph.Linear();
        var tree = SnapshotProbeGraph.TreeWith(graph, first, second, output, input);
        first.Anchor = new Anchor(100, 200, 3);
        first.Size = new Size(300, 400);

        var snapshot = graph.CaptureEngine();
        var state = snapshot.Components[0].StateJson;

        Assert.IsFalse(state.Contains("Anchor", StringComparison.Ordinal));
        Assert.IsFalse(state.Contains("Size", StringComparison.Ordinal));
        Assert.IsFalse(state.Contains("Parent", StringComparison.Ordinal));
        Assert.IsFalse(state.Contains("Slots", StringComparison.Ordinal));
        Assert.AreEqual(0, snapshot.Components[0].AnchorX);
        Assert.IsNull(snapshot.Components[0].ParentId);
        Assert.IsFalse(string.IsNullOrEmpty(snapshot.Components[0].RuntimeId), "the live id is captured for diagnosis only");
        Assert.AreEqual("a", first.Tag);
    }

    [TestMethod]
    public void SnapshotEngineScope_RoundTripsPlanAndCheckpoint()
    {
        var (graph, _, _, _, _) = SnapshotProbeGraph.Linear();
        var checkpoint = CheckpointFor(graph);

        var snapshot = graph.CaptureEngine(checkpoint);
        var json = snapshot.Serialize();
        var restoredDocument = WorkflowSnapshotEx.Deserialize(json)!;

        Assert.AreEqual(WorkflowSnapshot.CurrentVersion, restoredDocument.Version);
        Assert.AreEqual(SnapshotScope.Engine, restoredDocument.Scope);
        Assert.AreEqual("run-1", restoredDocument.RunId);
        Assert.IsNotNull(restoredDocument.Plan);
        Assert.AreEqual(1, restoredDocument.Plan!.Edges.Count);
        Assert.AreEqual(2, restoredDocument.Plan.NodePlans.Count);
        Assert.AreEqual("a->b#0", restoredDocument.Plan.Edges[0].Key);
        Assert.AreEqual(1, restoredDocument.Checkpoint!.NodeExecutions.Count);
        Assert.AreEqual("tx-1", restoredDocument.Checkpoint.NodeExecutions[0].TransactionId);
        Assert.IsFalse(restoredDocument.Checkpoint.NodeExecutions[0].Published, "Published=false is preserved");
    }

    [TestMethod]
    public void SnapshotEngineScope_RestoresHeadlessGraph_AndResumesFromCheckpoint()
    {
        var (graph, first, second, _, _) = SnapshotProbeGraph.Linear(firstTag: "a", secondTag: "b");
        var checkpoint = CheckpointFor(graph);
        var snapshot = graph.CaptureEngine(checkpoint);

        var restored = snapshot.Restore(new DefaultComponentFactory());

        Assert.IsNotNull(restored.Graph);
        Assert.IsNull(restored.Tree);
        Assert.AreEqual(2, restored.Nodes.Count);
        Assert.AreEqual(2, restored.Graph!.Plan!.Nodes.Count);
        Assert.AreEqual(1, restored.Graph.Plan.Edges.Count);

        var restoredFirst = (SnapshotNode)restored.Nodes[0];
        var restoredSecond = (SnapshotNode)restored.Nodes[1];
        var secondHelper = (SnapshotNodeHelper)restoredSecond.GetHelper();
        IReadOnlyList<object?>? received = null;
        secondHelper.SetHandler((node, context) =>
        {
            received = context.Input.Arrivals.Select(arrival => arrival.Value).ToList();
            return "b-done";
        });

        var context = new RuntimeContext();
        Assert.IsNotNull(restored.Checkpoint);
        Assert.AreEqual("run-1", restored.Checkpoint!.RunId);
        Assert.IsFalse(restored.Checkpoint.NodeExecutions[0].Published);

        // 恢复出来的图有全新的 RuntimeId，检查点已按位置换键 —— 引擎的形状校验因此通过。
        var nodes = ExecutionCheckpoint.NodesOf(restored.Graph);
        CollectionAssert.AreEqual(nodes.Select(n => n.Key).ToList(), restored.Checkpoint.Shape);

        RunAsync(restored.Graph, context, restored.Checkpoint).GetAwaiter().GetResult();

        var firstHelper = (SnapshotNodeHelper)restoredFirst.GetHelper();
        Assert.AreEqual(0, firstHelper.ReceiveCount, "a Completed record is not driven again");
        Assert.AreEqual(1, secondHelper.ReceiveCount, "the downstream node is driven once");
        Assert.IsNotNull(received);
        CollectionAssert.Contains(received!.ToList(), "done", "the unpublished output is republished");
    }

    [TestMethod]
    public void SnapshotEngineScope_EdgeValidationMatchesOriginal()
    {
        var (graph, _, _, _, _) = SnapshotProbeGraph.Linear();
        var original = ((IEngineGraphPlan)graph.Plan!).EngineGraph;

        var restored = graph.CaptureEngine().Restore(new DefaultComponentFactory());
        var rebuilt = ((IEngineGraphPlan)restored.Graph!.Plan!).EngineGraph;

        Assert.AreEqual(original.NodeCount, rebuilt.NodeCount);
        Assert.AreEqual(original.EdgeCount, rebuilt.EdgeCount);
        Assert.AreEqual(original.SlotCount, rebuilt.SlotCount);
        for (var i = 0; i < original.Edges.Count; i++)
        {
            Assert.AreEqual(original.Edges[i].Key, rebuilt.Edges[i].Key);
            Assert.AreEqual(original.Edges[i].SenderNodeId, rebuilt.Edges[i].SenderNodeId);
            Assert.AreEqual(original.Edges[i].ReceiverNodeId, rebuilt.Edges[i].ReceiverNodeId);
        }
        for (var i = 0; i < original.Slots.Count; i++)
        {
            Assert.AreEqual(original.Slots[i].Channel, rebuilt.Slots[i].Channel);
            Assert.AreEqual(original.Slots[i].Role, rebuilt.Slots[i].Role);
        }
    }

    [TestMethod]
    public void Snapshot_CheckpointRekey_RemapsRuntimeIds()
    {
        var (graph, _, _, _, _) = SnapshotProbeGraph.Linear();
        var checkpoint = CheckpointFor(graph);
        var originalKeys = ExecutionCheckpoint.NodesOf(graph).Select(n => n.Key).ToList();

        var snapshot = graph.CaptureEngine(checkpoint);
        var restored = snapshot.Restore(new DefaultComponentFactory());
        var restoredNodes = ExecutionCheckpoint.NodesOf(restored.Graph!);
        var restoredKeys = restoredNodes.Select(n => n.Key).ToList();

        Assert.AreNotEqual(originalKeys[0], restoredKeys[0], "restore assigns fresh runtime ids");
        CollectionAssert.AreEqual(restoredKeys, restored.Checkpoint!.Shape);
        Assert.AreEqual(restoredKeys[0], restored.Checkpoint.NodeExecutions[0].NodeKey);
        Assert.AreEqual("tx-1", restored.Checkpoint.NodeExecutions[0].TransactionId);
        Assert.IsFalse(restored.Checkpoint.NodeExecutions[0].Published);
    }

    // ── full scope: topology, editability, helpers ───────────────────────────

    [TestMethod]
    public void SnapshotFullScope_RoundTripsTreeNodeSlotLinkTopology()
    {
        var (graph, first, second, output, input) = SnapshotProbeGraph.Linear();
        var tree = SnapshotProbeGraph.TreeWith(graph, first, second, output, input);
        first.Anchor = new Anchor(10, 20, 1);
        first.Size = new Size(120, 60);
        output.Anchor = new Anchor(130, 50, 1);

        var snapshot = tree.CaptureFull(graph, CheckpointFor(graph));
        var restored = WorkflowSnapshotEx.Deserialize(snapshot.Serialize())!.Restore(new DefaultComponentFactory());

        Assert.IsNotNull(restored.Tree);
        Assert.IsNotNull(restored.Graph);
        Assert.AreEqual(2, restored.Tree!.Nodes.Count);
        Assert.AreEqual(1, restored.Tree.Links.Count);

        var restoredFirst = (SnapshotNode)restored.Tree.Nodes[0];
        var restoredSecond = (SnapshotNode)restored.Tree.Nodes[1];
        Assert.AreSame(restored.Tree, restoredFirst.Parent);
        Assert.AreEqual("a", restoredFirst.Tag);
        Assert.AreEqual(10, restoredFirst.Anchor.Horizontal);
        Assert.AreEqual(20, restoredFirst.Anchor.Vertical);
        Assert.AreEqual(1, restoredFirst.Anchor.Layer);
        Assert.AreEqual(120, restoredFirst.Size.Width);
        Assert.AreEqual(60, restoredFirst.Size.Height);
        Assert.AreEqual(1, restoredFirst.Slots.Count);

        var link = restored.Tree.Links[0];
        Assert.IsTrue(link.IsVisible);
        Assert.AreSame(restoredFirst.Slots[0], link.Sender);
        Assert.AreSame(restoredSecond.Slots[0], link.Receiver);
        Assert.IsTrue(restored.Tree.LinksMap.ContainsKey(link.Sender));
        Assert.AreSame(link, restored.Tree.LinksMap[link.Sender][link.Receiver]);
        Assert.IsTrue(link.Sender.Targets.Contains(link.Receiver));
        Assert.IsTrue(link.Receiver.Sources.Contains(link.Sender));

        Assert.AreEqual(1280, restored.Tree.Layout.OriginSize.Width);
        Assert.AreEqual(720, restored.Tree.Layout.OriginSize.Height);
        Assert.AreEqual(12, restored.Tree.Layout.NegativeOffset.Horizontal);
        Assert.AreEqual(24, restored.Tree.Layout.NegativeOffset.Vertical);
    }

    [TestMethod]
    public void SnapshotFullScope_IsEditable_AddDeleteMoveAndUndo()
    {
        var (graph, first, second, output, input) = SnapshotProbeGraph.Linear();
        var tree = SnapshotProbeGraph.TreeWith(graph, first, second, output, input);

        var restored = tree.CaptureFull(graph).Restore(new DefaultComponentFactory());
        var editor = (TreeDefaultViewModel)restored.Tree!;

        editor.Services(WorkflowApp.Build());

        var added = new SnapshotNode { Tag = "added" };
        editor.Nodes.Add(added);
        Assert.AreEqual(3, editor.Nodes.Count);

        added.Anchor = new Anchor(500, 500, 1);
        Assert.AreEqual(500, added.Anchor.Horizontal);

        editor.Nodes.Remove(added);
        Assert.AreEqual(2, editor.Nodes.Count);

        // 还原直接写集合、不重放命令，所以撤销栈是空的：撤销一次什么都不改。
        editor.UndoCommand.Execute(null);
        Assert.AreEqual(2, editor.Nodes.Count);
    }

    [TestMethod]
    public void SnapshotFullScope_DoesNotSerializeHelperState()
    {
        var (graph, first, second, output, input) = SnapshotProbeGraph.Linear();
        var helper = (SnapshotNodeHelper)first.GetHelper();
        helper.SetHandler((node, context) => "x");
        helper.ReceiveAsync(null!, CancellationToken.None).GetAwaiter().GetResult();
        helper.WithMarker("runtime-only");
        var tree = SnapshotProbeGraph.TreeWith(graph, first, second, output, input);

        var snapshot = tree.CaptureFull(graph);
        var state = snapshot.Components[0].StateJson;

        Assert.IsFalse(state.Contains("Marker", StringComparison.Ordinal));
        Assert.IsFalse(state.Contains("ReceiveCount", StringComparison.Ordinal));
        Assert.IsFalse(state.Contains("handler", StringComparison.Ordinal));
        Assert.AreEqual("runtime-only", ((SnapshotNodeHelper)first.GetHelper()).Marker, "the live helper keeps its state");
    }

    [TestMethod]
    public void SnapshotFullScope_HelperResolvedFromDi()
    {
        var (graph, first, second, output, input) = SnapshotProbeGraph.Linear();
        var tree = SnapshotProbeGraph.TreeWith(graph, first, second, output, input);

        var provider = new MapServiceProvider();
        provider.Register(() => new SnapshotNodeHelper().WithMarker("di"));

        var snapshot = tree.CaptureFull(graph);
        Assert.IsNotNull(VeloxJsonRegistry.NameOf(typeof(SnapshotNodeHelper)), "the helper type is registered");
        Assert.IsNotNull(snapshot.Components[0].HelperTypeKey, "the node descriptor carries the helper key");

        var restored = snapshot.Restore(new DefaultComponentFactory(provider));

        foreach (var node in restored.Nodes.Cast<SnapshotNode>())
        {
            var helper = node.GetHelper();
            Assert.IsInstanceOfType<SnapshotNodeHelper>(helper);
            Assert.AreEqual("di", ((SnapshotNodeHelper)helper).Marker, "the configured helper wins over the default");
        }
    }

    [TestMethod]
    public void SnapshotFullScope_PlanAndCheckpointRoundTrip()
    {
        var (graph, first, second, output, input) = SnapshotProbeGraph.Linear();
        var checkpoint = CheckpointFor(graph);
        var tree = SnapshotProbeGraph.TreeWith(graph, first, second, output, input);

        var snapshot = tree.CaptureFull(graph, checkpoint);
        var restored = snapshot.Restore(new DefaultComponentFactory());

        Assert.IsNotNull(restored.Graph);
        Assert.AreEqual(2, restored.Graph!.Plan!.Nodes.Count);
        Assert.IsNotNull(restored.Checkpoint);
        Assert.AreEqual(1, restored.Checkpoint!.NodeExecutions.Count);
        Assert.AreEqual("tx-1", restored.Checkpoint.NodeExecutions[0].TransactionId);
        Assert.IsFalse(restored.Checkpoint.NodeExecutions[0].Published);
    }

    [TestMethod]
    public void Snapshot_EngineScope_FromFullSnapshot_DropsTree()
    {
        var (graph, first, second, output, input) = SnapshotProbeGraph.Linear();
        var tree = SnapshotProbeGraph.TreeWith(graph, first, second, output, input);
        var snapshot = tree.CaptureFull(graph);

        var restored = snapshot.Restore(
            new DefaultComponentFactory(),
            new SnapshotRestoreOptions { ScopeOverride = SnapshotScope.Engine });

        Assert.IsNull(restored.Tree);
        Assert.IsEmpty(restored.Links);
        Assert.IsNotNull(restored.Graph);
        Assert.AreEqual(2, restored.Graph!.Plan!.Nodes.Count);
    }

    // ── cycles, versions, unknown types, atomicity, security ─────────────────

    [TestMethod]
    public void Snapshot_CyclicTopology_DoesNotRecurseOnCaptureOrRestore()
    {
        var (graph, first, second) = SnapshotProbeGraph.Cycle();
        var tree = new TreeDefaultViewModel();
        tree.Nodes.Add(first);
        tree.Nodes.Add(second);
        first.Parent = tree;
        second.Parent = tree;
        var linkA = new LinkDefaultViewModel { Sender = first.Slots[0], Receiver = second.Slots[0], IsVisible = true };
        var linkB = new LinkDefaultViewModel { Sender = second.Slots[1], Receiver = first.Slots[1], IsVisible = true };
        tree.Links.Add(linkA);
        tree.Links.Add(linkB);

        var engine = graph.CaptureEngine();
        Assert.AreEqual(2, engine.Plan!.Edges.Count);
        Assert.IsNotNull(engine.Restore(new DefaultComponentFactory()).Graph);

        var full = tree.CaptureFull(graph);
        Assert.AreEqual(2, full.Links.Count);
        var restored = full.Restore(new DefaultComponentFactory());
        Assert.AreEqual(2, restored.Tree!.Links.Count);
        Assert.AreEqual(2, restored.Graph!.Plan!.Edges.Count);
    }

    [TestMethod]
    public void Snapshot_FutureVersion_IsRejected()
    {
        var (graph, _, _, _, _) = SnapshotProbeGraph.Linear();
        var snapshot = graph.CaptureEngine();
        snapshot.Version = WorkflowSnapshot.CurrentVersion + 1;

        var error = Assert.ThrowsExactly<WorkflowSnapshotException>(
            () => snapshot.Restore(new DefaultComponentFactory()));

        Assert.AreEqual(WorkflowSnapshotError.InvalidVersion, error.Error);
    }

    [TestMethod]
    public void Snapshot_NotArchivableComponent_ThrowsOnCapture()
    {
        var error = Assert.ThrowsExactly<WorkflowSnapshotException>(
            () => ComponentStateCodec.Capture(new NotSerializedProbe(), ComponentStateCodec.EngineExclusions));

        Assert.AreEqual(WorkflowSnapshotError.ComponentNotArchivable, error.Error);
    }

    [TestMethod]
    public void Snapshot_UnknownNodeType_ThrowsExplicitly()
    {
        var (graph, _, _, _, _) = SnapshotProbeGraph.Linear();
        var snapshot = graph.CaptureEngine();
        snapshot.Components[0].TypeKey = "No.Such.Node, Nope";

        var error = Assert.ThrowsExactly<WorkflowSnapshotException>(
            () => snapshot.Restore(new DefaultComponentFactory()));

        Assert.AreEqual(WorkflowSnapshotError.UnknownComponentType, error.Error);
        Assert.IsTrue(error.Message.Contains("No.Such.Node", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Snapshot_UnknownHelperType_ThrowsExplicitly()
    {
        var (graph, _, _, _, _) = SnapshotProbeGraph.Linear();
        var snapshot = graph.CaptureEngine();
        snapshot.Components[0].HelperTypeKey = "No.Such.Helper, Nope";

        var error = Assert.ThrowsExactly<WorkflowSnapshotException>(
            () => snapshot.Restore(new DefaultComponentFactory()));

        Assert.AreEqual(WorkflowSnapshotError.UnknownHelperType, error.Error);
    }

    [TestMethod]
    public void Snapshot_Restore_IsAtomic_OnUnknownType()
    {
        var (graph, _, _, _, _) = SnapshotProbeGraph.Linear();
        var snapshot = graph.CaptureEngine();
        snapshot.Components[1].TypeKey = "No.Such.Node, Nope";
        var factory = new MarkingComponentFactory();

        Assert.ThrowsExactly<WorkflowSnapshotException>(() => snapshot.Restore(factory));
        Assert.AreEqual(1, factory.NodeCreations, "only the first node was created; the failure aborts the restore");
    }

    [TestMethod]
    public void Snapshot_TypeKey_DoesNotUseTypeGetType()
    {
        // Type.GetType("System.String, System.Private.CoreLib") would resolve; the archive registry must not.
        var factory = new DefaultComponentFactory();

        var error = Assert.ThrowsExactly<WorkflowSnapshotException>(
            () => factory.CreateNode("System.String, System.Private.CoreLib"));

        Assert.AreEqual(WorkflowSnapshotError.UnknownComponentType, error.Error);
    }

    [TestMethod]
    public void Snapshot_DiFactory_OverridesDefaultConstruction()
    {
        var (graph, _, _, _, _) = SnapshotProbeGraph.Linear();
        var snapshot = graph.CaptureEngine();
        var factory = new MarkingComponentFactory();

        var restored = snapshot.Restore(factory);

        Assert.AreEqual(2, factory.NodeCreations);
        Assert.IsTrue(((SnapshotNode)restored.Nodes[0]).FromFactory);
    }

    [TestMethod]
    public void Snapshot_RestoreAllowList_RejectsUnlistedTypes()
    {
        var (graph, _, _, _, _) = SnapshotProbeGraph.Linear();
        var snapshot = graph.CaptureEngine();

        var error = Assert.ThrowsExactly<WorkflowSnapshotException>(() => snapshot.Restore(
            new DefaultComponentFactory(),
            new SnapshotRestoreOptions { AllowedTypeKeys = ["VeloxDev.WorkflowSystem.SomethingElse, Elsewhere"] }));

        Assert.AreEqual(WorkflowSnapshotError.TypeNotAllowed, error.Error);
    }

    [TestMethod]
    public void Snapshot_Aot_NoReflectionActivation()
    {
        var root = RepositoryRoot();
        var files = Directory.GetFiles(Path.Combine(root, "Src", "Core", "VeloxDev.Core", "WorkflowSystem", "CompilerEx", "Snapshots"), "*.cs");
        var extensionFiles = Directory.GetFiles(Path.Combine(root, "Src", "Extensions", "VeloxDev.Extensions.Execution", "Snapshots"), "*.cs");

        foreach (var file in files.Concat(extensionFiles))
        {
            var text = File.ReadAllText(file);
            Assert.IsFalse(text.Contains("Type.GetType(", StringComparison.Ordinal), file);
            Assert.IsFalse(text.Contains("Activator.CreateInstance(", StringComparison.Ordinal), file);
        }
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private static ExecutionCheckpoint CheckpointFor(CompiledGraph graph)
    {
        var nodes = ExecutionCheckpoint.NodesOf(graph);
        return new ExecutionCheckpoint
        {
            FormatVersion = ExecutionCheckpoint.CurrentFormatVersion,
            RunId = "run-1",
            Attempt = 1,
            PassEpoch = 1,
            Mode = (int)graph.Plan!.Mode,
            Shape = nodes.Select(entry => entry.Key).ToList(),
            Types = nodes.Select(entry => entry.Node.GetType().Name).ToList(),
            EdgeShape = graph.Plan.Edges.Select(edge => edge.Key).ToList(),
            NodeExecutions =
            [
                new NodeExecutionCheckpoint
                {
                    NodeKey = nodes[0].Key,
                    RegionPath = "",
                    Iteration = 0,
                    PassEpoch = 1,
                    State = (int)NodeExecutionState.Completed,
                    Output = "done",
                    Published = false,
                    TransactionId = "tx-1",
                },
            ],
        };
    }

    private static async Task<RuntimeContext> RunAsync(
        CompiledGraph graph, RuntimeContext context, ExecutionCheckpoint? checkpoint)
    {
        await new RuntimeEngine().RunAsync(graph, context, CancellationToken.None, checkpoint);
        return context;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VeloxDev.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("VeloxDev.slnx was not found above " + AppContext.BaseDirectory);
    }

    /// <summary>A plain type with no archive entry; capture must refuse it explicitly.</summary>
    private sealed class NotSerializedProbe
    {
        public int Value { get; set; }
    }
}
