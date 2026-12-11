using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The stock <see cref="INodeDriver"/>: the per-node behavior the structured runtime has always used.
/// </summary>
/// <remarks>
/// One drive covers the execution gate, the target check, compile order, the log line, the idempotency key, join
/// input injection, signal-first receive with helper fallback, node timeout, retry, failure reporting, output
/// registration, the node lifecycle observations and the per-node checkpoint save. It keeps no run state of its own;
/// every input comes from the <see cref="IRuntimeContext"/> and the explicit arguments, so a graph executor can
/// reuse it for one node at a time. The idempotency key is <c>RunId:Order</c> for a PNFJ drive; a plan drive appends
/// the loop iteration and redirect pass epoch (<c>RunId:Order:Iteration:PassEpoch</c>), both read from the first
/// <see cref="NodeInput.Arrivals"/> entry, so the <see cref="INodeDriver"/> signature stays unchanged.
/// </remarks>
public sealed class DefaultNodeDriver : INodeDriver
{
    /// <summary>The shared instance; the driver is stateless.</summary>
    public static DefaultNodeDriver Instance { get; } = new();

    private DefaultNodeDriver()
    {
    }

    /// <inheritdoc />
    public Task<NodeDriveResult> DriveAsync(
        INodeComponent node,
        INodeComponent? entry,
        IRuntimeContext context,
        NodePlan? plan,
        CancellationToken ct)
        => DriveCoreAsync(node, context, (context as IRuntimeState)?.CompileBindings, plan, ct);

    // 结构化引擎把已经解析好的绑定表直接交进来：宿主自带 IRuntimeContext、两个可选接口都没实现时，
    // 编译序也要与从前一样取得到（公开入口只能从 IRuntimeState 取）。
    internal async Task<NodeDriveResult> DriveCoreAsync(
        INodeComponent node,
        IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo>? bindings,
        NodePlan? plan,
        CancellationToken ct)
    {
        if (node is null || context is null) return default;
        var capabilities = context as IRuntimeServices;
        var state = context as IRuntimeState;
        var timeoutCapabilities = context as IRuntimeServices;

        // 暂停点：每个节点驱动前问一次，节点体内绝不打断（与工具层「半个变更不允许中途丢弃」同一条规矩）。
        // 只在门真的关上时才写 Status —— 开着的门不该让会话每过一个节点闪一次 "Paused"。
        if (capabilities?.ExecutionGate is { } gate)
        {
            var wait = gate.WaitAsync(ct);
            if (wait.IsCompleted)
            {
                await wait;   // 门开着：不产生 await 让位，也不动 Status
            }
            else
            {
                context.Status = "Paused";
                try { await wait; }
                finally { context.Status = "Running"; }
            }
        }

        if (context.Target is { } target && ReferenceEquals(node, target))
        {
            context.TargetReached = true;
            RuntimeEngine.ObserveComponent(context, PipelineObservationKind.NodeTargetReached, node);
        }

        // PNFJ 走绑定表；通用模式由计划给出编译序与汇合输入（设计 §2.5：plan 只用于合成 InputNodes）。
        NodeCompileInfo? info = null;
        if (plan is not null)
        {
            info = NodeCompileInfo.Create(
                plan.Order, inputNodes: plan.InputNodes.Count > 1 ? plan.InputNodes : null);
        }
        else if (bindings is not null && bindings.TryGetValue(node, out var compileInfo))
        {
            info = compileInfo;
        }

        // Execution status code = compile-time fixed number (stop nodes with Order = -1 are not driven, but keep the status code).
        if (info is not null)
            context.CurrentOrder = info.Order;
        if (capabilities is null || capabilities.LogsEnabled)
            context.Log(node.GetType().Name);

        // 记下这次驱动的是哪个节点：节点经 context.ErrorAsync/WarnAsync 报错时要带进结构化记录。
        // 扇出里必须写在门面上 —— 写在会话上会被交错的分支互相覆盖。
        // 幂等键：PNFJ 仍是 RunId:Order；计划驱动把循环迭代与重定向趟也带进来，重驱同一逻辑节点才能区分
        // 「同一轮重试」与「新一轮 / 新一趟」。坐标从 NodeInput 的到达里取，接口签名不变。
        var order = info is null ? -1 : info.Order;
        string idempotencyKey;
        if (plan is null)
        {
            idempotencyKey = $"{context.RunId ?? string.Empty}:{order}";
        }
        else
        {
            var iteration = 0;
            var passEpoch = context.Attempt;
            if (context.Input.Count > 0)
            {
                var arrival = context.Input.Arrivals[0];
                iteration = arrival.Iteration;
                passEpoch = arrival.Token?.PassEpoch ?? context.Attempt;
            }

            idempotencyKey = $"{context.RunId ?? string.Empty}:{order}:{iteration}:{passEpoch}";
        }

        if (state is not null) state.CurrentNode = node;
        if (state is not null) state.CurrentIdempotencyKey = idempotencyKey;

        // 节点输入由引擎按每次驱动备好；Input 不可变，重试直接重驱同一个输入，不必另存副本。
        var failures = 0;
        while (true)
        {
            var startedAt = Stopwatch.GetTimestamp();
            await RuntimeEngine.ObserveAsync(capabilities, state, context, ExecutionObservationKind.NodeStarted, node, null, TimeSpan.Zero, ct);

            try
            {
                // Join injection: when compile-time registered inputs are plural (Count > 1), the single-input view
                // is replaced with a join input whose arrivals are the registered upstream outputs; the declared
                // count keeps the shape stable even when only one source delivered.
                if (info?.InputNodes is { Count: > 1 } inputs)
                {
                    var grouped = context.CollectGroupedInputs(inputs);
                    var arrivals = new List<InputArrival>(inputs.Count);
                    foreach (var source in inputs)
                        if (grouped.TryGetValue(source, out var value))
                            arrivals.Add(new InputArrival(source: source, edgeId: -1, value: value));

                    RuntimeEngine.SetInput(context, NodeInput.Many(arrivals, declaredCount: inputs.Count));
                    RuntimeEngine.ObserveComponent(context, PipelineObservationKind.NodeInputAggregated, node, inputs);
                }

                var nodeTimeout = timeoutCapabilities?.NodeTimeoutPolicy?.TimeoutFor(node, context)
                                  ?? timeoutCapabilities?.NodeTimeout;
                // 只有节点体交给线程池；超时包装、结果登记、观察、重试与检查点仍在本上下文上。
                var scheduler = ThreadPoolScheduler.Current;
                var result = nodeTimeout is { } bound
                    ? await ReceiveWithTimeoutAsync(node, context, bound, ct, scheduler)
                    : await ReceiveBodyAsync(node, context, scheduler, ct);

                // 报了错 ⇒ 这次驱动视为返回 null（日志已经忠实记下）；只是警告 ⇒ 值照常传下去，提醒不该吃掉结果。
                if (state?.ReportedLevel == ExecutionReportLevel.Error) result = null;

                // 本节点的检查点在下一次引擎写 Result 之前保存：先把本次结果写进会话载荷，
                // 否则快照里的 Data 会落后一个节点（引擎随后会再写同一个值）。
                RuntimeEngine.SetResult(context, result);
                context.RegisterOutput(node, result);   // register the output after driving, for downstream join points to aggregate
                await RuntimeEngine.ObserveAsync(capabilities, state, context, ExecutionObservationKind.NodeSucceeded, node, null, ElapsedSince(startedAt), ct);
                // 扇出内部的分支不逐节点保存：检查点在组边界保存一次，避免把半组产物写成恢复点。
                // 通用执行器同样接管保存：它的批次/迭代边界才是边缓冲与激活表一致的地方。
                if (context is not IBranchExecutionScope &&
                    (context as RuntimeContext)?.SuppressNodeCheckpoint != true)
                    await RuntimeEngine.SaveCheckpointAsync(capabilities, state, context, ct);
                return new NodeDriveResult(result, state?.ReportedLevel, false, null);
            }
            catch (OperationCanceledException)
            {
                RuntimeEngine.ObserveComponent(context, PipelineObservationKind.NodeCancelled, node);
                throw;   // 取消从不重试
            }
            catch (Exception ex)
            {
                failures++;
                var elapsed = ElapsedSince(startedAt);
                await RuntimeEngine.ObserveAsync(capabilities, state, context, ExecutionObservationKind.NodeFailed, node, ex.Message, elapsed, ct);

                var delay = await NextRetryAsync(capabilities, context, node, ex, failures, elapsed, ct);
                if (delay is { } wait)
                {
                    // 重试不是新一轮：Attempt 数的是「过图的趟数」，同时是产物表的戳，重试时动它会让汇合聚合跟着变。
                    context.Log($"[Retry {failures}] {node.GetType().Name}: {ex.Message}");
                    await RuntimeEngine.ObserveAsync(capabilities, state, context, ExecutionObservationKind.NodeRetried, node, failures.ToString(), TimeSpan.Zero, ct);
                    await Task.Delay(wait, ct);
                    continue;
                }

                await RuntimeEngine.ReportErrorAsync(capabilities, state, context, bindings, ExecutionFailurePhase.Node, node, ex.Message, ex, ct);
                context.RegisterOutput(node, null);   // 同上：抛异常的这次驱动同样记为「返回 null」
                // 失败驱动的返回值为 null，引擎据此把链式载荷置空。
                // 结构化引擎把失败当异常接住再走重定向；通用执行器直接读结果。两者都不必再抛（取消除外）。
                return new NodeDriveResult(null, ExecutionReportLevel.Error, ex is TimeoutException, ex);
            }
        }
    }

    // 信号优先：组件处理后由端口返回；否则端口经框架适配器把同一次驱动交给 helper 的 ReceiveAsync。
    private static async Task<object?> ReceiveAsyncViaEngineAsync(
        INodeComponent node, IRuntimeContext context, CancellationToken ct)
    {
        var signal = new ReceiveSignal(context);
        var response = await NodeFreeModeDispatch
            .ReceiveAsync(
                node, signal, RuntimeEngine.RuntimeSignalContext(signal, node, context),
                RuntimeEngine.SignalPortOf(context), ct)
            .ConfigureAwait(false);

        if (response.Handled) return response.Value;

        // 协议违约：处理者声称处理了 Receive 却给出不可用的值。终态，不再回退。
        if (response.Diagnostic is not null)
            throw new InvalidOperationException(response.Diagnostic.Message);

        return null;
    }

    // 节点体：Inline 直接调用；ThreadPool 运行时经调度器在池上执行，等待返回的调用者仍留在宿主上下文。
    private static Task<object?> ReceiveBodyAsync(
        INodeComponent node, IRuntimeContext context, ThreadPoolScheduler? scheduler, CancellationToken ct)
        => scheduler is null
            ? ReceiveAsyncViaEngineAsync(node, context, ct)
            : scheduler.RunAsync(token => ReceiveAsyncViaEngineAsync(node, context, token), ct);

    // 节点级超时：把 ReceiveAsync 与定时器赛跑。节点不配合取消时也不在这里等它 —— 任务被放弃并观察其异常。
    private static async Task<object?> ReceiveWithTimeoutAsync(
        INodeComponent node, IRuntimeContext context, TimeSpan timeout, CancellationToken ct,
        ThreadPoolScheduler? scheduler)
    {
        if (timeout < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "A node timeout cannot be negative.");

        using var nodeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var receive = scheduler is null
            ? ReceiveAsyncViaEngineAsync(node, context, nodeCts.Token)
            : scheduler.RunAsync(token => ReceiveAsyncViaEngineAsync(node, context, token), nodeCts.Token);
        var delay = Task.Delay(timeout, ct);
        var completed = await Task.WhenAny(receive, delay).ConfigureAwait(false);

        if (ReferenceEquals(completed, receive))
            return await receive.ConfigureAwait(false);

        if (ct.IsCancellationRequested)
            throw new OperationCanceledException(ct);

        nodeCts.Cancel();
        _ = receive.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        RuntimeEngine.ObserveComponent(context, PipelineObservationKind.NodeTimedOut, node, timeout);
        throw new TimeoutException($"Node '{node.GetType().Name}' exceeded its timeout of {timeout}.");
    }

    // 问一次重试策略：失败的那次还能不能再来一次。返回等待时长 = 再来，null = 交回引擎原有路径。
    // 只有抛出的异常会被问，而且节点自己请求过重定向时不问 —— Error()/Warn() 是节点选择的控制流，不是待重试的失败。
    // 策略自己抛异常当作「不再试」：宿主的 bug 不该顶替节点本来的失败。
    private static async Task<TimeSpan?> NextRetryAsync(
        IRuntimeServices? capabilities, IRuntimeContext context, INodeComponent node, Exception error, int failures,
        TimeSpan elapsed, CancellationToken ct)
    {
        if (context.RedirectRequested) return null;
        if (capabilities?.RetryPolicy is not { } policy) return null;

        try
        {
            return await policy.NextRetryAsync(new NodeFailure(node, error, failures, elapsed), ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            context.Log($"[Retry] {node.GetType().Name} was not retried: the policy failed to decide ({ex.Message}).");
            return null;
        }
    }

    // 距某个 Stopwatch.GetTimestamp 读数过了多久，供观察事件用。
    private static TimeSpan ElapsedSince(long timestamp)
        => TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - timestamp) / (double)Stopwatch.Frequency);
}
