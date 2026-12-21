using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// The opt-in thread-pool switch: node bodies may run on the pool, while every framework seam returns to the
/// host's captured context. There is no per-node marker and no capability gate.
/// </summary>
[TestClass]
public class ThreadingTests
{
    private static WorkflowRunOptions ThreadPool(int? maxParallelBranches = null)
        => new() { Threading = ExecutionThreading.ThreadPool, MaxParallelBranches = maxParallelBranches };

    private static async Task RunAsync(
        CompiledGraph graph, RuntimeContext context, WorkflowRunOptions? options, CancellationToken ct = default)
    {
        if (options is null)
            await new RuntimeEngine().RunAsync(graph, context, ct);
        else
            await new RuntimeEngine().RunAsync(graph, context, ct, resumeFrom: null, options);
    }

    // 在宿主上下文上同步跑完一趟：起点线程与泵线程都把同一个自定义上下文设为当前上下文。
    private static RuntimeContext RunOnHostContext(
        CompiledGraph graph, RuntimeContext context, WorkflowRunOptions? options, PumpSynchronizationContext pump)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(pump);
        try
        {
            var run = options is null
                ? new RuntimeEngine().RunAsync(graph, context, CancellationToken.None)
                : new RuntimeEngine().RunAsync(graph, context, CancellationToken.None, resumeFrom: null, options);
            Assert.IsTrue(run.Wait(TimeSpan.FromSeconds(30)), "the run did not finish");
            run.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        return context;
    }

    private static void RecordBody(ProbeNodeBase node, BodyObservation observation, object? value)
        => node.Handler = (_, _) =>
        {
            observation.Add(SynchronizationContext.Current, Thread.CurrentThread);
            return value;
        };

    [TestMethod]
    public void Threading_Inline_IsDefault()
    {
        var spec = GraphFixtures.Linear();
        var a = PlanRuntimeHarness.Find(spec, "a");
        var body = new BodyObservation();
        RecordBody(a, body, "A");
        RecordBody(PlanRuntimeHarness.Find(spec, "c"), new BodyObservation(), "C");
        RecordBody(PlanRuntimeHarness.Find(spec, "d"), new BodyObservation(), "D");
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);

        using var pump = new PumpSynchronizationContext();
        var context = RunOnHostContext(graph, new RuntimeContext { Seed = "S" }, options: null, pump);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, body.Contexts);
        Assert.AreSame(pump, body.Contexts[0], "Inline keeps the node body on the host context");
        // 宿主线程本身可能就是线程池线程（测试 runner 常见）；Inline 的契约是“仍在宿主上下文”，
        // 不是 IsThreadPoolThread == false。真正的 offload 会把捕获的上下文清空，由下一行覆盖。
    }

    [TestMethod]
    public void Threading_Inline_SuspendingNodesStayOnHostContext()
    {
        var spec = GraphFixtures.Linear();
        var contexts = new List<SynchronizationContext?>();
        foreach (var probe in spec.Nodes)
        {
            var label = probe.ToString();
            probe.AsyncHandler = async (_, ct) =>
            {
                contexts.Add(SynchronizationContext.Current);
                await Task.Delay(15, ct);
                contexts.Add(SynchronizationContext.Current);
                return label;
            };
        }

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        using var pump = new PumpSynchronizationContext();
        var context = RunOnHostContext(graph, new RuntimeContext { Seed = "S" }, options: null, pump);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(spec.Nodes.Count * 2, contexts);
        Assert.IsTrue(contexts.All(value => ReferenceEquals(value, pump)),
            "Inline keeps every continuation of a suspending node body — and every later node — on the host context");
    }

    [TestMethod]
    public void Threading_ThreadPool_RunsNodeBodyOnPoolThread()
    {
        var spec = GraphFixtures.Linear();
        var a = PlanRuntimeHarness.Find(spec, "a");
        var body = new BodyObservation();
        RecordBody(a, body, "A");
        RecordBody(PlanRuntimeHarness.Find(spec, "c"), new BodyObservation(), "C");
        RecordBody(PlanRuntimeHarness.Find(spec, "d"), new BodyObservation(), "D");
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);

        using var pump = new PumpSynchronizationContext();
        var context = RunOnHostContext(graph, new RuntimeContext { Seed = "S" }, ThreadPool(), pump);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, body.ThreadIds);
        Assert.IsTrue(body.PoolThreads[0], "the node body runs on the thread pool");
        Assert.AreNotEqual(pump.ThreadId, body.ThreadIds[0], "not the host thread");
        Assert.IsNull(body.Contexts[0], "the captured host context is cleared inside the body");
    }

    [TestMethod]
    public async Task Threading_MaxParallelBranches_BoundsConcurrentBodies()
    {
        var (spec, leaves) = WideFanout(6);
        var counter = new ConcurrencyCounter();

        foreach (var leaf in leaves)
        {
            var name = leaf.ToString();
            leaf.AsyncHandler = async (_, ct) =>
            {
                counter.Enter();
                await Task.Delay(120, ct);
                counter.Exit();
                return name;
            };
        }

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = new RuntimeContext { Seed = "S" };
        await RunAsync(graph, context, ThreadPool(maxParallelBranches: 2));

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.AreEqual(2, counter.MaxActive, "the scheduler's bound caps concurrently running bodies");
        foreach (var leaf in leaves) Assert.HasCount(1, leaf.Calls);
    }

    [TestMethod]
    public async Task Threading_MixedReadyNodes_AllComplete()
    {
        var spec = GraphFixtures.Diamond();
        var s = PlanRuntimeHarness.Find(spec, "s");
        var a = PlanRuntimeHarness.Find(spec, "a");
        var b = PlanRuntimeHarness.Find(spec, "b");
        var j = PlanRuntimeHarness.Find(spec, "j");

        var seenA = new BodyObservation();
        var seenB = new BodyObservation();
        RecordBody(s, new BodyObservation(), "S");
        RecordBody(a, seenA, "A");
        RecordBody(b, seenB, "B");
        object? joinInput = null;
        j.Handler = (ctx, _) => { joinInput = ctx.Input; return "J"; };

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = new RuntimeContext { Seed = "SEED" };
        await RunAsync(graph, context, ThreadPool());

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, a.Calls);
        Assert.HasCount(1, b.Calls);
        Assert.IsTrue(seenA.PoolThreads.Single());
        Assert.IsTrue(seenB.PoolThreads.Single());
        var input = Assert.IsInstanceOfType<NodeInput>(joinInput);
        Assert.HasCount(2, input.Arrivals, "the join still aggregates both offloaded branches");
        Assert.AreEqual("J", context.Result);
    }

    [TestMethod]
    public void Threading_HostContext_RestoredForObservationsCheckpointAndOutput()
    {
        var spec = GraphFixtures.Linear();
        var bodies = new List<BodyObservation>();
        foreach (var probe in spec.Nodes)
        {
            var body = new BodyObservation();
            bodies.Add(body);
            RecordBody(probe, body, probe.ToString());
        }

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var sink = new ContextRecordingSink();
        var observer = new ContextRecordingObserver();
        var store = new ContextRecordingStore();

        using var pump = new PumpSynchronizationContext();
        var context = new RuntimeContext
        {
            Seed = "S",
            ObservationSinks = [sink],
            Observer = observer,
            CheckpointStore = store,
        };

        RunOnHostContext(graph, context, ThreadPool(), pump);

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.IsTrue(bodies.All(body => body.PoolThreads.Single()), "node bodies run on the pool");
        Assert.IsTrue(bodies.All(body => body.Contexts.Single() is null), "node bodies have no host context");

        Assert.IsTrue(sink.Contexts.Count > 0);
        Assert.IsTrue(sink.Contexts.All(value => ReferenceEquals(value, pump)),
            "pipeline observations return to the host context");
        Assert.IsTrue(observer.Contexts.Count > 0);
        Assert.IsTrue(observer.Contexts.All(value => ReferenceEquals(value, pump)),
            "execution observations return to the host context");
        Assert.IsTrue(store.Contexts.Count > 0);
        Assert.IsTrue(store.Contexts.All(value => ReferenceEquals(value, pump)),
            "checkpoint saves return to the host context");
        Assert.IsTrue(store.SawOutputs, "the output registry was written before the checkpoint snapshot");
    }

    [TestMethod]
    public async Task Threading_Cancellation_StopsOffloadedBody_WithoutDoubleDrive()
    {
        var spec = GraphFixtures.Linear();
        var a = PlanRuntimeHarness.Find(spec, "a");
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        a.AsyncHandler = async (_, ct) =>
        {
            entered.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, ct);
            return "A";
        };
        RecordBody(PlanRuntimeHarness.Find(spec, "c"), new BodyObservation(), "C");
        RecordBody(PlanRuntimeHarness.Find(spec, "d"), new BodyObservation(), "D");

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        using var cts = new CancellationTokenSource();
        var context = new RuntimeContext { Seed = "S" };

        var run = new RuntimeEngine().RunAsync(graph, context, cts.Token, resumeFrom: null, ThreadPool());
        await entered.Task;
        cts.Cancel();
        await run;

        Assert.AreEqual(RunOutcome.Cancelled, context.Outcome);
        Assert.HasCount(1, a.Calls, "_executions still prevents a second drive of the abandoned body");
    }

    [TestMethod]
    public async Task Threading_Timeout_AbandonsBody_AndFailsTheDrive()
    {
        var spec = GraphFixtures.Linear();
        var a = PlanRuntimeHarness.Find(spec, "a");
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        a.AsyncHandler = async (_, ct) =>
        {
            entered.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, ct);
            return "A";
        };
        RecordBody(PlanRuntimeHarness.Find(spec, "c"), new BodyObservation(), "C");
        RecordBody(PlanRuntimeHarness.Find(spec, "d"), new BodyObservation(), "D");

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = new RuntimeContext { Seed = "S", NodeTimeout = TimeSpan.FromMilliseconds(80) };

        var run = new RuntimeEngine().RunAsync(graph, context, CancellationToken.None, resumeFrom: null, ThreadPool());
        await entered.Task;
        await run;

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.HasCount(1, a.Calls, "a timed-out body is abandoned, never re-driven");
        Assert.IsTrue(context.Logs.Any(line => line.Contains("exceeded its timeout", StringComparison.Ordinal)),
            $"the timeout must be reported; got: {string.Join(" | ", context.Logs)}");
    }

    [TestMethod]
    public async Task Threading_NodeException_FlowsThroughRetryAndFailure()
    {
        var spec = GraphFixtures.Linear();
        var a = PlanRuntimeHarness.Find(spec, "a");
        var body = new BodyObservation();
        a.Handler = (_, _) =>
        {
            body.Add(SynchronizationContext.Current, Thread.CurrentThread);
            throw new InvalidOperationException("boom");
        };
        RecordBody(PlanRuntimeHarness.Find(spec, "c"), new BodyObservation(), "C");
        RecordBody(PlanRuntimeHarness.Find(spec, "d"), new BodyObservation(), "D");

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var errorSink = new ContextRecordingErrorSink();
        var context = new RuntimeContext
        {
            Seed = "S",
            RetryPolicy = new OneRetryPolicy(),
            ErrorSink = errorSink,
        };

        await RunAsync(graph, context, ThreadPool());

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.HasCount(2, a.Calls, "one retry, then the failure is final");
        Assert.IsTrue(body.PoolThreads.All(isPool => isPool), "retries also run on the pool");
        Assert.IsTrue(errorSink.Errors.Count > 0, "the failure reaches the host sink");
    }

    [TestMethod]
    public void Threading_NodeReport_MarshalsBackToHostContext()
    {
        var spec = GraphFixtures.Linear();
        var a = PlanRuntimeHarness.Find(spec, "a");
        var body = new BodyObservation();
        a.AsyncHandler = async (ctx, ct) =>
        {
            body.Add(SynchronizationContext.Current, Thread.CurrentThread);
            await ((IRuntimeContext)ctx).ErrorAsync("node error");
            return "A";
        };
        RecordBody(PlanRuntimeHarness.Find(spec, "c"), new BodyObservation(), "C");
        RecordBody(PlanRuntimeHarness.Find(spec, "d"), new BodyObservation(), "D");

        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var errorSink = new ContextRecordingErrorSink();
        using var pump = new PumpSynchronizationContext();
        var context = new RuntimeContext { Seed = "S", ErrorSink = errorSink };

        RunOnHostContext(graph, context, ThreadPool(), pump);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.IsTrue(body.PoolThreads.Single(), "the node body ran on the pool");
        Assert.IsNull(body.Contexts.Single());
        Assert.IsTrue(errorSink.Errors.Count >= 1);
        Assert.IsTrue(errorSink.Contexts.All(value => ReferenceEquals(value, pump)),
            "node reports and run-level records all return to the host context");
        Assert.IsTrue(errorSink.Errors.Any(error =>
            ReferenceEquals(error.Node, a) && error.Level == ExecutionReportLevel.Error));
    }

    private static (GraphSpec Spec, ProbeNodeBase[] Leaves) WideFanout(int width)
    {
        var start = new ProbeNode("s");
        var nodes = new List<ProbeNodeBase> { start };
        var edges = new List<(ProbeNodeBase From, ProbeNodeBase To)>();
        var leaves = new ProbeNodeBase[width];
        for (var i = 0; i < width; i++)
        {
            var leaf = new ProbeNode($"n{i}");
            leaves[i] = leaf;
            nodes.Add(leaf);
            ProbeGraph.Wire(start, leaf);
            edges.Add((start, leaf));
        }

        return (new GraphSpec("WideFanout", start, nodes, edges), leaves);
    }

    private sealed class BodyObservation
    {
        private readonly object _gate = new();
        private readonly List<SynchronizationContext?> _contexts = [];
        private readonly List<bool> _poolThreads = [];
        private readonly List<int> _threadIds = [];

        public void Add(SynchronizationContext? context, Thread thread)
        {
            lock (_gate)
            {
                _contexts.Add(context);
                _poolThreads.Add(thread.IsThreadPoolThread);
                _threadIds.Add(thread.ManagedThreadId);
            }
        }

        public IReadOnlyList<SynchronizationContext?> Contexts { get { lock (_gate) return _contexts.ToArray(); } }
        public IReadOnlyList<bool> PoolThreads { get { lock (_gate) return _poolThreads.ToArray(); } }
        public IReadOnlyList<int> ThreadIds { get { lock (_gate) return _threadIds.ToArray(); } }
    }

    private sealed class ConcurrencyCounter
    {
        private int _active;
        private int _maxActive;

        public int MaxActive => Volatile.Read(ref _maxActive);

        public void Enter()
        {
            var now = Interlocked.Increment(ref _active);
            int seen;
            while (now > (seen = Volatile.Read(ref _maxActive)))
                Interlocked.CompareExchange(ref _maxActive, now, seen);
        }

        public void Exit() => Interlocked.Decrement(ref _active);
    }

    private sealed class ContextRecordingSink : IPipelineObservationSink
    {
        private readonly object _gate = new();
        private readonly List<SynchronizationContext?> _contexts = [];

        public IReadOnlyList<SynchronizationContext?> Contexts { get { lock (_gate) return _contexts.ToArray(); } }

        public Task OnObservedAsync(PipelineObservation observation, CancellationToken cancellationToken)
        {
            lock (_gate) _contexts.Add(SynchronizationContext.Current);
            return Task.CompletedTask;
        }
    }

    private sealed class ContextRecordingObserver : IExecutionObserver
    {
        private readonly object _gate = new();
        private readonly List<SynchronizationContext?> _contexts = [];

        public IReadOnlyList<SynchronizationContext?> Contexts { get { lock (_gate) return _contexts.ToArray(); } }

        public Task OnObservedAsync(ExecutionObservation observation, CancellationToken cancellationToken)
        {
            lock (_gate) _contexts.Add(SynchronizationContext.Current);
            return Task.CompletedTask;
        }
    }

    private sealed class ContextRecordingStore : IExecutionCheckpointStore
    {
        private readonly object _gate = new();
        private readonly List<SynchronizationContext?> _contexts = [];
        private ExecutionCheckpoint? _checkpoint;

        public IReadOnlyList<SynchronizationContext?> Contexts { get { lock (_gate) return _contexts.ToArray(); } }

        public bool SawOutputs { get { lock (_gate) return _checkpoint is { Outputs.Count: > 0 }; } }

        public Task SaveAsync(ExecutionCheckpoint checkpoint, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _contexts.Add(SynchronizationContext.Current);
                _checkpoint = checkpoint;
            }

            return Task.CompletedTask;
        }

        public Task<ExecutionCheckpoint?> LoadAsync(CancellationToken cancellationToken)
        {
            lock (_gate) return Task.FromResult(_checkpoint);
        }
    }

    private sealed class ContextRecordingErrorSink : IExecutionErrorSink
    {
        private readonly object _gate = new();
        private readonly List<ExecutionError> _errors = [];
        private readonly List<SynchronizationContext?> _contexts = [];

        public IReadOnlyList<ExecutionError> Errors { get { lock (_gate) return _errors.ToArray(); } }

        public IReadOnlyList<SynchronizationContext?> Contexts { get { lock (_gate) return _contexts.ToArray(); } }

        public Task OnErrorAsync(ExecutionError error, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _errors.Add(error);
                _contexts.Add(SynchronizationContext.Current);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class OneRetryPolicy : INodeRetryPolicy
    {
        public Task<TimeSpan?> NextRetryAsync(NodeFailure failure, CancellationToken cancellationToken)
            => Task.FromResult<TimeSpan?>(failure.RetryNumber <= 1 ? TimeSpan.Zero : null);
    }

    // 单线程宿主上下文：Post 排到专用线程，泵线程自己把本上下文设为当前上下文。
    private sealed class PumpSynchronizationContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly Thread _thread;

        public PumpSynchronizationContext()
        {
            _thread = new Thread(Pump) { IsBackground = true, Name = "threading-test-host" };
            _thread.Start();
        }

        public int ThreadId => _thread.ManagedThreadId;

        private void Pump()
        {
            SetSynchronizationContext(this);
            foreach (var (callback, state) in _queue.GetConsumingEnumerable())
                callback(state);
        }

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public override void Send(SendOrPostCallback d, object? state)
            => throw new NotSupportedException("the threading tests only post");

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(5));
            _queue.Dispose();
        }
    }
}
