using System.Collections.ObjectModel;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Industrial.Tests.Engine;

/// <summary>
/// A host-side <see cref="IRuntimeContext"/> implementation (not <c>RuntimeContext</c>) that opts into the
/// optional capability and execution-state interfaces must get exactly the same engine behaviours as the
/// concrete session.
/// </summary>
[TestClass]
public sealed class CustomRuntimeContextTests
{
    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>Gate, observer, retry, sink, checkpoint, run id and outcome all work through the interfaces.</summary>
    [TestMethod]
    public async Task ACustomContext_GetsCapabilitiesAndExecutionState()
    {
        var context = new CapableContext();
        var gate = new RecordingGate();
        var observations = new List<ExecutionObservation>();
        var errors = new List<ExecutionError>();
        var store = new InMemoryCheckpointStore();

        context.Inner.ExecutionGate = gate;
        context.Inner.Observer = new DelegateExecutionObserver(observations.Add);
        context.Inner.RetryPolicy = new ExponentialBackoffRetry(maxAttempts: 2, baseDelayMs: 0);
        context.Inner.ErrorSink = new DelegateExecutionErrorSink(errors.Add);
        context.Inner.CheckpointStore = store;
        context.Inner.MaxParallelBranches = 2;

        var attempts = 0;
        string? capturedKey = null;
        var node = new ProbeNode("a");
        node.Handler = (taskContext, _) =>
        {
            capturedKey = (taskContext as IIdempotentTaskContext)?.CurrentIdempotencyKey;
            if (++attempts == 1) throw new InvalidOperationException("retry me");
            return "A";
        };

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(node), context, CancellationToken.None);

        Assert.AreEqual(2, attempts, "the retry policy was read through IRuntimeServices");
        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.IsFalse(string.IsNullOrEmpty(context.RunId), "the engine assigned a run id through the interface");
        Assert.IsNotNull(capturedKey, "the node saw the idempotency key through IIdempotentTaskContext");
        Assert.IsTrue(gate.Calls > 0, "the gate was awaited");
        Assert.IsTrue(observations.Count > 0, "the observer was notified");
        Assert.IsEmpty(errors, "a retried attempt is not a final failure");
        var checkpoint = await store.LoadAsync(CancellationToken.None);
        Assert.IsNotNull(checkpoint, "the checkpoint store was read through IRuntimeServices");
        Assert.AreEqual(context.RunId, checkpoint.RunId);
    }

    /// <summary>The engine keeps the entry seed and the final result through <see cref="IRuntimePayloadHost"/>.</summary>
    [TestMethod]
    public async Task ACustomContext_KeepsTheSeedAndResultPayload()
    {
        var context = new CapableContext { Seed = "seed" };
        var node = new ProbeNode("a") { Handler = (taskContext, _) => "out:" + taskContext.Input.Value };

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(node), context, CancellationToken.None);

        Assert.AreEqual("out:seed", context.Result, "the engine writes the result through IRuntimePayloadHost");
        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
    }

    /// <summary>Join, loop and compensation-timeout policies are read through <see cref="IRuntimeServices"/>.</summary>
    [TestMethod]
    public async Task ACustomContext_GetsTheHostPolicies()
    {
        var join = new RecordingJoinPolicy();
        var loop = new ExitLoopPolicy();
        var joinContext = new CapableContext();
        joinContext.Inner.JoinPolicy = join;
        var s = new ProbeNode("s") { Handler = (_, _) => "SRC" };
        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b") { Handler = (_, _) => "B" };
        var j = new ProbeNode("j");
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(s, b);
        ProbeGraph.Wire(a, j);
        ProbeGraph.Wire(b, j);

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(s), joinContext, CancellationToken.None);
        Assert.IsTrue(join.Calls > 0, "the host join policy was consulted");

        var loopContext = new CapableContext();
        loopContext.Inner.LoopPolicy = loop;
        var a2 = new ProbeNode("a2") { Handler = (_, _) => "A" };
        var b2 = new ProbeNode("b2") { Handler = (_, _) => "B" };
        ProbeGraph.Wire(a2, b2);
        ProbeGraph.Wire(b2, a2);

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(a2), loopContext, CancellationToken.None);
        Assert.IsTrue(loop.Calls > 0, "the host loop policy was consulted instead of the region cap");
        Assert.AreEqual(RunOutcome.Completed, loopContext.Outcome);

        var timeoutContext = new CapableContext();
        timeoutContext.Inner.CompensationTimeout = TimeSpan.FromMilliseconds(1);
        var compensable = new CompensableNode("effect")
        {
            Handler = (_, _) => "done",
            OnCompensate = (_, ct) => Task.Delay(TimeSpan.FromSeconds(30), ct),
        };
        var failing = new ProbeNode("failing");
        failing.Handler = (taskContext, _) =>
        {
            ((IRuntimeContext)taskContext).Error("deliberate");
            return null;
        };
        ProbeGraph.Wire(compensable, failing);

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(compensable), timeoutContext, CancellationToken.None);
        Assert.IsTrue(
            timeoutContext.Logs.Any(line => line.Contains("timed out", StringComparison.OrdinalIgnoreCase)),
            $"the host compensation timeout was applied; got: {string.Join(" | ", timeoutContext.Logs)}");
    }

    /// <summary>The session branch cap is read through <see cref="IRuntimeServices"/>, not the concrete session.</summary>
    [TestMethod]
    public async Task ACustomContext_HonoursTheSessionBranchCap()
    {
        var context = new CapableContext();
        context.Inner.MaxParallelBranches = 1;

        var (overlap, _) = await RunGatedFanOut(context);

        Assert.IsFalse(overlap, "a cap of one must serialise the group even for a custom context");
    }

    /// <summary>Host redirect, error sink and compensation are read through the optional interfaces.</summary>
    [TestMethod]
    public async Task ACustomContext_GetsRedirectSinkAndCompensation()
    {
        var context = new CapableContext();
        var errors = new List<ExecutionError>();
        var compensated = new List<string>();
        var redirects = 0;

        context.Inner.ErrorSink = new DelegateExecutionErrorSink(errors.Add);
        context.Inner.Compensation = new DelegateExecutionCompensation(item =>
            compensated.Add(((ProbeNode)item.Node).Name));
        context.Inner.HostRedirect = (_, _) =>
        {
            redirects++;
            return null; // decline: the flow ends, which is what this test wants to observe
        };

        var a = new ProbeNode("a") { Handler = (_, _) => "A" };
        var b = new ProbeNode("b");
        b.Handler = (ctx, _) =>
        {
            ((IRuntimeContext)ctx).Error("deliberate");
            return "B";
        };
        ProbeGraph.Wire(a, b);

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(a), context, CancellationToken.None);

        Assert.AreEqual(1, redirects, "the host redirect was asked");
        Assert.IsTrue(errors.Count >= 1, "the error sink received the failure");
        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        CollectionAssert.AreEqual(new[] { "b", "a" }, compensated, "compensation walked the driven prefix");
    }

    /// <summary>A context that implements only IRuntimeContext still runs the linear contract.</summary>
    [TestMethod]
    public async Task APlainContext_StillRunsTheLinearContract()
    {
        var context = new PlainContext();
        var node = new ProbeNode("a") { Handler = (_, _) => "A" };

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(node), context, CancellationToken.None);

        Assert.AreEqual("Completed", context.Status);
        Assert.HasCount(1, context.Logs);
    }

    /// <summary>Branches see their own idempotency key and forward sequence/observer capabilities.</summary>
    [TestMethod]
    public async Task ACustomContext_ForwardsCapabilitiesIntoBranches()
    {
        var context = new CapableContext();
        var observations = new List<ExecutionObservation>();
        context.Inner.Observer = new DelegateExecutionObserver(observations.Add);
        context.Inner.MaxParallelBranches = 2;

        var source = new ProbeNode("source") { Handler = (_, _) => "SRC" };
        var keys = new List<string?>();
        for (var index = 0; index < 2; index++)
        {
            var branch = new ProbeNode($"b{index}");
            branch.Handler = (taskContext, _) =>
            {
                lock (keys) keys.Add((taskContext as IIdempotentTaskContext)?.CurrentIdempotencyKey);
                return taskContext.Input.Value;
            };
            ProbeGraph.Wire(source, branch);
        }

        await new RuntimeEngine().RunAsync(ProbeGraph.Compile(source), context, CancellationToken.None);

        Assert.AreEqual("Completed", context.Status);
        Assert.HasCount(2, keys);
        Assert.IsTrue(keys.All(key => !string.IsNullOrEmpty(key)));
        Assert.AreEqual(2, keys.Distinct().Count(), "each branch has its own logical node key");
        Assert.IsTrue(observations.Count >= 2, "branch observations reached the host observer");
    }

    private static async Task<(bool Overlap, DateTime[] Starts)> RunGatedFanOut(
        CapableContext context, WorkflowRunOptions? options = null)
    {
        var source = new ProbeNode("s") { Handler = (_, _) => "SRC" };
        var a = new ProbeNode("a");
        var b = new ProbeNode("b");
        var join = new ProbeNode("j");
        ProbeGraph.Wire(source, a);
        ProbeGraph.Wire(source, b);
        ProbeGraph.Wire(a, join);
        ProbeGraph.Wire(b, join);

        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;
        var starts = new DateTime[2];
        var ends = new DateTime[2];

        async Task<object?> Body(int index, ITaskContext taskContext, CancellationToken ct)
        {
            starts[index] = DateTime.UtcNow;
            if (Interlocked.Increment(ref arrived) == 2) gate.TrySetResult(true);
            await Task.WhenAny(gate.Task, Task.Delay(1500, ct));
            ends[index] = DateTime.UtcNow;
            return taskContext.Input.IsSingle ? taskContext.Input.Value : string.Empty;
        }

        a.AsyncHandler = (taskContext, ct) => Body(0, taskContext, ct);
        b.AsyncHandler = (taskContext, ct) => Body(1, taskContext, ct);

        await new RuntimeEngine().RunAsync(
            ProbeGraph.Compile(source), context, CancellationToken.None, resumeFrom: null, options);
        return (starts[0] < ends[1] && starts[1] < ends[0], starts);
    }

    private sealed class RecordingJoinPolicy : IJoinPolicy
    {
        public int Calls { get; private set; }

        public JoinDecision Decide(in JoinContext context)
        {
            Calls++;
            var ids = new List<int>();
            for (var i = 0; i < context.Incoming.Count; i++)
            {
                if ((context.ArrivedMask[i >> 6] & (1UL << (i & 63))) != 0)
                {
                    ids.Add(context.Incoming[i].Id);
                    continue;
                }

                if ((context.DeadMask[i >> 6] & (1UL << (i & 63))) == 0)
                    return new JoinDecision(JoinOutcome.Wait);
            }

            return ids.Count == 0
                ? new JoinDecision(JoinOutcome.Skip, null, "inactive")
                : new JoinDecision(JoinOutcome.Ready, ids);
        }
    }

    private sealed class ExitLoopPolicy : ILoopPolicy
    {
        public int Calls { get; private set; }

        public LoopDecision Decide(in LoopContext context)
        {
            Calls++;
            return new LoopDecision(LoopDecisionKind.Exit, "host exit");
        }
    }

    private sealed class RecordingGate : IExecutionGate
    {
        public int Calls { get; private set; }

        public Task WaitAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    /// <summary>Only the required runtime contract; no optional interfaces.</summary>
    internal class PlainContext : IRuntimeContext, IInputSettable
    {
        public readonly RuntimeContext Inner = new();

        public Guid Uid { get => Inner.Uid; set => Inner.Uid = value; }
        public string? RunId { get => Inner.RunId; set => Inner.RunId = value; }
        public int Sequence { get => Inner.Sequence; set => Inner.Sequence = value; }
        public ObservableCollection<string> Logs { get => Inner.Logs; set => Inner.Logs = value; }
        public int NodeIndex { get => Inner.NodeIndex; set => Inner.NodeIndex = value; }
        public object? BranchKey { get => Inner.BranchKey; set => Inner.BranchKey = value; }
        public int Attempt { get => Inner.Attempt; set => Inner.Attempt = value; }
        public bool IsRunning { get => Inner.IsRunning; set => Inner.IsRunning = value; }
        public RunOutcome Outcome { get => Inner.Outcome; set => Inner.Outcome = value; }
        public string Status { get => Inner.Status; set => Inner.Status = value; }
        public int CurrentOrder { get => Inner.CurrentOrder; set => Inner.CurrentOrder = value; }
        public INodeComponent? Target { get => Inner.Target; set => Inner.Target = value; }
        public bool TargetReached { get => Inner.TargetReached; set => Inner.TargetReached = value; }
        public NodeInput Input { get => ((IInputSettable)Inner).Input; set => ((IInputSettable)Inner).Input = value; }
        public object? Value => null;
        public bool RedirectRequested { get => Inner.RedirectRequested; set => Inner.RedirectRequested = value; }
        public bool EndedWithError { get => Inner.EndedWithError; set => Inner.EndedWithError = value; }
        public int? PendingRedirectTarget { get => Inner.PendingRedirectTarget; set => Inner.PendingRedirectTarget = value; }
        public int? ActiveRedirectTarget { get => Inner.ActiveRedirectTarget; set => Inner.ActiveRedirectTarget = value; }
        public bool IsCompilePhase => false;
        public ISlotComponent? Sender => Inner.Sender;
        public ISlotComponent? Receiver => Inner.Receiver;

        public void Log(string entry) => Inner.Log(entry);
        public void Error(string message) => Inner.Error(message);
        public void Warn(string message) => Inner.Warn(message);
        public Task ErrorAsync(string message) => Inner.ErrorAsync(message);
        public Task WarnAsync(string message) => Inner.WarnAsync(message);
        public void Set(string key, object? value) => Inner.Set(key, value);
        public bool TryGet(string key, out object? value) => Inner.TryGet(key, out value);
        public void RegisterOutput(INodeComponent node, object? value) => Inner.RegisterOutput(node, value);
        public void ResetOutputs() => Inner.ResetOutputs();
        public IReadOnlyDictionary<INodeComponent, object?> CollectGroupedInputs(
            IEnumerable<INodeComponent> inputNodes) => Inner.CollectGroupedInputs(inputNodes);
    }

    internal sealed class CapableContext : PlainContext, IRuntimeServices, IRuntimeState, IIdempotentTaskContext, IRuntimePayloadHost
    {
        public int NextCalls { get; private set; }

        public object? Seed { get => Inner.Seed; set => Inner.Seed = value; }
        public object? Result { get => Inner.Result; set => Inner.Result = value; }

        public IExecutionGate? ExecutionGate => ((IRuntimeServices)Inner).ExecutionGate;
        public IExecutionObserver? Observer => ((IRuntimeServices)Inner).Observer;
        public INodeRetryPolicy? RetryPolicy => ((IRuntimeServices)Inner).RetryPolicy;
        public IExecutionErrorSink? ErrorSink => ((IRuntimeServices)Inner).ErrorSink;
        public IExecutionCompensation? Compensation => ((IRuntimeServices)Inner).Compensation;
        public IExecutionCheckpointStore? CheckpointStore => ((IRuntimeServices)Inner).CheckpointStore;
        public int? MaxParallelBranches => ((IRuntimeServices)Inner).MaxParallelBranches;
        public IJoinPolicy? JoinPolicy => ((IRuntimeServices)Inner).JoinPolicy;
        public ILoopPolicy? LoopPolicy => ((IRuntimeServices)Inner).LoopPolicy;
        public TimeSpan? CompensationTimeout => ((IRuntimeServices)Inner).CompensationTimeout;
        public Func<IRuntimeContext, INodeComponent, INodeComponent?>? HostRedirect => ((IRuntimeServices)Inner).HostRedirect;
        public bool LogsEnabled => ((IRuntimeServices)Inner).LogsEnabled;
        public TimeSpan? RunTimeout => ((IRuntimeServices)Inner).RunTimeout;
        public TimeSpan? NodeTimeout => ((IRuntimeServices)Inner).NodeTimeout;
        public INodeTimeoutPolicy? NodeTimeoutPolicy => ((IRuntimeServices)Inner).NodeTimeoutPolicy;

        public string? CurrentIdempotencyKey
        {
            get => ((IIdempotentTaskContext)Inner).CurrentIdempotencyKey;
            set => ((IRuntimeState)Inner).CurrentIdempotencyKey = value;
        }

        public IReadOnlyDictionary<INodeComponent, NodeCompileInfo>? CompileBindings
        {
            get => ((IRuntimeState)Inner).CompileBindings;
            set => ((IRuntimeState)Inner).CompileBindings = value;
        }

        public INodeComponent? CurrentNode
        {
            get => ((IRuntimeState)Inner).CurrentNode;
            set => ((IRuntimeState)Inner).CurrentNode = value;
        }

        public ExecutionReportLevel? ReportedLevel
        {
            get => ((IRuntimeState)Inner).ReportedLevel;
            set => ((IRuntimeState)Inner).ReportedLevel = value;
        }

        public IReadOnlyList<(INodeComponent Node, object? Output)> CompletedThisRun
            => ((IRuntimeState)Inner).CompletedThisRun;
        public int CompletedCount => ((IRuntimeState)Inner).CompletedCount;
        public int CompletedVersion => ((IRuntimeState)Inner).CompletedVersion;
        public int LastCheckpointVersion
        {
            get => ((IRuntimeState)Inner).LastCheckpointVersion;
            set => ((IRuntimeState)Inner).LastCheckpointVersion = value;
        }

        public int CheckpointInterval => ((IRuntimeState)Inner).CheckpointInterval;
        public IReadOnlyList<(INodeComponent Node, string Key)>? CheckpointNodes
        {
            get => ((IRuntimeState)Inner).CheckpointNodes;
            set => ((IRuntimeState)Inner).CheckpointNodes = value;
        }

        public void BuildCheckpointIndex(IReadOnlyList<(INodeComponent Node, string Key)> nodes)
            => ((IRuntimeState)Inner).BuildCheckpointIndex(nodes);

        public ExecutionCheckpoint Snapshot() => ((IRuntimeState)Inner).Snapshot();
        public bool TryGetRegisteredOutput(INodeComponent node, out object? value)
            => ((IRuntimeState)Inner).TryGetRegisteredOutput(node, out value);
        public Task ReportNodeAsync(INodeComponent? node, ExecutionReportLevel level, string message)
            => ((IRuntimeState)Inner).ReportNodeAsync(node, level, message);

        public int NextSequence()
        {
            NextCalls++;
            return ((IRuntimeState)Inner).NextSequence();
        }
    }
}
