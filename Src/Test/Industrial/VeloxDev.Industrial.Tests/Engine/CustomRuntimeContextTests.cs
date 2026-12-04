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

        Assert.AreEqual(2, attempts, "the retry policy was read through IRuntimeCapabilities");
        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.IsFalse(string.IsNullOrEmpty(context.RunId), "the engine assigned a run id through the interface");
        Assert.IsNotNull(capturedKey, "the node saw the idempotency key through IIdempotentTaskContext");
        Assert.IsTrue(gate.Calls > 0, "the gate was awaited");
        Assert.IsTrue(observations.Count > 0, "the observer was notified");
        Assert.IsEmpty(errors, "a retried attempt is not a final failure");
        var checkpoint = await store.LoadAsync(CancellationToken.None);
        Assert.IsNotNull(checkpoint, "the checkpoint store was read through IRuntimeCapabilities");
        Assert.AreEqual(context.RunId, checkpoint.RunId);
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
                return taskContext.Data;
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
    internal class PlainContext : IRuntimeContext
    {
        public readonly RuntimeContext Inner = new();

        public Guid Uid { get => Inner.Uid; set => Inner.Uid = value; }
        public int Sequence { get => Inner.Sequence; set => Inner.Sequence = value; }
        public ObservableCollection<string> Logs { get => Inner.Logs; set => Inner.Logs = value; }
        public CompileSegment? CurrentEntry { get => Inner.CurrentEntry; set => Inner.CurrentEntry = value; }
        public int NodeIndex { get => Inner.NodeIndex; set => Inner.NodeIndex = value; }
        public object? BranchKey { get => Inner.BranchKey; set => Inner.BranchKey = value; }
        public int Attempt { get => Inner.Attempt; set => Inner.Attempt = value; }
        public bool IsRunning { get => Inner.IsRunning; set => Inner.IsRunning = value; }
        public string Status { get => Inner.Status; set => Inner.Status = value; }
        public int CurrentOrder { get => Inner.CurrentOrder; set => Inner.CurrentOrder = value; }
        public INodeComponent? Target { get => Inner.Target; set => Inner.Target = value; }
        public bool TargetReached { get => Inner.TargetReached; set => Inner.TargetReached = value; }
        public object? Data { get => Inner.Data; set => Inner.Data = value; }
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

    internal sealed class CapableContext : PlainContext,
        IRuntimeCapabilities, IRuntimeExecutionState, INextSequence, IIdempotentTaskContext, IIdempotencyKeySink,
        IRuntimeTimeoutCapabilities
    {
        public int NextCalls { get; private set; }

        public IExecutionGate? ExecutionGate { get => Inner.ExecutionGate; }
        public IExecutionObserver? Observer { get => Inner.Observer; }
        public INodeRetryPolicy? RetryPolicy { get => Inner.RetryPolicy; }
        public IExecutionErrorSink? ErrorSink { get => Inner.ErrorSink; }
        public IExecutionCompensation? Compensation { get => Inner.Compensation; }
        public IExecutionCheckpointStore? CheckpointStore { get => Inner.CheckpointStore; }
        public int? MaxParallelBranches { get => Inner.MaxParallelBranches; }
        public Func<IRuntimeContext, INodeComponent, INodeComponent?>? HostRedirect { get => Inner.HostRedirect; }
        public bool LogsEnabled => ((IRuntimeCapabilities)Inner).LogsEnabled;
        public string? RunId { get => Inner.RunId; set => Inner.RunId = value; }
        public RunOutcome Outcome { get => Inner.Outcome; set => Inner.Outcome = value; }

        public string? CurrentIdempotencyKey
        {
            get => ((IIdempotentTaskContext)Inner).CurrentIdempotencyKey;
            set => ((IIdempotencyKeySink)Inner).CurrentIdempotencyKey = value;
        }

        public IReadOnlyDictionary<INodeComponent, NodeCompileInfo>? CompileBindings
        {
            get => ((IRuntimeExecutionState)Inner).CompileBindings;
            set => ((IRuntimeExecutionState)Inner).CompileBindings = value;
        }

        public INodeComponent? CurrentNode
        {
            get => ((IRuntimeExecutionState)Inner).CurrentNode;
            set => ((IRuntimeExecutionState)Inner).CurrentNode = value;
        }

        public ExecutionReportLevel? ReportedLevel
        {
            get => ((IRuntimeExecutionState)Inner).ReportedLevel;
            set => ((IRuntimeExecutionState)Inner).ReportedLevel = value;
        }

        public IReadOnlyList<(INodeComponent Node, object? Output)> CompletedThisRun
            => ((IRuntimeExecutionState)Inner).CompletedThisRun;
        public int CompletedCount => ((IRuntimeExecutionState)Inner).CompletedCount;
        public int CompletedVersion => ((IRuntimeExecutionState)Inner).CompletedVersion;
        public int LastCheckpointVersion
        {
            get => ((IRuntimeExecutionState)Inner).LastCheckpointVersion;
            set => ((IRuntimeExecutionState)Inner).LastCheckpointVersion = value;
        }

        public int CheckpointInterval => ((IRuntimeExecutionState)Inner).CheckpointInterval;
        public IReadOnlyList<(INodeComponent Node, string Key)>? CheckpointNodes
        {
            get => ((IRuntimeExecutionState)Inner).CheckpointNodes;
            set => ((IRuntimeExecutionState)Inner).CheckpointNodes = value;
        }

        public void BuildCheckpointIndex(IReadOnlyList<(INodeComponent Node, string Key)> nodes)
            => ((IRuntimeExecutionState)Inner).BuildCheckpointIndex(nodes);

        public ExecutionCheckpoint Snapshot() => ((IRuntimeExecutionState)Inner).Snapshot();
        public bool TryGetRegisteredOutput(INodeComponent node, out object? value)
            => ((IRuntimeExecutionState)Inner).TryGetRegisteredOutput(node, out value);
        public Task ReportNodeAsync(INodeComponent? node, ExecutionReportLevel level, string message)
            => ((IRuntimeExecutionState)Inner).ReportNodeAsync(node, level, message);

        public int Next()
        {
            NextCalls++;
            return Inner.Next();
        }

        public TimeSpan? RunTimeout => ((IRuntimeTimeoutCapabilities)Inner).RunTimeout;
        public TimeSpan? NodeTimeout => ((IRuntimeTimeoutCapabilities)Inner).NodeTimeout;
        public INodeTimeoutPolicy? NodeTimeoutPolicy => ((IRuntimeTimeoutCapabilities)Inner).NodeTimeoutPolicy;
    }
}
