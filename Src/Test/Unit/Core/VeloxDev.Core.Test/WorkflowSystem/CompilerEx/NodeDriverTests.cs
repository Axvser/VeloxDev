using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx;

/// <summary>
/// The node-driving seam itself: <see cref="DefaultNodeDriver"/> is what the structured engine delegates to, and
/// these tests drive it directly so the seams a future general executor relies on are pinned without an executor.
/// <para>
/// The surrounding graph behavior (redirect, fan-out aggregation, resume) stays in the engine tests; here the
/// subject is one drive's result, observations and side effects.
/// </para>
/// </summary>
[TestClass]
public class NodeDriverTests
{
    [TestMethod]
    public async Task DriveAsync_DrivesOneNode_RegistersItsOutput_AndSetsTheCompilePosition()
    {
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var graph = ProbeGraph.Compile(a);
        var context = new RuntimeContext { Seed = "seed", RunId = "run-1" };
        ((IRuntimeState)context).CompileBindings = graph.CompileBindings;

        var result = await DefaultNodeDriver.Instance.DriveAsync(a, null, context, null, CancellationToken.None);

        Assert.AreEqual("A", result.Value);
        Assert.IsNull(result.Error);
        Assert.IsFalse(result.TimedOut);
        Assert.AreEqual("A", context.Result, "the driver mirrors the output so the checkpoint it saves is current");
        Assert.AreEqual(0, context.CurrentOrder, "the compile order comes from the binding table");
        Assert.AreEqual("run-1:0", ((IIdempotentTaskContext)context).CurrentIdempotencyKey);
        Assert.IsTrue(((IRuntimeState)context).TryGetRegisteredOutput(a, out var output) && Equals(output, "A"));
    }

    /// <summary>
    /// Gate, retry and observer are resolved from the context and applied inside the drive, not by the caller.
    /// This is the seam that used to live only in <c>RuntimeEngine.DriveAsync</c>.
    /// </summary>
    [TestMethod]
    public async Task DriveAsync_UsesGateRetryAndObserver()
    {
        var gateCalls = 0;
        var observations = new List<ExecutionObservation>();
        var tries = 0;
        string? keySeenByNode = null;
        var a = new ProbeNode("a");
        a.Handler = (ctx, _) =>
        {
            keySeenByNode = (ctx as IIdempotentTaskContext)?.CurrentIdempotencyKey;
            if (++tries == 1) throw new InvalidOperationException("first attempt fails");
            return "A";
        };
        var context = new RuntimeContext
        {
            RunId = "run-1",
            Attempt = 1,
            ExecutionGate = new DelegateExecutionGate(_ => { gateCalls++; return Task.CompletedTask; }),
            RetryPolicy = new ExponentialBackoffRetry(maxAttempts: 2, baseDelayMs: 0),
            Observer = new DelegateExecutionObserver(observations.Add),
        };
        ((IRuntimeState)context).CompileBindings = ProbeGraph.Compile(a).CompileBindings;

        var result = await DefaultNodeDriver.Instance.DriveAsync(a, null, context, null, CancellationToken.None);

        Assert.AreEqual("A", result.Value);
        Assert.AreEqual(2, tries, "the retry policy is read and honoured inside the drive");
        Assert.AreEqual(1, gateCalls, "the gate is awaited before the drive");
        Assert.AreEqual("run-1:0", keySeenByNode, "the idempotency key is written before the node runs");
        Assert.AreEqual(1, context.Attempt, "a retry is not a new pass over the graph");
        ExecutionObservationKind[] expected =
        [
            ExecutionObservationKind.NodeStarted,
            ExecutionObservationKind.NodeFailed,
            ExecutionObservationKind.NodeRetried,
            ExecutionObservationKind.NodeStarted,
            ExecutionObservationKind.NodeSucceeded,
        ];
        CollectionAssert.AreEqual(expected, observations.Select(o => o.Kind).ToArray());
    }

    [TestMethod]
    public async Task DriveAsync_NodeTimeout_ReturnsATimedOutFailure()
    {
        var a = new ProbeNode("a");
        a.AsyncHandler = async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return "A";
        };
        var context = new RuntimeContext { NodeTimeout = TimeSpan.FromMilliseconds(50) };
        ((IRuntimeState)context).CompileBindings = ProbeGraph.Compile(a).CompileBindings;

        var result = await DefaultNodeDriver.Instance.DriveAsync(a, null, context, null, CancellationToken.None);

        Assert.IsTrue(result.TimedOut, "a timeout is reported in the result, not only as an exception");
        Assert.IsInstanceOfType<TimeoutException>(result.Error);
        Assert.IsNull(result.Value);
        Assert.IsNull(context.Result, "a failed drive leaves the session payload untouched");
        Assert.IsTrue(((IRuntimeState)context).TryGetRegisteredOutput(a, out var output) && output is null);
    }

    [TestMethod]
    public async Task DriveAsync_InjectsGroupDataForAJoinFromTheBindingTable()
    {
        var p = new ProbeNode("p") { Handler = (_, _) => "SRC" };
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        var join = new ProbeNode("join");
        ProbeGraph.Wire(p, a);
        ProbeGraph.Wire(p, b);
        ProbeGraph.Wire(a, join);
        ProbeGraph.Wire(b, join);

        var context = new RuntimeContext();
        ((IRuntimeState)context).CompileBindings = ProbeGraph.Compile(p).CompileBindings;
        context.RegisterOutput(a, "A");
        context.RegisterOutput(b, "B");

        object? seen = null;
        join.Handler = (ctx, _) => { seen = ctx.Input; return "J"; };
        var result = await DefaultNodeDriver.Instance.DriveAsync(join, null, context, null, CancellationToken.None);

        Assert.AreEqual("J", result.Value);
        var input = Assert.IsInstanceOfType<NodeInput>(seen, "a plural input still arrives as the join shape");
        Assert.AreEqual(2, input.Count);
        Assert.IsTrue(input.TryGetNode(a, out var fromA) && Equals(fromA, "A"));
        Assert.IsTrue(input.TryGetNode(b, out var fromB) && Equals(fromB, "B"));
    }

    /// <summary>
    /// The general-mode entry point: a <see cref="NodePlan"/> supplies the order and join inputs when the graph has
    /// no legacy binding table. PNFJ passes <c>null</c> and keeps reading the bindings exactly as before.
    /// </summary>
    [TestMethod]
    public async Task DriveAsync_PlanSuppliesOrderAndJoinInputs()
    {
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        var join = new ProbeNode("join");
        var plan = new NodePlan(join, order: 7, inputNodes: [a, b]);

        var context = new RuntimeContext();
        context.RegisterOutput(a, "A");
        context.RegisterOutput(b, "B");

        object? seen = null;
        join.Handler = (ctx, _) => { seen = ctx.Input; return "J"; };
        var result = await DefaultNodeDriver.Instance.DriveAsync(join, null, context, plan, CancellationToken.None);

        Assert.AreEqual("J", result.Value);
        Assert.AreEqual(7, context.CurrentOrder, "the plan order replaces the missing binding table");
        var input = Assert.IsInstanceOfType<NodeInput>(seen);
        Assert.AreEqual(2, input.Count);
    }

    /// <summary>
    /// A branch facade must not write a per-node checkpoint: the group boundary owns that save, or a resume would
    /// see a half-run fan-out. The driver is where the skip lives.
    /// </summary>
    [TestMethod]
    public async Task DriveAsync_InsideABranchScope_DoesNotSaveAPerNodeCheckpoint()
    {
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var store = new InMemoryCheckpointStore();
        var session = new RuntimeContext { CheckpointStore = store };
        ((IRuntimeState)session).CompileBindings = ProbeGraph.Compile(a).CompileBindings;
        var branch = new BranchRuntimeContext(session);

        var result = await DefaultNodeDriver.Instance.DriveAsync(a, null, branch, null, CancellationToken.None);

        Assert.AreEqual("A", result.Value);
        Assert.IsNull(await store.LoadAsync(CancellationToken.None),
            "a branch drive must leave the checkpoint to the fan-out boundary");
    }

    [TestMethod]
    public async Task DriveAsync_AnErrorLevelReport_ReturnsNullAndRegistersNull()
    {
        var a = new ProbeNode("a");
        a.Handler = (ctx, _) =>
        {
            ((IRuntimeContext)ctx).Error("the interpreter died");
            return "A";
        };
        var context = new RuntimeContext();
        ((IRuntimeState)context).CompileBindings = ProbeGraph.Compile(a).CompileBindings;

        var result = await DefaultNodeDriver.Instance.DriveAsync(a, null, context, null, CancellationToken.None);

        Assert.IsNull(result.Value, "an Error-level drive counts as having produced null");
        Assert.AreEqual(ExecutionReportLevel.Error, result.ReportedLevel);
        Assert.IsNull(context.Result);
        Assert.IsTrue(((IRuntimeState)context).TryGetRegisteredOutput(a, out var output) && output is null);
    }
}
