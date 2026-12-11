using System.Diagnostics;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// Runtime façade: drives one compiled plan through the executor.
/// <para>
/// Every compiled graph carries a general <see cref="GraphPlan"/>; there is no second (structured) pipeline. The
/// executor owns batches, joins, loops, redirects, checkpoints and node-level compensation. This façade owns the
/// run-scoped concerns around it: the run id and timeout, the checkpoint shape check, the host
/// <see cref="IExecutionCompensation"/> callback, and the run-level observations.
/// </para>
/// <para>
/// Optional capabilities and engine state are read from optional interfaces on the session —
/// <see cref="IRuntimeServices"/> and <see cref="IRuntimeState"/> — so a host-side <see cref="IRuntimeContext"/>
/// implementation gets the same gate, observer, retry, error sink, compensation, checkpointing, idempotency key and
/// outcome as the built-in <see cref="RuntimeContext"/>.
/// </para>
/// </summary>
public sealed class RuntimeEngine
{
    /// <summary>
    /// Drives <paramref name="graph"/> to its end through the plan executor, and writes how it ended to
    /// <see cref="IRunProgress.Outcome"/> when the session exposes it.
    /// </summary>
    /// <param name="graph">The compiled graph to drive.</param>
    /// <param name="context">The session to drive it with.</param>
    /// <param name="ct">The host's token: cancelling stops the run at the next node boundary.</param>
    /// <param name="resumeFrom">
    /// A checkpoint to carry on from. The plan executor restores its records by stable key, and
    /// <see cref="ExecutionCheckpoint.Shape"/> must match this graph.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="resumeFrom"/> was taken over a different graph. Refused before the session is touched, since
    /// the alternative is driving the wrong nodes with someone else's outputs.
    /// </exception>
    public Task RunAsync(CompiledGraph graph, IRuntimeContext context, CancellationToken ct, ExecutionCheckpoint? resumeFrom = null)
        => RunAsync(graph, context, ct, resumeFrom, options: null);

    /// <summary>
    /// Drives <paramref name="graph"/> with a per-run execution policy. The policy only affects this call.
    /// </summary>
    /// <param name="graph">The compiled graph to drive.</param>
    /// <param name="context">The session to drive it with.</param>
    /// <param name="ct">The host's token.</param>
    /// <param name="resumeFrom">An optional checkpoint to carry on from.</param>
    /// <param name="options">
    /// The threading policy for this run; <c>null</c> keeps <see cref="ExecutionThreading.Inline"/>. Under
    /// <see cref="ExecutionThreading.ThreadPool"/> node bodies may run concurrently on the pool, and the node
    /// author owns thread safety and UI marshalling. Only the node body is offloaded: observations, output
    /// registration, checkpoints, error records and cancellation continue on the host's captured context.
    /// </param>
    public async Task RunAsync(
        CompiledGraph graph,
        IRuntimeContext context,
        CancellationToken ct,
        ExecutionCheckpoint? resumeFrom,
        WorkflowRunOptions? options)
    {
        // 宿主上下文必须在任何 await 之前取：线程池里的节点体之外，所有框架接缝都要回到它。
        var hostContext = SynchronizationContext.Current;
        var previousScheduler = ThreadPoolScheduler.Current;
        var scheduler = options?.Threading == ExecutionThreading.ThreadPool
            ? ThreadPoolScheduler.BeginRun(hostContext, EffectiveMaxParallelism(options, context))
            : null;

        try
        {
            await RunCoreAsync(graph, context, ct, resumeFrom, options).ConfigureAwait(true);
        }
        finally
        {
            if (scheduler is not null) ThreadPoolScheduler.EndRun(previousScheduler);
        }
    }

    private async Task RunCoreAsync(
        CompiledGraph graph,
        IRuntimeContext context,
        CancellationToken ct,
        ExecutionCheckpoint? resumeFrom,
        WorkflowRunOptions? options)
    {
        if (graph?.Plan is not { } plan || context is null) return;
        var capabilities = context as IRuntimeServices;
        var state = context as IRuntimeState;
        using var timeoutCts = new CancellationTokenSource();
        if (capabilities?.RunTimeout is { } runTimeout)
        {
            if (runTimeout < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(capabilities), runTimeout, "RunTimeout cannot be negative.");
            timeoutCts.CancelAfter(runTimeout);
        }

        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        var runToken = runCts.Token;
        var timedOut = false;
        var startedAt = Stopwatch.GetTimestamp();

        // 编译身份是图的属性，不是节点的属性。整趟运行只取这一份；具体类会话也存一份，
        // 供节点自己调 ErrorAsync/WarnAsync 时取 Order（计划路径另有 NodePlan 提供同一顺序）。
        var bindings = graph.CompileBindings;
        if (state is not null) state.CompileBindings = bindings;

        // 形状先校验、后动会话：不符就抛，会话一个字段都不碰。
        IReadOnlyList<(INodeComponent Node, string Key)>? nodes = null;
        if (resumeFrom is not null || capabilities?.CheckpointStore is not null)
            nodes = ExecutionCheckpoint.NodesOf(plan);
        if (resumeFrom is not null) RequireSameShape(nodes!, resumeFrom, plan);

        {
            // The id is what lets a store refuse another run's checkpoint; a new run gets one, a resume adopts
            // the checkpoint's, and an explicit mismatch is refused before the session is touched.
            var resumedId = resumeFrom?.RunId;
            if (string.IsNullOrEmpty(context.RunId))
            {
                context.RunId = string.IsNullOrEmpty(resumedId)
                    ? Guid.NewGuid().ToString("N")
                    : resumedId;
            }
            else if (!string.IsNullOrEmpty(resumedId) &&
                     !string.Equals(context.RunId, resumedId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The checkpoint belongs to run '{resumedId}', not run '{context.RunId}'.");
            }
        }

        // 2PC 恢复在执行器之前：先给孤儿记录收尾，再把已提交但还没写进检查点的产物补回去。
        // 恢复失败（租约被占、资源无法重建）整趟拒绝启动，避免第二个进程重复驱动同一笔效果。
        // 合成/补入的检查点指纹取自同一计划，形状必然匹配；已有检查点只追加记录，不改 Shape/EdgeShape。
        if (context is ITransactionHost { TransactionsEnabled: true, Transactions: { } coordinator })
        {
            var report = await coordinator.RecoverAsync(context.RunId ?? string.Empty, CancellationToken.None)
                .ConfigureAwait(false);
            if (report.Committed.Count > 0)
            {
                var recoveryEpoch = resumeFrom is not null
                    ? (resumeFrom.PassEpoch > 0 ? resumeFrom.PassEpoch : Math.Max(1, resumeFrom.Attempt))
                    : 1;
                resumeFrom = TransactionRecovery.MergeIntoCheckpoint(
                    plan, context.RunId ?? string.Empty, resumeFrom, report.Committed, recoveryEpoch);

                // 原来没有检查点时 nodes 未算过；恢复补出一份后，会话仍需要这张按节点取键的表。
                if (nodes is null) nodes = ExecutionCheckpoint.NodesOf(plan);
            }
        }

        context.IsRunning = true;
        context.Status = "Running";
        context.ResetOutputs();
        context.TargetReached = false;

        // 恢复放在清空之后：ResetOutputs 会把产物表清掉，检查点由执行器在这之后铺回去。
        if (state is not null)
        {
            state.CheckpointNodes = nodes;
            if (nodes is not null) state.BuildCheckpointIndex(nodes);
        }

        // The pass epoch. A fresh run starts at 1 (a redirect increments it); a resume adopts the checkpoint's.
        context.Attempt = resumeFrom is null ? 1 : resumeFrom.Attempt;

        // 链式载荷：新运行从会话种子起步；恢复以检查点里的结果作为新的起点。
        if (resumeFrom is not null)
        {
            SetSeed(context, resumeFrom.Data);
            SetResult(context, resumeFrom.Data);
        }

        var executor = (context as IRuntimeExecutionHost)?.PlanExecutor ?? new GeneralGraphExecutor();
        // 批次上限与线程池信号量必须看同一份运行策略，否则运行选项对批次不生效。
        if (executor is IRunOptionsAware aware) aware.RunOptions = options;
        try
        {
            await ObserveAsync(capabilities, state, context, ExecutionObservationKind.RunStarted, null, null, TimeSpan.Zero, runToken);
            try
            {
                await executor.ExecuteAsync(plan, context, runToken, resumeFrom).ConfigureAwait(false);
            }
            finally
            {
                context.Status = context.EndedWithError ? "Stopped" : "Completed";
            }
        }
        catch (OperationCanceledException ex)
        {
            context.Status = "Stopped";
            timedOut = timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested;
            if (timedOut)
            {
                var limit = capabilities!.RunTimeout!.Value;
                await ReportErrorAsync(capabilities, state, context, bindings, ExecutionFailurePhase.Run, null,
                    $"The run exceeded its timeout of {limit}.",
                    new TimeoutException($"The run exceeded its timeout of {limit}."), CancellationToken.None);
            }
            else
            {
                // 只报给 sink，不写日志：宿主自己停的运行不是失败。
                await NotifyErrorAsync(capabilities, state, context, bindings, ExecutionFailurePhase.Run, null, "The run was cancelled.", ex, CancellationToken.None);
            }
        }
        finally
        {
            context.IsRunning = false;
            var outcome = timedOut ? RunOutcome.TimedOut : OutcomeOf(context);
            context.Outcome = outcome;
            // 只在一轮完整结束时补最后一份；执行器在批次/迭代边界已经保存过。
            if (outcome == RunOutcome.Completed && capabilities?.CheckpointStore is not null)
                await SaveCheckpointAsync(capabilities, state, context, CancellationToken.None, force: true);
            // 计划执行器拥有节点级台账；这里只补宿主 IExecutionCompensation 回调。
            await CompensateAsync(capabilities, state, context, bindings, outcome);
            await ObserveAsync(capabilities, state, context, ExecutionObservationKind.RunEnded, null, null, ElapsedSince(startedAt), CancellationToken.None);
        }
    }

    // 会话载荷走可选契约：宿主自带 IRuntimeContext 时实现 IRuntimePayloadHost 即可拿到同样的种子与结果。
    internal static object? SeedOf(IRuntimeContext context)
        => (context as IRuntimePayloadHost)?.Seed;

    internal static object? ResultOf(IRuntimeContext context)
        => (context as IRuntimePayloadHost)?.Result;

    // 节点输入只在引擎侧写：节点合约保持只读，自定义 IRuntimeContext 实现 IInputSettable 才能被驱动。
    internal static void SetInput(IRuntimeContext context, NodeInput input)
    {
        if (context is IInputSettable settable) settable.Input = input;
    }

    internal static void SetResult(IRuntimeContext context, object? value)
    {
        if (context is IRuntimePayloadHost host) host.Result = value;
    }

    internal static void SetSeed(IRuntimeContext context, object? value)
    {
        if (context is IRuntimePayloadHost host) host.Seed = value;
    }

    internal static IEngineSignalPort SignalPortOf(IRuntimeContext context)
        => (context as IRuntimeExecutionHost)?.SignalPort ?? DefaultEngineSignalPort.Instance;

    internal static EngineSignalContext RuntimeSignalContext(
        IEngineSignal signal, INodeComponent node, IRuntimeContext context)
        => new(
            signal,
            node,
            context,
            null,
            context,
            null,
            (context as IRuntimeExecutionHost)?.SignalPublisher ?? NoOpEngineSignalPublisher.Instance);

    // 按引擎原有方式记一次失败（一行日志），并把同一条失败交给可选的 sink。
    internal static async Task ReportErrorAsync(
        IRuntimeServices? capabilities, IRuntimeState? state, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo>? bindings,
        ExecutionFailurePhase phase, INodeComponent? node,
        string message, Exception? error, CancellationToken ct)
    {
        context.Error(message);
        await NotifyErrorAsync(capabilities, state, context, bindings, phase, node, message, error, ct);
    }

    // 只交给 sink、不写日志：日志里已经有这条失败，或者本就不该有（宿主主动取消不是错误）。
    private static async Task NotifyErrorAsync(
        IRuntimeServices? capabilities, IRuntimeState? state, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo>? bindings,
        ExecutionFailurePhase phase, INodeComponent? node,
        string message, Exception? error, CancellationToken ct)
    {
        if (capabilities?.ErrorSink is not { } sink) return;
        var order = node is not null && bindings is not null && bindings.TryGetValue(node, out var info)
            ? info.Order
            : -1;
        var record = new ExecutionError(phase, node, message, error, context.Attempt, order);
        try
        {
            // 运行级失败可能在线程池上收尾（执行器内部 ConfigureAwait(false)）；记录仍回宿主上下文。
            await (ThreadPoolScheduler.Current is { } scheduler
                ? scheduler.DispatchIfNotOnCaptured(() => sink.OnErrorAsync(record, ct))
                : sink.OnErrorAsync(record, ct));
        }
        catch (Exception ex)
        {
            context.Log($"[ErrorSink] the failure was not recorded: {ex.Message}");   // 报告失败不能自己添一条失败
        }
    }

    // 把这一轮驱动过的节点按逆序交给可选的宿主补偿器 —— 前提是运行以 Failed/Cancelled/TimedOut 收尾。
    // 节点级补偿由计划执行器负责；这里只保留宿主 IExecutionCompensation。
    private static async Task CompensateAsync(
        IRuntimeServices? capabilities, IRuntimeState? state, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings, RunOutcome outcome)
    {
        if (outcome is not (RunOutcome.Failed or RunOutcome.Cancelled or RunOutcome.TimedOut)) return;
        if (state is null) return;
        if (capabilities?.Compensation is not { } compensation) return;

        var completed = state.CompletedThisRun;
        for (var i = completed.Count - 1; i >= 0; i--)
        {
            var (node, output) = completed[i];
            // 自补偿节点归计划执行器的 ICompensator 台账所有：这里再回调一次宿主就是把同一效果撤两次。
            // 两条接缝因此互斥——有 ICompensator 的节点只走节点级，没有的才交给整轮宿主回调。
            if (GeneralGraphExecutor.ResolveCompensator(node) is not null) continue;
            var order = bindings.TryGetValue(node, out var info) ? info.Order : -1;
            try
            {
                // 不传运行令牌：取消之后它已取消，而清理恰恰是仍然必须发生的那件事。
                await compensation.CompensateAsync(new NodeCompensation(node, output, order), CancellationToken.None);
            }
            catch (Exception ex)
            {
                // 尽力而为：一个节点撤不回来，既不能盖住最初那次失败，也不能连累后面还没撤的节点。
                context.Log($"[Compensation] {node.GetType().Name} was not compensated: {ex.Message}");
            }
        }
    }

    // 发一条观察给可选的观察者，它拿它做什么都不影响运行：抛异常只换回一行日志。
    internal static Task ObserveAsync(
        IRuntimeServices? capabilities, IRuntimeState? state, IRuntimeContext context,
        ExecutionObservationKind kind, INodeComponent? node,
        string? detail, TimeSpan elapsed, CancellationToken ct)
    {
        // ThreadPool 运行里，池线程上的观察要回到运行开始的宿主上下文；Inline 与已在宿主上的调用不多绕。
        if (ThreadPoolScheduler.Current is not { } scheduler)
            return ObserveInlineAsync(capabilities, state, context, kind, node, detail, elapsed, ct);

        return scheduler.DispatchIfNotOnCaptured(
            () => ObserveInlineAsync(capabilities, state, context, kind, node, detail, elapsed, ct));
    }

    private static Task ObserveInlineAsync(
        IRuntimeServices? capabilities, IRuntimeState? state, IRuntimeContext context,
        ExecutionObservationKind kind, INodeComponent? node,
        string? detail, TimeSpan elapsed, CancellationToken ct)
    {
        // 组件观察与 DI sink 和宿主观察者相互独立；没有消费者时不要进 async 状态机。
        _ = ObservePipelineAsync(context, kind, node, detail, elapsed, ct);

        if (capabilities?.Observer is not { } observer) return Task.CompletedTask;
        return ObserveCoreAsync(observer, context, kind, node, detail, elapsed, ct);
    }

    private static async Task ObservePipelineAsync(
        IRuntimeContext context,
        ExecutionObservationKind kind,
        INodeComponent? node,
        string? detail,
        TimeSpan elapsed,
        CancellationToken ct)
    {
        var mapped = kind switch
        {
            ExecutionObservationKind.RunStarted => PipelineObservationKind.RunStarted,
            ExecutionObservationKind.BranchStarted => PipelineObservationKind.BranchStarted,
            ExecutionObservationKind.BranchEnded => PipelineObservationKind.BranchCompleted,
            ExecutionObservationKind.NodeStarted => PipelineObservationKind.NodeStarted,
            ExecutionObservationKind.NodeSucceeded => PipelineObservationKind.NodeSucceeded,
            ExecutionObservationKind.NodeFailed => PipelineObservationKind.NodeFailed,
            ExecutionObservationKind.NodeRetried => PipelineObservationKind.NodeRetried,
            ExecutionObservationKind.RunEnded => context.EndedWithError
                ? PipelineObservationKind.RunFailed
                : PipelineObservationKind.RunCompleted,
            _ => (PipelineObservationKind?)null,
        };

        if (mapped is not { } pipelineKind)
            return;

        var observation = new PipelineObservation(
            pipelineKind,
            EngineSignalPhase.Runtime,
            0,
            DateTimeOffset.UtcNow,
            node,
            null,
            context,
            null,
            null,
            elapsed,
            detail);

        await PublishObservationAsync(context, observation, node, ct).ConfigureAwait(false);
    }

    private static async Task PublishObservationAsync(
        IRuntimeContext context,
        PipelineObservation observation,
        INodeComponent? node,
        CancellationToken ct)
    {
        var host = context as IRuntimeExecutionHost;
        var sinks = host?.ObservationSinks;

        // 组件只收主体是它自己的事件；组件不是 handler 时由 dispatch 交给 helper 的自由模式入口。
        if (node is not null)
        {
            try
            {
                var signal = new PipelineObservedSignal(observation);
                var signalContext = new EngineSignalContext(
                    signal,
                    node,
                    context,
                    null,
                    context,
                    observation,
                    host?.SignalPublisher ?? NoOpEngineSignalPublisher.Instance);

                await NodeFreeModeDispatch
                    .ObserveAsync(node, observation, signalContext, SignalPortOf(context), ct)
                    .ConfigureAwait(false);
            }
            catch
            {
                // 观察不得改变运行。
            }
        }

        if (sinks is { Count: > 0 })
        {
            foreach (var sink in sinks)
            {
                try
                {
                    await sink.OnObservedAsync(observation, ct).ConfigureAwait(false);
                }
                catch
                {
                    // 一个 sink 的 bug 不影响运行或其它 sink。
                }
            }
        }
    }

    // 定向观察：主体是该组件，组件与 DI sink 都收。
    internal static void ObserveComponent(
        IRuntimeContext context,
        PipelineObservationKind kind,
        INodeComponent node,
        object? value = null,
        string? message = null)
    {
        _ = ObserveComponentAsync(context, kind, node, value, message);
    }

    // 与 ObserveComponent 相同，但等待投递完成。通用执行器用它把观察排在下一步之前。
    internal static Task ObserveComponentAsync(
        IRuntimeContext context,
        PipelineObservationKind kind,
        INodeComponent node,
        object? value = null,
        string? message = null)
    {
        if (ThreadPoolScheduler.Current is not { } scheduler)
            return PublishComponentObservationAsync(context, kind, node, value, message);

        return scheduler.DispatchIfNotOnCaptured(
            () => PublishComponentObservationAsync(context, kind, node, value, message));
    }

    private static Task PublishComponentObservationAsync(
        IRuntimeContext context,
        PipelineObservationKind kind,
        INodeComponent node,
        object? value,
        string? message)
    {
        var observation = new PipelineObservation(
            kind,
            EngineSignalPhase.Runtime,
            0,
            DateTimeOffset.UtcNow,
            node,
            null,
            context,
            null,
            null,
            value,
            message);

        return PublishObservationAsync(context, observation, node, CancellationToken.None);
    }

    private static async Task ObserveCoreAsync(
        IExecutionObserver observer, IRuntimeContext context, ExecutionObservationKind kind, INodeComponent? node,
        string? detail, TimeSpan elapsed, CancellationToken ct)
    {
        var observation = new ExecutionObservation(kind, node, detail, context.Attempt, elapsed);
        try
        {
            await observer.OnObservedAsync(observation, ct);
        }
        catch (Exception ex)
        {
            context.Log($"[Observer] {kind} was not observed: {ex.Message}");
        }
    }

    // 运行结局：把 Status 与 EndedWithError 这两个老成员读准。
    private static RunOutcome OutcomeOf(IRuntimeContext context)
        => context.Status switch
        {
            "Completed" => RunOutcome.Completed,
            // "Stopped" 一个词担着两种收尾，靠 EndedWithError 分开。
            "Stopped" => context.EndedWithError ? RunOutcome.Failed : RunOutcome.Cancelled,
            // 还在跑，或者根本没跑起来 —— 异常穿出 RunAsync 时 Status 就停在这个分支上。
            _ => RunOutcome.Unknown,
        };

    // 形状不符就明确拒绝：恢复要驱动的是「同一个图的同一些节点」。
    // 计划还要求模式一致、边指纹一致：节点顺序相同的两张图，边可以完全不同。
    private static void RequireSameShape(
        IReadOnlyList<(INodeComponent Node, string Key)> nodes,
        ExecutionCheckpoint checkpoint,
        GraphPlan plan)
    {
        if (checkpoint.FormatVersion > ExecutionCheckpoint.CurrentFormatVersion)
            throw new InvalidOperationException(
                $"The checkpoint format {checkpoint.FormatVersion} is newer than this build understands " +
                $"({ExecutionCheckpoint.CurrentFormatVersion}); resuming would drive it with the wrong schema.");

        var checkpointMode = checkpoint.FormatVersion >= 2 ? (GraphMode)checkpoint.Mode : plan.Mode;
        if (checkpointMode != plan.Mode)
            throw new InvalidOperationException(
                $"The checkpoint was written for the {checkpointMode} mode and this graph is {plan.Mode}; " +
                "resuming would drive it under the wrong execution semantics.");

        var limit = Math.Min(nodes.Count, checkpoint.Shape.Count);
        for (var i = 0; i < limit; i++)
        {
            if (string.Equals(nodes[i].Key, checkpoint.Shape[i], StringComparison.Ordinal)) continue;
            throw new InvalidOperationException(
                $"The checkpoint does not belong to this graph: node {i} is '{nodes[i].Key}' here and '{checkpoint.Shape[i]}' in the checkpoint. " +
                "Resuming would drive the wrong nodes with someone else's outputs.");
        }

        if (nodes.Count != checkpoint.Shape.Count)
            throw new InvalidOperationException(
                $"The checkpoint does not belong to this graph: it covers {checkpoint.Shape.Count} nodes and this graph has {nodes.Count}. " +
                "Resuming would drive the wrong nodes with someone else's outputs.");

        var expected = plan.Edges.Select(edge => edge.Key).ToList();
        if (expected.Count != checkpoint.EdgeShape.Count)
            throw new InvalidOperationException(
                $"The checkpoint covers {checkpoint.EdgeShape.Count} edges and this graph has {expected.Count}; " +
                "the same node order with different edges is a different plan.");

        for (var i = 0; i < expected.Count; i++)
        {
            if (string.Equals(expected[i], checkpoint.EdgeShape[i], StringComparison.Ordinal)) continue;
            throw new InvalidOperationException(
                $"The checkpoint does not belong to this graph: edge {i} is '{expected[i]}' here and " +
                $"'{checkpoint.EdgeShape[i]}' in the checkpoint.");
        }
    }

    // 每成功驱动一个节点就把位置写下来（配了 store 才做）。写不下来不改变运行：一行日志，照常往下走。
    internal static Task SaveCheckpointAsync(
        IRuntimeServices? capabilities, IRuntimeState? state, IRuntimeContext context,
        CancellationToken ct, bool force = false, bool ignoreDedupe = false)
    {
        if (capabilities?.CheckpointStore is not { } store) return Task.CompletedTask;
        if (state is null) return Task.CompletedTask;

        // 正在取消的运行不写新恢复点：停在扇出中间的快照会把半组产物当成完成状态。
        // 补偿后的强制快照用 CancellationToken.None，不受这条影响。
        if (ct.IsCancellationRequested) return Task.CompletedTask;

        var completed = state.CompletedCount;
        var version = state.CompletedVersion;
        // 同一份快照只写一次；用登记版本而不是数量：重定向重驱同一节点时数量不变、产物却变了。
        // ignoreDedupe 只给补偿后的强制快照用。
        if (!ignoreDedupe && version == state.LastCheckpointVersion) return Task.CompletedTask;
        if (!ignoreDedupe && !force && state.CheckpointInterval > 1 && completed % state.CheckpointInterval != 0)
            return Task.CompletedTask;

        return ThreadPoolScheduler.Current is { } scheduler
            ? scheduler.DispatchIfNotOnCaptured(() => SaveCheckpointCoreAsync(state, context, store, version, ct))
            : SaveCheckpointCoreAsync(state, context, store, version, ct);
    }

    private static async Task SaveCheckpointCoreAsync(
        IRuntimeState state, IRuntimeContext context, IExecutionCheckpointStore store,
        int version, CancellationToken ct)
    {
        try
        {
            await store.SaveAsync(state.Snapshot(), ct);
            state.LastCheckpointVersion = version;
        }
        catch (Exception ex)
        {
            context.Log($"[Checkpoint] the run's place was not saved: {ex.Message}");
        }
    }

    // 一次运行的有效并发：运行选项与会话上限同时存在时取较小者；都没有则不限（批次）或按处理器数（线程池）。
    internal static int? EffectiveParallelism(WorkflowRunOptions? options, IRuntimeServices? services)
    {
        var runCap = options?.MaxParallelBranches;
        var sessionCap = services?.MaxParallelBranches;
        int? cap = runCap is { } run && sessionCap is { } session
            ? Math.Min(run, session)
            : runCap ?? sessionCap;
        return cap is > 0 ? cap : null;
    }

    // 线程池并发上限：有效并发，缺失时回落到处理器数。
    private static int EffectiveMaxParallelism(WorkflowRunOptions? options, IRuntimeContext context)
        => EffectiveParallelism(options, context as IRuntimeServices) ?? Environment.ProcessorCount;

    // 距某个 Stopwatch.GetTimestamp 读数过了多久，供观察事件用。
    private static TimeSpan ElapsedSince(long timestamp)
        => TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - timestamp) / (double)Stopwatch.Frequency);
}
