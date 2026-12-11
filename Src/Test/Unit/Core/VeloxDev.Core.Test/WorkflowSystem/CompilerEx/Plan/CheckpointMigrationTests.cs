using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 3: checkpoint migration and re-keying. A v2 document (or a v3 document written before execution records
/// existed) synthesizes <see cref="NodeExecutionCheckpoint"/> entries from <see cref="ExecutionCheckpoint.ActivationStates"/>
/// and <see cref="ExecutionCheckpoint.Outputs"/>; a <c>Completed</c> node without a saved output is downgraded to
/// <c>Pending</c> so it is driven again rather than skipped with no payload.
/// </summary>
[TestClass]
public class CheckpointMigrationTests
{
    private static WorkflowCompileOptions Cyclic(int maxIterations = 1000)
        => new() { RequestedMode = GraphMode.Cyclic, MaxLoopIterations = maxIterations };

    private static WorkflowCompileOptions Dag() => new() { RequestedMode = GraphMode.Dag };

    private static int IndexOf(IReadOnlyList<(INodeComponent Node, string Key)> nodes, INodeComponent node)
    {
        for (var i = 0; i < nodes.Count; i++)
            if (ReferenceEquals(nodes[i].Node, node)) return i;
        throw new InvalidOperationException("the node is not part of the plan");
    }

    private static (GraphSpec Spec, CompiledGraph Graph, Dictionary<INodeComponent, string> Keys) Linear()
    {
        var spec = GraphFixtures.Linear();
        foreach (var node in spec.Nodes) node.Handler = (_, _) => node.ToString();
        var graph = PlanRuntimeHarness.Compile(spec, Dag());
        var keys = ExecutionCheckpoint.NodesOf(PlanRuntimeHarness.PlanOf(graph))
            .ToDictionary(entry => entry.Node, entry => entry.Key);
        return (spec, graph, keys);
    }

    private static ExecutionCheckpoint V2DagCheckpoint(
        CompiledGraph graph, Dictionary<INodeComponent, string> keys, bool includeOutput)
    {
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var nodes = ExecutionCheckpoint.NodesOf(plan);
        var a = nodes[0].Node;
        var c = nodes[1].Node;
        var d = nodes[2].Node;
        var aToC = plan.Edges.Single(edge => ReferenceEquals(edge.Sender, a));

        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        var buffers = new List<EdgeArrivalCheckpoint>();
        if (includeOutput)
        {
            outputs[keys[a]] = "a";
            buffers.Add(new EdgeArrivalCheckpoint
            {
                EdgeKey = aToC.Key,
                Value = "a",
                TokenId = 1,
                RootTokenId = 1,
                Iteration = 0,
                PassEpoch = 1,
            });
        }

        return new ExecutionCheckpoint
        {
            FormatVersion = 2,
            Mode = (int)GraphMode.Dag,
            Attempt = 1,
            Data = includeOutput ? "a" : null,
            Shape = nodes.Select(entry => entry.Key).ToList(),
            Types = nodes.Select(entry => entry.Node.GetType().Name).ToList(),
            EdgeShape = plan.Edges.Select(edge => edge.Key).ToList(),
            ActivationStates = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [keys[a]] = (int)NodeActivationState.Completed,
                [keys[c]] = (int)NodeActivationState.Inactive,
                [keys[d]] = (int)NodeActivationState.Inactive,
            },
            Outputs = outputs,
            EdgeBuffers = buffers,
            NextTokenId = 2,
        };
    }

    [TestMethod]
    public async Task CheckpointV2Dag_MigratesToV3_AndSkipsCompletedNodes()
    {
        var (spec, graph, keys) = Linear();
        var checkpoint = V2DagCheckpoint(graph, keys, includeOutput: true);

        ExecutionCheckpoint.UpgradeToV3(checkpoint);

        Assert.AreEqual(ExecutionCheckpoint.CurrentFormatVersion, checkpoint.FormatVersion);
        Assert.AreEqual(1, checkpoint.PassEpoch, "the pass epoch falls back to Attempt");

        var aNode = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var record = checkpoint.NodeExecutions.Single(entry => entry.NodeKey == keys[aNode]);
        Assert.AreEqual((int)NodeExecutionState.Completed, record.State);
        Assert.AreEqual("a", record.Output);
        Assert.IsTrue(record.Published);

        var cNode = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "c");
        Assert.AreEqual((int)NodeExecutionState.Pending,
            checkpoint.NodeExecutions.Single(entry => entry.NodeKey == keys[cNode]).State,
            "a non-completed activation becomes Pending");

        var resumed = new RuntimeContext();
        await PlanRuntimeHarness.RunAsync(graph, context: resumed, resumeFrom: checkpoint);

        Assert.AreEqual(RunOutcome.Completed, resumed.Outcome);
        Assert.HasCount(0, aNode.Calls, "the migrated Completed record skips the drive");
        Assert.HasCount(1, ((ProbeNodeBase)PlanRuntimeHarness.Find(spec, "c")).Calls);
        Assert.HasCount(1, ((ProbeNodeBase)PlanRuntimeHarness.Find(spec, "d")).Calls);
    }

    [TestMethod]
    public async Task CheckpointV2Dag_CompletedWithoutOutput_IsDowngradedToPending()
    {
        var (spec, graph, keys) = Linear();
        var checkpoint = V2DagCheckpoint(graph, keys, includeOutput: false);

        ExecutionCheckpoint.UpgradeToV3(checkpoint);

        var aNode = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        Assert.AreEqual((int)NodeExecutionState.Pending,
            checkpoint.NodeExecutions.Single(entry => entry.NodeKey == keys[aNode]).State,
            "a missing output cannot be skipped safely");

        var resumed = new RuntimeContext();
        await PlanRuntimeHarness.RunAsync(graph, context: resumed, resumeFrom: checkpoint);

        Assert.AreEqual(RunOutcome.Completed, resumed.Outcome);
        Assert.HasCount(1, aNode.Calls, "the downgraded node is driven on resume");
    }

    [TestMethod]
    public void CheckpointV2Cyclic_MigratesRegionIterationsAndExecutions()
    {
        var spec = GraphFixtures.TerminatingLoop();
        var graph = PlanRuntimeHarness.Compile(spec, Cyclic());
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var nodes = ExecutionCheckpoint.NodesOf(plan);
        var headerKey = nodes.Single(entry => ReferenceEquals(entry.Node, plan.Loops[0].Header)).Key;
        var keys = nodes.ToDictionary(entry => entry.Node, entry => entry.Key);
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");

        var checkpoint = new ExecutionCheckpoint
        {
            FormatVersion = 2,
            Mode = (int)GraphMode.Cyclic,
            Attempt = 3,
            Shape = nodes.Select(entry => entry.Key).ToList(),
            Types = nodes.Select(entry => entry.Node.GetType().Name).ToList(),
            EdgeShape = plan.Edges.Select(edge => edge.Key).ToList(),
            LoopIterations = new Dictionary<string, int>(StringComparer.Ordinal) { [headerKey] = 2 },
            ActivationStates = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [keys[a]] = (int)NodeActivationState.Completed,
                [keys[b]] = (int)NodeActivationState.Completed,
            },
            Outputs = new Dictionary<string, object?>(StringComparer.Ordinal) { [keys[a]] = "A" },
        };

        ExecutionCheckpoint.UpgradeToV3(checkpoint, _ => (headerKey, 2));

        Assert.AreEqual(2, checkpoint.RegionIterations[headerKey], "the v2 header key is already the top-level path key");
        Assert.AreEqual(3, checkpoint.PassEpoch);

        var recordA = checkpoint.NodeExecutions.Single(entry => entry.NodeKey == keys[a]);
        Assert.AreEqual((int)NodeExecutionState.Completed, recordA.State);
        Assert.AreEqual("A", recordA.Output);
        Assert.AreEqual(headerKey, recordA.RegionPath);
        Assert.AreEqual(2, recordA.Iteration);

        var recordB = checkpoint.NodeExecutions.Single(entry => entry.NodeKey == keys[b]);
        Assert.AreEqual((int)NodeExecutionState.Pending, recordB.State, "Completed without an output downgrades to Pending");

        // 再迁移一次是幂等的：已有记录不再合成，字段不变。
        ExecutionCheckpoint.UpgradeToV3(checkpoint, _ => (headerKey, 2));
        Assert.HasCount(2, checkpoint.NodeExecutions);
    }

    [TestMethod]
    public void CheckpointV3_RoundTripsNodeExecutionsAndPathKeys()
    {
        var spec = GraphFixtures.NestedLoops();
        foreach (var node in spec.Nodes) node.Handler = (_, _) => node.ToString();
        var graph = PlanRuntimeHarness.Compile(spec, Cyclic());
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var nodes = ExecutionCheckpoint.NodesOf(plan);

        // 合成旧键，让 Rekey 真正做一次映射；Types 与原图一致，结构校验通过。
        var synthetic = Enumerable.Range(0, nodes.Count).Select(index => "old" + index).ToList();
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < nodes.Count; i++) map[synthetic[i]] = nodes[i].Key;

        var outerRegion = plan.Loops.Single(region => region.ParentId < 0);
        var innerRegion = plan.Loops.Single(region => region.ParentId == outerRegion.Id);
        var outerIndex = IndexOf(nodes, outerRegion.Header);
        var innerIndex = IndexOf(nodes, innerRegion.Header);
        var innerBodyIndex = IndexOf(nodes, nodes.Single(entry => entry.Node.ToString() == "innerBody").Node);
        var oldPath = synthetic[outerIndex] + "/" + synthetic[innerIndex];

        var checkpoint = new ExecutionCheckpoint
        {
            FormatVersion = ExecutionCheckpoint.CurrentFormatVersion,
            Mode = (int)GraphMode.Cyclic,
            Shape = synthetic,
            Types = nodes.Select(entry => entry.Node.GetType().Name).ToList(),
            EdgeShape = plan.Edges.Select(edge => edge.Key).ToList(),
            RegionIterations = new Dictionary<string, int>(StringComparer.Ordinal) { [oldPath] = 1 },
            NodeExecutions =
            [
                new NodeExecutionCheckpoint
                {
                    NodeKey = synthetic[innerBodyIndex],
                    RegionPath = oldPath,
                    Iteration = 1,
                    PassEpoch = 2,
                    State = (int)NodeExecutionState.Completed,
                    Output = "V",
                    Published = true,
                },
            ],
        };

        var rekeyed = ExecutionCheckpoint.Rekey(checkpoint, graph);

        var expectedPath = nodes[outerIndex].Key + "/" + nodes[innerIndex].Key;

        Assert.AreEqual(expectedPath, rekeyed.RegionIterations.Keys.Single(), "the path key is re-keyed component by component");

        var record = rekeyed.NodeExecutions.Single();
        Assert.AreEqual(nodes[innerBodyIndex].Key, record.NodeKey);
        Assert.AreEqual(expectedPath, record.RegionPath);
        Assert.AreEqual(1, record.Iteration);
        Assert.AreEqual(2, record.PassEpoch);
        Assert.AreEqual((int)NodeExecutionState.Completed, record.State);
        Assert.AreEqual("V", record.Output);
        Assert.IsTrue(record.Published);
    }
}
