using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 3: state-level exactly-once cyclic resume. A drive is identified by
/// <c>(NodeKey, RegionPath, Iteration, PassEpoch)</c>; a restored <c>Completed</c> or <c>Skipped</c> record is not
/// driven again, a <c>Pending</c> one is, and a skipped node still closes its outgoing edges so downstream joins can
/// advance. The idempotency key a plan drive exposes carries the same iteration and pass epoch.
/// </summary>
[TestClass]
public class ExactlyOnceResumeTests
{
    private static CompilePlanOptions Cyclic(int maxIterations = 1000)
        => new() { RequestedMode = GraphMode.Cyclic, DefaultMaxLoopIterations = maxIterations };

    private static int IterationOf(ITaskContext ctx)
        => ctx.Input.Count > 0 ? ctx.Input.Arrivals[0].Iteration : -1;

    private sealed record LoopFixture(GraphSpec Spec, CompiledGraph Graph, ProbeNodeBase A, ProbeNodeBase B);

    // a<->b 单区域；两个节点都返回自己收到的迭代号，回边守卫据此在 limit 轮后抑制回边。
    private static LoopFixture Terminating(int limit)
    {
        var spec = GraphFixtures.TerminatingLoop();
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        a.Handler = (ctx, _) => IterationOf(ctx);
        b.Handler = (ctx, _) => IterationOf(ctx);

        // 编译期的运行时门拿到的是 null（保留边），运行期按迭代号判断。
        Func<IAccessContext, bool> guard = access =>
            access.Value is null || Convert.ToInt32(access.Value) < limit;
        a.AccessGate = guard;
        b.AccessGate = guard;

        return new LoopFixture(spec, PlanRuntimeHarness.Compile(spec, Cyclic()), a, b);
    }

    private static Dictionary<INodeComponent, string> KeysOf(CompiledGraph graph)
        => ExecutionCheckpoint.NodesOf(PlanRuntimeHarness.PlanOf(graph))
            .ToDictionary(entry => entry.Node, entry => entry.Key);

    // 在第 N 次保存之后取消运行：检查点已经落盘，下一处取消检查把它停下。
    private sealed class CancellingStore : IExecutionCheckpointStore
    {
        private readonly InMemoryCheckpointStore _inner = new();
        private readonly CancellationTokenSource _cts;
        private readonly int _cancelOnSave;
        private int _saves;

        public CancellingStore(CancellationTokenSource cts, int cancelOnSave)
        {
            _cts = cts;
            _cancelOnSave = cancelOnSave;
        }

        public async Task SaveAsync(ExecutionCheckpoint checkpoint, CancellationToken cancellationToken)
        {
            await _inner.SaveAsync(checkpoint, cancellationToken);
            if (++_saves == _cancelOnSave) _cts.Cancel();
        }

        public Task<ExecutionCheckpoint?> LoadAsync(CancellationToken cancellationToken)
            => _inner.LoadAsync(cancellationToken);
    }

    [TestMethod]
    public async Task CyclicResume_MidIteration_DrivesEachCompletedNodeOnce()
    {
        var f = Terminating(limit: 1);
        using var cts = new CancellationTokenSource();
        var store = new CancellingStore(cts, cancelOnSave: 1);

        // 第一次保存发生在循环头 a 完成为止；b 还没驱动。
        var first = new RuntimeContext { CheckpointStore = store };
        await PlanRuntimeHarness.RunAsync(f.Graph, seed: "seed", context: first, ct: cts.Token);

        Assert.AreEqual(RunOutcome.Cancelled, first.Outcome);
        Assert.HasCount(1, f.A.Calls, "the header completed before the stop");
        Assert.HasCount(0, f.B.Calls, "the body node was still pending");

        var checkpoint = await store.LoadAsync(default);
        Assert.IsNotNull(checkpoint);
        var keys = KeysOf(f.Graph);
        Assert.IsTrue(checkpoint!.NodeExecutions.Any(record =>
                record.NodeKey == keys[f.A] && record.State == (int)NodeExecutionState.Completed),
            "the completed header is recorded");
        Assert.IsFalse(checkpoint.NodeExecutions.Any(record => record.NodeKey == keys[f.B]),
            "the pending body node has no completed record");

        var resumed = new RuntimeContext { CheckpointStore = new InMemoryCheckpointStore() };
        await PlanRuntimeHarness.RunAsync(f.Graph, context: resumed, resumeFrom: checkpoint);

        Assert.AreEqual(RunOutcome.Completed, resumed.Outcome);
        Assert.AreEqual(2, f.A.Calls.Count, "a runs once in iteration 0 and once in iteration 1, never twice in one iteration");
        Assert.AreEqual(2, f.B.Calls.Count, "b runs in iteration 0 after resume and again in iteration 1");
        CollectionAssert.AreEqual(new[] { 0, 1 },
            f.A.Calls.Select(call => call.Input.Count > 0 ? call.Input.Arrivals[0].Iteration : -1).ToArray(),
            "the recorded iteration-0 drive is not repeated");
    }

    [TestMethod]
    public async Task CyclicResume_PendingNodeIsRedriven_AtLeastOnce()
    {
        var f = Terminating(limit: 0);   // 恢复后 b 跑完第 0 轮就退出，不会再驱 a
        using var cts = new CancellationTokenSource();
        var store = new CancellingStore(cts, cancelOnSave: 1);

        var first = new RuntimeContext { CheckpointStore = store };
        await PlanRuntimeHarness.RunAsync(f.Graph, seed: "seed", context: first, ct: cts.Token);

        Assert.AreEqual(RunOutcome.Cancelled, first.Outcome);
        Assert.HasCount(1, f.A.Calls);
        Assert.HasCount(0, f.B.Calls);

        var checkpoint = await store.LoadAsync(default);
        Assert.IsNotNull(checkpoint);

        var resumed = new RuntimeContext();
        await PlanRuntimeHarness.RunAsync(f.Graph, context: resumed, resumeFrom: checkpoint);

        Assert.AreEqual(RunOutcome.Completed, resumed.Outcome);
        Assert.HasCount(1, f.A.Calls, "the completed header is not driven again");
        Assert.HasCount(1, f.B.Calls, "the pending body node is driven on resume");
    }

    [TestMethod]
    public async Task ApplyingTheSameCheckpointTwice_DoesNotDuplicateDrives()
    {
        var f = Terminating(limit: 1);
        var store = new InMemoryCheckpointStore();
        var first = new RuntimeContext { CheckpointStore = store };
        await PlanRuntimeHarness.RunAsync(f.Graph, seed: "seed", context: first);

        Assert.AreEqual(RunOutcome.Completed, first.Outcome);
        var checkpoint = await store.LoadAsync(default);
        Assert.IsNotNull(checkpoint);

        var callsA = f.A.Calls.Count;
        var callsB = f.B.Calls.Count;

        for (var pass = 0; pass < 2; pass++)
        {
            var resumed = new RuntimeContext();
            await PlanRuntimeHarness.RunAsync(f.Graph, context: resumed, resumeFrom: checkpoint);

            Assert.AreEqual(RunOutcome.Completed, resumed.Outcome, "pass " + pass);
            Assert.AreEqual(callsA, f.A.Calls.Count, "a completed record is not driven by a second resume");
            Assert.AreEqual(callsB, f.B.Calls.Count, "a completed record is not driven by a second resume");
        }
    }

    [TestMethod]
    public async Task CyclicResume_SkippedCompletedNode_PreservesDataFlow()
    {
        // DAG：路由器 s 选中 a；b 被跳过。恢复时 b 的 Skipped 记录必须把 b→j 标死，否则汇合 j 永远等不到 b。
        var spec = GraphFixtures.BranchReconvergence();
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var nodes = ExecutionCheckpoint.NodesOf(plan);
        var keyOf = nodes.ToDictionary(entry => entry.Node, entry => entry.Key);

        var router = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "s");
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var b = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "b");
        var join = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "j");
        router.Handler = (_, _) => "R";
        a.Handler = (_, _) => "A";
        b.Handler = (_, _) => "B";
        join.Handler = (_, _) => "J";

        var edgeToJoin = plan.Edges.Single(edge =>
            ReferenceEquals(edge.Sender, a) && ReferenceEquals(edge.Receiver, join));

        var checkpoint = new ExecutionCheckpoint
        {
            FormatVersion = ExecutionCheckpoint.CurrentFormatVersion,
            Mode = (int)GraphMode.Dag,
            Attempt = 1,
            PassEpoch = 1,
            Data = "A",
            Shape = nodes.Select(entry => entry.Key).ToList(),
            Types = nodes.Select(entry => entry.Node.GetType().Name).ToList(),
            EdgeShape = plan.Edges.Select(edge => edge.Key).ToList(),
            ActivationStates = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [keyOf[router]] = (int)NodeActivationState.Completed,
                [keyOf[a]] = (int)NodeActivationState.Completed,
                [keyOf[b]] = (int)NodeActivationState.Skipped,
                [keyOf[join]] = (int)NodeActivationState.Inactive,
            },
            Outputs = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [keyOf[router]] = "R",
                [keyOf[a]] = "A",
            },
            NodeExecutions =
            [
                new NodeExecutionCheckpoint
                {
                    NodeKey = keyOf[router], PassEpoch = 1, State = (int)NodeExecutionState.Completed, Output = "R", Published = true,
                },
                new NodeExecutionCheckpoint
                {
                    NodeKey = keyOf[a], PassEpoch = 1, State = (int)NodeExecutionState.Completed, Output = "A", Published = true,
                },
                new NodeExecutionCheckpoint
                {
                    NodeKey = keyOf[b], PassEpoch = 1, State = (int)NodeExecutionState.Skipped, Published = true,
                },
            ],
            EdgeBuffers =
            [
                new EdgeArrivalCheckpoint
                {
                    EdgeKey = edgeToJoin.Key,
                    Value = "A",
                    TokenId = 3,
                    RootTokenId = 3,
                    Iteration = 0,
                    PassEpoch = 1,
                },
            ],
            NextTokenId = 4,
        };

        var resumed = new RuntimeContext();
        await PlanRuntimeHarness.RunAsync(graph, context: resumed, resumeFrom: checkpoint);

        Assert.AreEqual(RunOutcome.Completed, resumed.Outcome);
        Assert.AreEqual("J", resumed.Result);
        Assert.HasCount(0, router.Calls, "the completed router is not re-driven");
        Assert.HasCount(0, a.Calls, "the completed active branch is not re-driven");
        Assert.HasCount(0, b.Calls, "the skipped node is not driven on resume");
    }

    [TestMethod]
    public async Task RedirectReset_RedrivesTheResetSubtreeInTheNewEpoch()
    {
        var s = new ProbeNode("s");
        var a = new ProbeNode("a");
        var b = new RedirectableNode("b");
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(a, b);
        ProbeGraph.Wire(b, a);
        var spec = new GraphSpec("RedirectEpoch", s, [s, a, b], [(s, a), (a, b), (b, a)]);

        s.Handler = (_, _) => "S";
        a.Handler = (_, _) => "A";
        b.Handler = (ctx, _) =>
        {
            if (b.Calls.Count == 1) ((IRunLog)ctx).Error("boom");
            return "B";
        };
        b.Resolve = _ => b.Calls.Count == 1 ? a : null;
        b.AccessGate = _ => false;   // 回边两次都被抑制：每个 epoch 只跑第 0 轮

        var graph = PlanRuntimeHarness.Compile(spec, Cyclic());
        var context = await PlanRuntimeHarness.RunAsync(graph);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, s.Calls, "the upstream node is outside the reset subtree");
        Assert.HasCount(2, a.Calls, "the reset region's header is driven again in the new epoch");
        Assert.HasCount(2, b.Calls);
        Assert.AreEqual(1, a.Calls[0].Attempt);
        Assert.AreEqual(2, a.Calls[1].Attempt, "the restart happens in the incremented epoch");
    }

    [TestMethod]
    public async Task IdempotencyKey_IncludesIterationAndEpoch_ForPlanDrives()
    {
        var node = new ProbeNode("n");
        var plan = new NodePlan(node, order: 7);
        var context = new RuntimeContext { RunId = "run-1", Attempt = 1 };

        RuntimeEngine.SetInput(context, NodeInput.Single(new InputArrival(
            value: "x",
            token: new WorkflowToken(TokenId: 5, RootTokenId: 5, Iteration: 3, PassEpoch: 2, EdgeId: -1, SourceNode: null),
            iteration: 3)));

        string? key = null;
        node.Handler = (ctx, _) => { key = ((IIdempotentTaskContext)ctx).CurrentIdempotencyKey; return "ok"; };

        await DefaultNodeDriver.Instance.DriveAsync(node, null, context, plan, CancellationToken.None);

        Assert.AreEqual("run-1:7:3:2", key);
    }

    [TestMethod]
    public async Task CyclicResume_UnpublishedCompletedOutput_IsRepublishedWithoutRedriving()
    {
        // Published=false 只可能来自宿主强制的保存：不重驱该节点，但产物必须补投到出边。
        var spec = GraphFixtures.Linear();
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var plan = PlanRuntimeHarness.PlanOf(graph);
        var nodes = ExecutionCheckpoint.NodesOf(plan);
        var keyOf = nodes.ToDictionary(entry => entry.Node, entry => entry.Key);
        var a = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "a");
        var c = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "c");
        var d = (ProbeNodeBase)PlanRuntimeHarness.Find(spec, "d");
        a.Handler = (_, _) => "A";
        c.Handler = (_, _) => "C";
        d.Handler = (_, _) => "D";

        var checkpoint = new ExecutionCheckpoint
        {
            FormatVersion = ExecutionCheckpoint.CurrentFormatVersion,
            Mode = (int)GraphMode.Dag,
            Attempt = 1,
            PassEpoch = 1,
            Data = "A",
            Shape = nodes.Select(entry => entry.Key).ToList(),
            Types = nodes.Select(entry => entry.Node.GetType().Name).ToList(),
            EdgeShape = plan.Edges.Select(edge => edge.Key).ToList(),
            ActivationStates = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [keyOf[a]] = (int)NodeActivationState.Inactive,
                [keyOf[c]] = (int)NodeActivationState.Inactive,
                [keyOf[d]] = (int)NodeActivationState.Inactive,
            },
            Outputs = new Dictionary<string, object?>(StringComparer.Ordinal) { [keyOf[a]] = "A" },
            NodeExecutions =
            [
                new NodeExecutionCheckpoint
                {
                    NodeKey = keyOf[a], PassEpoch = 1, State = (int)NodeExecutionState.Completed,
                    Output = "A", Published = false,
                },
            ],
        };

        var resumed = new RuntimeContext();
        await PlanRuntimeHarness.RunAsync(graph, context: resumed, resumeFrom: checkpoint);

        Assert.AreEqual(RunOutcome.Completed, resumed.Outcome);
        Assert.HasCount(0, a.Calls, "the completed node is not driven again");
        Assert.HasCount(1, c.Calls, "the saved output is re-published to the outgoing edge");
        Assert.AreEqual("D", resumed.Result);
    }

    [TestMethod]
    public async Task PnfjIdempotencyKey_RemainsRunIdColonOrder()
    {
        var node = new ProbeNode("n");
        var graph = ProbeGraph.Compile(node);
        var context = new RuntimeContext { RunId = "run-1" };
        ((IRuntimeState)context).CompileBindings = graph.CompileBindings;

        string? key = null;
        node.Handler = (ctx, _) => { key = ((IIdempotentTaskContext)ctx).CurrentIdempotencyKey; return "ok"; };

        await DefaultNodeDriver.Instance.DriveAsync(node, null, context, plan: null, CancellationToken.None);

        Assert.AreEqual("run-1:0", key, "the PNFJ key is unchanged");
    }
}
