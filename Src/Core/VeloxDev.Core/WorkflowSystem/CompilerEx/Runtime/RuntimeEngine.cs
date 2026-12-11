using System.Diagnostics;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// Runtime engine: drives node execution along a compiled graph (<see cref="CompiledGraph"/>).
/// It does not rely on nodes broadcasting on their own — the engine "takes the data and drives the next node":
///  - ChainSegment: drives nodes one by one along a linear segment;
///  - BranchSegment: drives the router itself, then selects a branch via the <c>RuntimeResolveRouteKey</c> signal and drives the chosen subgraph;
///  - ParallelSegment: fan-out group, executes each branch in order (sequential order carries the "wait for all upstream" merge semantics).
/// When a node calls <see cref="IRunLog.Error"/>/<see cref="IRunLog.Warn"/> or throws inside ReceiveAsync,
/// it is treated as a redirect request: if the node answers <c>ResolveRedirect</c>, it returns an upstream
/// node, the engine maps that to its compile order, ends the pass there and re-runs the whole graph from it, skipping
/// nodes before the target; when the target is a Router it only re-routes without recomputing.
/// <para>
/// <b>Two levels, two outcomes.</b> <see cref="IRunLog.Warn"/> is a note: the line is written and the run
/// carries on with whatever the node returned. <see cref="IRunLog.Error"/>, and an exception a node did not
/// catch, are a stop: the line is written, that drive counts as having produced a null, and — unless the node
/// answers <c>ResolveRedirect</c>, which then gets to place the run instead — the whole flow ends with
/// status -1. A router or a redirect contract that throws ends it too, for the same reason: there is no answer left
/// to give.
/// </para>
/// The session is always the parameter <see cref="INodeHelper.ReceiveAsync"/> receives;
/// Compile identity comes
/// from the graph's binding table (<see cref="CompiledGraph.TryGetCompileInfo"/>), never from the node, so a node
/// that implements neither interface still takes part in joins and redirects.
/// <para>
/// Optional capabilities and engine state are read from optional interfaces on the session —
/// <see cref="IRuntimeServices"/> and <see cref="IRuntimeState"/> — so a host-side
/// <see cref="IRuntimeContext"/> implementation gets the same gate, observer, retry, error sink, compensation,
/// checkpointing, idempotency key and outcome as the built-in <see cref="RuntimeContext"/>. A context that
/// implements neither still runs the linear contract and simply has no optional behaviour. The branch facade
/// forwards both interfaces, so they also work inside a fan-out.
/// </para>
/// </summary>
public sealed class RuntimeEngine
{
    /// <summary>
    /// Drives the graph to its end: every entry is walked, a pass that requests a redirect ends at that node, the
    /// next pass skips the nodes before its target, and how it ended is written to
    /// <see cref="IRunProgress.Outcome"/> when the session exposes it.
    /// </summary>
    /// <param name="graph">The compiled graph to drive.</param>
    /// <param name="context">The session to drive it with.</param>
    /// <param name="ct">The host's token: cancelling stops the run at the next node boundary.</param>
    /// <param name="resumeFrom">
    /// A checkpoint to carry on from, usually the one its <see cref="IRuntimeServices.CheckpointStore"/> holds. The
    /// nodes it records as done are not driven again, and its <see cref="ExecutionCheckpoint.Shape"/> has to match
    /// this graph.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="resumeFrom"/> was taken over a different graph. Refused before the session is touched, since
    /// the alternative is driving the wrong nodes with someone else's outputs.
    /// </exception>
    public async Task RunAsync(CompiledGraph graph, IRuntimeContext context, CancellationToken ct, ExecutionCheckpoint? resumeFrom = null)
    {
        if (graph is null || context is null) return;
        const int MaxRedirects = 50;
        var capabilities = context as IRuntimeServices;
        var state = context as IRuntimeState;
        var timeoutCapabilities = context as IRuntimeServices;
        using var timeoutCts = new CancellationTokenSource();
        if (timeoutCapabilities?.RunTimeout is { } runTimeout)
        {
            if (runTimeout < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(timeoutCapabilities), runTimeout, "RunTimeout cannot be negative.");
            timeoutCts.CancelAfter(runTimeout);
        }

        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        var runToken = runCts.Token;
        var timedOut = false;
        var startedAt = Stopwatch.GetTimestamp();

        // 编译身份是图的属性，不是节点的属性。整趟运行只取这一份，随调用链往下传；具体类会话也存一份，
        // 供节点自己调 ErrorAsync/WarnAsync 时取 Order，以及汇合聚合判定「目标前保留前缀」。
        var bindings = graph.CompileBindings;
        if (state is not null) state.CompileBindings = bindings;

        // 形状先校验、后动会话：不符就抛，会话一个字段都不碰（Status 还停在 "Idle"，不是谎称在跑）。
        // 没有检查点 store、也不是恢复时，形状没有读者；10 万节点上省掉整棵图的键表构建。
        IReadOnlyList<(INodeComponent Node, string Key)>? nodes = null;
        if (resumeFrom is not null || capabilities?.CheckpointStore is not null)
            nodes = ExecutionCheckpoint.NodesOf(graph);
        if (resumeFrom is not null) RequireSameShape(nodes!, resumeFrom, graph);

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

        context.IsRunning = true;
        context.Status = "Running";
        // Each RunAsync clears the output registry once; redirect re-runs do not clear it, stale
        // outputs are filtered by pass stamp (CollectGroupedInputs = this pass's outputs ∪ the
        // contract-preserved prefix before the redirect target).
        context.ResetOutputs();
        context.TargetReached = false;

        // 恢复放在清空之后：ResetOutputs 会把产物表清掉，检查点要在这之后再铺回去。
        if (state is not null)
        {
            state.CheckpointNodes = nodes;
            if (nodes is not null) state.BuildCheckpointIndex(nodes);
        }

        var done = resumeFrom is null ? null : Restore(context, nodes!, resumeFrom);

        // 重定向重跑从这一轮最初进图时的载荷起步：目标若是图的首节点，它没有可跳过的前缀，唯一的输入
        // 就是这份 seed。其余情况下，每跳过一个前缀节点都会用它的产物覆盖链式载荷（RunExecuteAsync）。
        // 恢复时以检查点里的结果作为新的起点。
        var passSeed = resumeFrom is null ? SeedOf(context) : resumeFrom.Data;

        int? redirectTarget = null;
        var redirects = 0;
        // 计划段自己拥有节点级台账；即使是取消（ExecuteAsync 抛出）也要在开始前认定，否则外层会再补一遍。
        var planOwnsNodeCompensation = graph.Entries.Any(entry => entry is PlanSegment);
        try
        {
            // A redirect is uniformly implemented as "re-run the whole graph with the target Order":
            // nodes before the target are skipped (possibly cross-chain).
            while (true)
            {
                // 恢复的那一轮**原样沿用**检查点里的 Attempt，不是加一：产物表按它盖戳，铺回去的产物就是「这一轮」的，
                // 加一等于把它们降级成陈旧产物 —— 汇合点立刻读不到它们。此后的重定向照旧一轮加一。
                context.Attempt = resumeFrom is null ? redirects + 1 : resumeFrom.Attempt + redirects;   // graph re-run count (increments per redirect)
                if (redirects == 0)
                    await ObserveAsync(capabilities, state, context, ExecutionObservationKind.RunStarted, null, null, TimeSpan.Zero, runToken);
                context.PendingRedirectTarget = null;
                SetResult(context, passSeed);
                context.ActiveRedirectTarget = redirectTarget;   // null on the first pass; output collection uses it to tell contract-preserved prefix from stale branches
                // 已经做完的节点只在恢复的那一轮跳过；重定向要的就是重新驱动，从那一轮起交回按 Order 的旧规则。
                var (terminated, _, planCompensated) = await RunGraphAsync(graph, context, bindings, runToken, redirectTarget, redirects == 0 ? done : null, passSeed, redirects == 0 ? resumeFrom : null);
                planOwnsNodeCompensation |= planCompensated;
                if (!terminated && context.PendingRedirectTarget is { } next)
                {
                    redirects++;
                    if (redirects > MaxRedirects)
                    {
                        // 先结束再抛：这条路上 Status 原本停在 "Running"，异常一路穿出去时会话还在说「在跑」。
                        context.CurrentOrder = -1;
                        context.EndedWithError = true;
                        context.Status = "Stopped";
                        await ReportErrorAsync(capabilities, state, context, bindings, ExecutionFailurePhase.Run, null,
                            $"Redirected more than {MaxRedirects} times. Aborting.", null, runToken);
                        throw new InvalidOperationException($"Redirected more than {MaxRedirects} times. Aborting.");
                    }
                    context.Log($"Redirecting to compile state #{next} (skipping prior nodes, re-executing).");
                    redirectTarget = next;
                    continue;
                }
                break;
            }
            context.Status = context.EndedWithError ? "Stopped" : "Completed";
        }
        catch (OperationCanceledException ex)
        {
            context.Status = "Stopped";
            timedOut = timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested;
            if (timedOut)
            {
                var limit = timeoutCapabilities!.RunTimeout!.Value;
                await ReportErrorAsync(capabilities, state, context, bindings, ExecutionFailurePhase.Run, null,
                    $"The run exceeded its timeout of {limit}.",
                    new TimeoutException($"The run exceeded its timeout of {limit}."), CancellationToken.None);
            }
            else
            {
                // 只报给 sink，不写日志：宿主自己停的运行不是失败，加一行 [Error] 会让以后读 Logs 的人以为出过错。
                await NotifyErrorAsync(capabilities, state, context, bindings, ExecutionFailurePhase.Run, null, "The run was cancelled.", ex, CancellationToken.None);
            }
        }
        finally
        {
            context.IsRunning = false;
            var outcome = timedOut ? RunOutcome.TimedOut : OutcomeOf(context);
            context.Outcome = outcome;
            // 只在一轮完整结束时补最后一份。取消/失败可能停在扇出中间，此时保存会把半组产物写成恢复点；
            // 线性节点由周期保存覆盖，恢复重驱未保存的尾部即可（至少一次）。
            if (outcome == RunOutcome.Completed && capabilities?.CheckpointStore is not null)
                await SaveCheckpointAsync(capabilities, state, context, CancellationToken.None, force: true);
            await CompensateAsync(capabilities, state, context, bindings, outcome, planOwnsNodeCompensation);
            // 放在最后：宿主在 RunEnded 里收尾时，补偿已经走完。不传运行令牌 —— 取消之后它已取消，观察者会拒掉这条唯一能收束的观察。
            await ObserveAsync(capabilities, state, context, ExecutionObservationKind.RunEnded, null, null, ElapsedSince(startedAt), CancellationToken.None);
        }
    }

    /// <summary>
    /// Drives every entry of a graph. Returns whether the run ends here (terminal branch or error termination) and
    /// the chain value left for the next entry.
    /// </summary>
    private async Task<(bool Terminated, object? Current, bool PlanCompensated)> RunGraphAsync(
        CompiledGraph? graph, IRuntimeContext? context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings,
        CancellationToken ct, int? redirectTarget, HashSet<INodeComponent>? done,
        object? current, ExecutionCheckpoint? resumeFrom = null)
    {
        if (graph is null || context is null) return (false, current, false);
        var planCompensated = false;
        foreach (var entry in graph.Entries)
        {
            ct.ThrowIfCancellationRequested();
            context.CurrentEntry = entry;
            bool terminated;
            switch (entry)
            {
                case ChainSegment exec:
                    (terminated, current) = await RunExecuteAsync(exec, context, bindings, ct, redirectTarget, done, current);
                    break;
                case BranchSegment branch:
                    var branchResult = await RunBranchAsync(branch, context, bindings, ct, redirectTarget, done, current);
                    terminated = branchResult.Terminated;
                    current = branchResult.Current;
                    planCompensated |= branchResult.PlanCompensated;
                    break;
                case ParallelSegment parallel:
                    var parallelResult = await RunParallelAsync(parallel, context, bindings, ct, redirectTarget, done, current);
                    terminated = parallelResult.Terminated;
                    current = parallelResult.Current;
                    planCompensated |= parallelResult.PlanCompensated;
                    break;
                case PlanSegment plan:
                    // 通用执行器接管整份计划（含重定向与检查点）；它不设置 PendingRedirectTarget，
                    // 因此外层重定向循环只驱动这一趟。计划自己把当前载荷写进会话的 Result。
                    if (plan.Plan is not { } graphPlan)
                        throw new NotSupportedException("PlanSegment has no plan.");
                    // 计划从进入这一段的链式载荷起步（与旧的「把当前载荷写进会话」等价）。
                    SetSeed(context, current);
                    (terminated, planCompensated) = await RunPlanAsync(graphPlan, context, ct, resumeFrom);
                    current = ResultOf(context);
                    break;
                default:
                    // 未知段以前会被静默忽略，检查点形状也因此少算节点；改成显式失败。
                    throw new NotSupportedException(
                        $"Unsupported compiled segment '{entry.GetType().Name}'.");
            }
            if (terminated) return (true, current, planCompensated);

            // 本趟已经请求回退：后面的 entry 属于下一趟从 target 起的重算，这一趟不再继续驱动。
            if (context.PendingRedirectTarget is not null) return (false, current, planCompensated);
        }
        return (false, current, planCompensated);
    }

    /// <summary>
    /// Drives a linear chain. On a later pass, nodes with Order &lt; the redirect target are skipped;
    /// a node error (Error/Warn/exception) is treated as a redirect request:
    /// with a node answering <c>ResolveRedirect</c>, it returns an upstream node, which the engine maps to its compile
    /// order and sets on <see cref="IRedirectState.PendingRedirectTarget"/> so RunAsync re-runs the whole graph
    /// from there; without it the flow ends with status -1. Returns true when the flow ends early.
    /// </summary>
    private async Task<(bool Terminated, object? Current)> RunExecuteAsync(
        ChainSegment exec, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings,
        CancellationToken ct, int? redirectTarget, HashSet<INodeComponent>? done, object? current)
    {
        var capabilities = context as IRuntimeServices;
        var state = context as IRuntimeState;
        for (int i = 0; i < exec.Nodes.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var node = exec.Nodes[i];
            if (node is null) continue;
            var order = NodeOrder(bindings, node);

            // Cross-chain redirect skip semantics: nodes before the target are not driven.
            if (redirectTarget is int t && order < t)
            {
                // 跳过不等于没发生：目标读的是链式载荷，不是产物表。把被跳节点的产物按顺序补回链式载荷，
                // 目标才拿到与上一趟相同的输入；不补时它拿到的是上一趟结尾留下的 null。
                if (state is not null && state.TryGetRegisteredOutput(node, out var preserved))
                {
                    current = preserved;
                    SetResult(context, current);
                }
                ObserveComponent(context, PipelineObservationKind.NodeSkipped, node, message: "redirect prefix");
                continue;
            }

            // 恢复：检查点里已经做完的节点不再驱动 —— 它的效果已经在那儿了，重跑只会把副作用做第二遍。
            // 注意这里按「节点」而不是按 Order：扇出里几个分支的 Order 是交错的，一个阈值会连带跳过没跑过的兄弟。
            if (done?.Contains(node) == true)
            {
                ObserveComponent(context, PipelineObservationKind.NodeSkipped, node, message: "checkpoint");
                continue;
            }

            context.NodeIndex = i;
            context.RedirectRequested = false;   // 一并清掉 ReportedLevel（派生属性）
            // 链式输入：单到达。汇合节点会由驱动用声明的输入集合换成 Many，这里只准备单输入视图。
            SetInput(context, NodeInput.Single(new InputArrival(value: current)));
            ExecutionReportLevel? reported;
            object? drivenValue = current;
            try
            {
                var drive = await DriveAsync(node, context, bindings, ct);
                drivenValue = drive.Value;
                reported = drive.Error is null ? drive.ReportedLevel : ExecutionReportLevel.Error;
            }
            catch (OperationCanceledException)
            {
                throw;   // cancellation is not a report
            }
            catch (Exception)
            {
                // 驱动入口外的异常（例如暂停门自己抛出）同样按 Error 档处理；载荷保持不变。
                reported = ExecutionReportLevel.Error;
            }

            current = drivenValue;
            SetResult(context, current);

            // 只是提醒：值照常传下去，运行继续，连 ResolveRedirect 都不问 —— 没出问题就没有要改的路线。
            if (reported is null or ExecutionReportLevel.Warning) continue;

            // 先问信号；Handled 即节点给出答案（包括 null = 不重定向）。
            // 信号没有处理时才问宿主策略。
            INodeComponent? target = null;
            var signalHandled = false;

            try
            {
                var redirectSignal = new ResolveRedirectSignal(context);
                var redirectResponse = await NodeFreeModeDispatch
                    .ResolveRedirectAsync(
                        node, redirectSignal, RuntimeSignalContext(redirectSignal, node, context),
                        SignalPortOf(context), ct)
                    .ConfigureAwait(false);

                signalHandled = redirectResponse.Handled;
                target = signalHandled ? redirectResponse.Value : null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                context.CurrentOrder = -1;
                context.EndedWithError = true;
                await ReportErrorAsync(capabilities, state, context, bindings, ExecutionFailurePhase.Redirect, node, ex.Message, ex, ct);
                return (true, current);
            }

            if (!signalHandled)
            {
                if (capabilities?.HostRedirect is { } hostPolicy)
                {
                    INodeComponent? hostTarget;
                    try
                    {
                        hostTarget = hostPolicy(context, node);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // A host hook is no more allowed to throw than a node resolver: there is no answer left.
                        context.CurrentOrder = -1;
                        context.EndedWithError = true;
                        await ReportErrorAsync(capabilities, state, context, bindings, ExecutionFailurePhase.Redirect, node, ex.Message, ex, ct);
                        return (true, current);
                    }

                    if (hostTarget is not null)
                    {
                        var hostOrder = NodeOrder(bindings, hostTarget);
                        if (hostOrder >= 0 && hostOrder < order && IsUpstreamOf(node, hostTarget))
                        {
                            context.PendingRedirectTarget = hostOrder;
                            break;
                        }

                        // A host answer that cannot be a fallback is a host bug, not a declined request: end the
                        // flow instead of carrying on and silently dropping the error that raised the question.
                        context.Log($"Host redirect target '{hostTarget.GetType().Name}' (Order {hostOrder}) is not an upstream compiled node; the flow ends.");
                    }
                }

                // 没有策略、策略说不管、或给了一个非法目标 ⇒ 整轮就此结束，与从前一样。
                context.CurrentOrder = -1;
                context.EndedWithError = true;
                await ReportErrorAsync(capabilities, state, context, bindings, ExecutionFailurePhase.Node, node,
                    "Node reported an error but did not answer ResolveRedirect; the flow ends (status -1).", null, ct);
                return (true, current);
            }

            // 契约说「我也没办法」：不是错误，值照常往下走。
            if (target is null) continue;

            var targetOrder = NodeOrder(bindings, target);
            // 只接受本次编译图里的上游节点。上游关系用图查询判定，而不是比较 Order：兄弟分支或无关链的
            // Order 可能更小，但回到它们不是「回退」，是跳到另一条路上重算。
            if (targetOrder < 0 || targetOrder >= order || !IsUpstreamOf(node, target))
            {
                context.Log($"Redirect target '{target.GetType().Name}' (Order {targetOrder}) is not an upstream compiled node; ignored.");
                ObserveComponent(context, PipelineObservationKind.RedirectRejected, node, target);
                continue;
            }

            context.PendingRedirectTarget = targetOrder;
            ObserveComponent(context, PipelineObservationKind.RedirectAccepted, node, target);
            // 已经决定回到 target 重跑：本趟后面的节点不再驱动。它们会在下一趟从 target 起重算；
            // 继续驱动只会先做一遍副作用 —— demo 里正是它让没被选中的报告节点也跑成 Completed。
            break;
        }
        return (false, current);
    }

    /// <summary>
    /// Drives a branch. A redirect that points at or before the router leaves the router alone — the router is a
    /// node before the target, and nodes before the target are the preserved prefix — while a redirect aimed
    /// <b>inside</b> the branch still enters it, so the nodes at and after the target are driven again.
    /// </summary>
    private async Task<(bool Terminated, object? Current, bool PlanCompensated)> RunBranchAsync(
        BranchSegment branch, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings,
        CancellationToken ct, int? redirectTarget, HashSet<INodeComponent>? done, object? current)
    {
        if (branch.Router is null) return (false, current, false);
        var capabilities = context as IRuntimeServices;
        var state = context as IRuntimeState;
        var routerOrder = NodeOrder(bindings, branch.Router);

        // 目标在路由器之后（含落在这条分支内部）⇒ 路由器属于目标之前的前缀，不驱动它。**但分支要进**：
        // 这里原先写的是「routerOrder < 目标 ⇒ 整条分支跳过」，方向反了 —— 目标落在分支内部时整条被吃掉，
        // 日志里有 `Redirecting to #3`，第二趟却一个节点都没驱动（2026-09-27 实测，做 demo 那张图时撞上）。
        // 目标正好是路由器时也走这一支：**只重选路、不重算**（路由器自己的 ReceiveAsync 不驱动）。
        if (redirectTarget is not int target || target < routerOrder)
        {
            SetInput(context, NodeInput.Single(new InputArrival(value: current)));
            var drive = await DriveAsync(branch.Router, context, bindings, ct);
            // 路由器驱动失败在原实现里会穿出 RunBranchAsync；保持原样，通用执行器才改用返回结果。
            if (drive.Error is { } routerFailure)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(routerFailure).Throw();
            current = drive.Value;
            SetResult(context, current);
        }
        else if (state is not null && state.TryGetRegisteredOutput(branch.Router, out var routerOutput))
        {
            // 路由器被跳过（目标在它之后，或目标就是它）时，分支的输入就是它上一趟的输出。
            current = routerOutput;
            SetResult(context, current);
        }

        if (branch.Router is { } routerNode)
        {
            object? key;
            try
            {
                // 静态：用编译期锁定的键（编译那一刻的选中值）；动态：运行期重新解析。
                if (!branch.IsDynamic)
                {
                    key = branch.CompileKey;
                }
                else
                {
                    var keySignal = new RuntimeResolveRouteKeySignal(context);
                    var keyResponse = await NodeFreeModeDispatch
                        .ResolveRouteKeyAsync(
                            routerNode, keySignal, RuntimeSignalContext(keySignal, routerNode, context),
                            SignalPortOf(context), ct)
                        .ConfigureAwait(false);
                    key = keyResponse.Handled ? keyResponse.Value : null;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 另一处宿主钩子（见 RunExecuteAsync 的重定向解析）：原来同样会穿出 RunAsync 并把 Status 停在
                // "Running"。没有键就没有可走的路，所以在这里结束，而不是随便挑一条。
                context.CurrentOrder = -1;
                context.EndedWithError = true;
                await ReportErrorAsync(capabilities, state, context, bindings, ExecutionFailurePhase.Router, branch.Router, ex.Message, ex, ct);
                return (true, current, false);
            }

            context.BranchKey = key;
            var chosen = branch.Options.FirstOrDefault(o => o is not null && Equals(o.Key, key));
            if (chosen is null || chosen.IsTerminal)
            {
                context.Log($"Branch '{key}' has no downstream node; the run ends.");
                return (true, current, false);
            }
            if (chosen.Graph is not null)
                return await RunGraphAsync(chosen.Graph, context, bindings, ct, redirectTarget, done, current);
        }
        return (false, current, false);
    }

    /// <summary>
    /// Fan-out group: the branches run **concurrently**, as interleaved async operations rather than threads.
    /// Every branch starts on the caller's context and each await inside it yields to its siblings, so I/O-bound
    /// branches — a node invoking a process, say — overlap while the group stays on the host's
    /// SynchronizationContext. That last part is why this is not thread parallelism: a branch that burns CPU
    /// still occupies the thread in turn, and moving bodies to the pool would break the contract that components
    /// are UI-bound (the same contract <c>TrackedAIFunction</c> exists to keep).
    /// <para>
    /// Safety comes from each branch getting its own <see cref="BranchRuntimeContext"/>: payload, redirect
    /// request and log buffer are per branch, while identity, progress, the output registry and the shared
    /// variables stay on the host's single session. Every branch is a downstream of the SAME fan-out source, so
    /// each one starts from the source payload and can never see a sibling's output.
    /// </para>
    /// <para>
    /// Determinism, in branch order: when several branches ask to redirect the first in order wins while the rest
    /// are logged and ignored — first by *order*, not by wall clock, so a run stays reproducible. The payload left
    /// in the session is the last branch's, which is what the sequential loop used to leave there. A terminal
    /// branch hit inside any branch ends the whole run. One deliberate change: a branch that throws no longer
    /// aborts its siblings mid-flight — the exception surfaces once the group has finished.
    /// </para>
    /// <para>
    /// <b>Logs are not merged per branch.</b> Each branch writes straight into the session, so the lines read in
    /// the order they actually happened — which is what makes a file-backed <see cref="ILogWriter"/> and
    /// <see cref="IRunLog.Logs"/> agree line for line. That ordering is the reason the sequence prefixes
    /// stay meaningful; do not reintroduce a per-branch buffer.
    /// </para>
    /// </summary>
    private async Task<(bool Terminated, object? Current, bool PlanCompensated)> RunParallelAsync(
        ParallelSegment parallel, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings,
        CancellationToken ct, int? redirectTarget, HashSet<INodeComponent>? done, object? current)
    {
        var sourceData = current;   // the fan-out source's output, broadcast to every branch
        var branches = parallel.Branches;
        var count = branches.Count;

        // No branch, or one: nothing to interleave and nothing to merge, so keep the plain path.
        if (count == 0) return (false, current, false);
        if (count == 1)
            return await RunGraphAsync(branches[0], context, bindings, ct, redirectTarget, done, sourceData);

        // The cap is per group and comes from the optional capability interface; a context that does not
        // implement it simply runs uncapped.
        var capabilities = context as IRuntimeServices;
        var state = context as IRuntimeState;
        var limit = capabilities?.MaxParallelBranches;
        using var gate = limit is int n && n > 0 ? new SemaphoreSlim(n, n) : null;

        var branchContexts = new BranchRuntimeContext[count];
        var tasks = new Task<(bool Terminated, object? Current, bool PlanCompensated)>[count];
        for (int i = 0; i < count; i++)
        {
            branchContexts[i] = new BranchRuntimeContext(context)
            {
                Seed = sourceData,
                Result = sourceData,
                Input = NodeInput.Single(new InputArrival(value: sourceData)),
            };
            tasks[i] = RunOneBranchAsync(branches[i], branchContexts[i], bindings, i, ct, redirectTarget, done, sourceData, gate);
        }

        var terminated = await Task.WhenAll(tasks);

        // No log merging: each branch writes straight into the session (see BranchRuntimeContext.Logs), so the
        // run's lines read in the order they happened even though the branches interleaved.

        int? winner = null;
        var winnerIndex = -1;
        for (int i = 0; i < count; i++)
        {
            if (branchContexts[i].PendingRedirectTarget is not int requested) continue;
            if (winner is null)
            {
                winner = requested;
                winnerIndex = i;
            }
            else
            {
                context.Log($"Redirect request to #{requested} from branch {i} was ignored; branch {winnerIndex} already asked for #{winner}.");
            }
        }
        if (winner is int target) context.PendingRedirectTarget = target;

        // 进度不再由分支直接写会话：组结束时汇总一次，UI 不会读到某一支的中间值。
        for (var i = 0; i < count; i++)
        {
            if (branchContexts[i].TargetReached) context.TargetReached = true;
            if (branchContexts[i].EndedWithError) context.EndedWithError = true;
        }

        current = branchContexts[count - 1].Result;   // what the sequential loop used to leave behind
        SetResult(context, current);

        // 检查点只在组边界保存：分支内部逐节点保存会混入某一支的载荷与半组产物。
        // 已经请求重定向的这一趟不算完成，不写一个会被下一趟覆盖的恢复点。
        if (context.PendingRedirectTarget is null)
            await SaveCheckpointAsync(capabilities, state, context, ct, force: true);

        var planCompensated = false;
        foreach (var (ended, _, compensated) in terminated)
        {
            planCompensated |= compensated;
            if (ended) return (true, current, planCompensated);
        }
        return (false, current, planCompensated);
    }

    /// <summary>
    /// Runs one branch against its own <see cref="BranchRuntimeContext"/>, waiting on the group's concurrency
    /// gate first when the host set a cap (the cap bounds one fan-out, not the run).
    /// </summary>
    private async Task<(bool Terminated, object? Current, bool PlanCompensated)> RunOneBranchAsync(
        CompiledGraph branch, BranchRuntimeContext branchContext,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings,
        int index, CancellationToken ct, int? redirectTarget, HashSet<INodeComponent>? done,
        object? current, SemaphoreSlim? gate)
    {
        if (gate is not null) await gate.WaitAsync(ct);
        var started = Stopwatch.GetTimestamp();
        try
        {
            await ObserveAsync(
                branchContext as IRuntimeServices,
                branchContext as IRuntimeState,
                branchContext, ExecutionObservationKind.BranchStarted, null, $"branch {index}", TimeSpan.Zero, ct);
            return await RunGraphAsync(branch, branchContext, bindings, ct, redirectTarget, done, current);
        }
        finally
        {
            await ObserveAsync(
                branchContext as IRuntimeServices,
                branchContext as IRuntimeState,
                branchContext, ExecutionObservationKind.BranchEnded, null, $"branch {index}",
                ElapsedSince(started), CancellationToken.None);
            gate?.Release();
        }
    }

    // 编译序只认绑定表：节点上的 NodeCompiled 观察副本是通知，改它不该能改运行行为。
    // 不在图里的节点（别的编译产物 / 未编译）一律 -1。
    internal static int NodeOrder(
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo>? bindings, INodeComponent node)
        => bindings is not null && bindings.TryGetValue(node, out var info) ? info.Order : -1;

    // 沿 Sources 反向可达即上游。用它而不是 Order 比较：分属两支的节点 Order 可以一大一小，
    // 但它们之间并没有可回退的先后关系。
    private static bool IsUpstreamOf(INodeComponent node, INodeComponent target)
        => node.SearchReverseNodes().Any(candidate => ReferenceEquals(candidate, target));

    // 节点驱动整套行为在 DefaultNodeDriver；这里只把引擎已经解析好的绑定表交给它。
    private static Task<NodeDriveResult> DriveAsync(
        INodeComponent node, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings, CancellationToken ct)
        => DefaultNodeDriver.Instance.DriveCoreAsync(node, context, bindings, plan: null, ct);

    // 会话载荷只放在具体会话上（IRuntimeContext 不新增成员，避免破坏外部实现）。分支门面自带一份；
    // 其它实现没有这两个通道，引擎仍用局部变量把链式载荷传下去，只是宿主看不到镜像。
    internal static object? SeedOf(IRuntimeContext context)
        => context switch
        {
            RuntimeContext runtime => runtime.Seed,
            BranchRuntimeContext branch => branch.Seed,
            _ => null,
        };

    internal static object? ResultOf(IRuntimeContext context)
        => context switch
        {
            RuntimeContext runtime => runtime.Result,
            BranchRuntimeContext branch => branch.Result,
            _ => null,
        };

    // 节点输入只在引擎侧写：节点合约保持只读，自定义 IRuntimeContext 实现 IInputSettable 才能被驱动。
    internal static void SetInput(IRuntimeContext context, NodeInput input)
    {
        if (context is IInputSettable settable) settable.Input = input;
    }

    internal static void SetResult(IRuntimeContext context, object? value)
    {
        switch (context)
        {
            case RuntimeContext runtime:
                runtime.Result = value;
                break;
            case BranchRuntimeContext branch:
                branch.Result = value;
                break;
        }
    }

    internal static void SetSeed(IRuntimeContext context, object? value)
    {
        switch (context)
        {
            case RuntimeContext runtime:
                runtime.Seed = value;
                break;
            case BranchRuntimeContext branch:
                branch.Seed = value;
                break;
        }
    }

    internal static IEngineSignalPort SignalPortOf(IRuntimeContext context)
        => (context as RuntimeContext)?.SignalPort ?? DefaultEngineSignalPort.Instance;

    internal static EngineSignalContext RuntimeSignalContext(
        IEngineSignal signal, INodeComponent node, IRuntimeContext context)
        => new(
            signal,
            node,
            context,
            null,
            context,
            null,
            (context as RuntimeContext)?.SignalPublisher ?? NoOpEngineSignalPublisher.Instance);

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
        var record = new ExecutionError(phase, node, message, error, context.Attempt, node is null ? -1 : NodeOrder(bindings, node));
        try
        {
            await sink.OnErrorAsync(record, ct);
        }
        catch (Exception ex)
        {
            context.Log($"[ErrorSink] the failure was not recorded: {ex.Message}");   // 报告失败不能自己添一条失败
        }
    }

    // 把这一轮驱动过的节点按逆序交给可选的补偿器（失败的驱动也以 null 登记）—— 前提是运行以 Failed/Cancelled 收尾。
    // 引擎自己什么都不回滚：一个节点的副作用是什么、哪些可逆，只有宿主知道。
    private static async Task CompensateAsync(
        IRuntimeServices? capabilities, IRuntimeState? state, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings, RunOutcome outcome,
        bool planOwnsNodeCompensation)
    {
        if (outcome is not (RunOutcome.Failed or RunOutcome.Cancelled or RunOutcome.TimedOut)) return;
        if (state is null) return;

        // 节点级补偿先走（计划运行由计划执行器负责，PNFJ 在这里补），宿主回调最后走。
        if (!planOwnsNodeCompensation)
            await CompensateNodesAsync(state, context, bindings, outcome).ConfigureAwait(false);

        if (capabilities?.Compensation is not { } compensation) return;

        var completed = state.CompletedThisRun;
        for (var i = completed.Count - 1; i >= 0; i--)
        {
            var (node, output) = completed[i];
            try
            {
                // 不传运行令牌：取消之后它已取消，而清理恰恰是仍然必须发生的那件事。
                await compensation.CompensateAsync(new NodeCompensation(node, output, NodeOrder(bindings, node)), CancellationToken.None);
            }
            catch (Exception ex)
            {
                // 尽力而为：一个节点撤不回来，既不能盖住最初那次失败，也不能连累后面还没撤的节点。
                context.Log($"[Compensation] {node.GetType().Name} was not compensated: {ex.Message}");
            }
        }
    }

    // PNFJ 没有计划台账：按本轮成功列表逆序找节点的 ICompensator（组件优先，helper 次之），各调一次。
    private static async Task CompensateNodesAsync(
        IRuntimeState state, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings, RunOutcome outcome)
    {
        var scope = outcome == RunOutcome.Failed
            ? CompensationScope.RunFailure
            : CompensationScope.RunCancelled;
        var timeout = (context as RuntimeContext)?.CompensationTimeout;
        var completed = state.CompletedThisRun;

        for (var i = completed.Count - 1; i >= 0; i--)
        {
            var (node, output) = completed[i];
            if (GeneralGraphExecutor.ResolveCompensator(node) is not { } compensator) continue;

            var order = NodeOrder(bindings, node);
            var record = new CompensationRecord
            {
                NodeKey = PnfjNodeKeyOf(state, node, order),
                Order = order,
                Output = output,
                Scope = scope,
                PassEpoch = context.Attempt,
            };

            CancellationTokenSource? timeoutCts = null;
            try
            {
                var token = CancellationToken.None;
                if (timeout is { } bound)
                {
                    timeoutCts = new CancellationTokenSource(bound);
                    token = timeoutCts.Token;
                }

                await compensator.CompensateAsync(new CompensationContext(record, node, context), token);
                record.Succeeded = true;
            }
            catch (OperationCanceledException) when (timeoutCts is not null && timeoutCts.IsCancellationRequested)
            {
                record.Diagnostic = "the compensator exceeded the compensation timeout.";
                context.Log($"[Compensation] {node.GetType().Name} timed out after {timeout}.");
            }
            catch (Exception ex)
            {
                record.Diagnostic = ex.Message;
                context.Log($"[Compensation] {node.GetType().Name} was not compensated: {ex.Message}");
            }
            finally
            {
                record.Handled = true;
                timeoutCts?.Dispose();
            }
        }
    }

    private static string PnfjNodeKeyOf(IRuntimeState state, INodeComponent node, int order)
    {
        if (state is RuntimeContext runtime && runtime.CheckpointKeys is { } keys &&
            keys.TryGetValue(node, out var key))
            return key;
        return ExecutionCheckpoint.NodeKeyOf(node, order >= 0 ? order : 0);
    }

    // 发一条观察给可选的观察者，它拿它做什么都不影响运行：抛异常只换回一行日志。
    // 与日志写入器的契约正好相反（那边失败本身就是证据，必须上报），观察不是证据。
    internal static Task ObserveAsync(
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
        var runtime = context as RuntimeContext;
        var sinks = runtime?.ObservationSinks;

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
                    runtime?.SignalPublisher ?? NoOpEngineSignalPublisher.Instance);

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

    // 与 ObserveComponent 相同，但等待投递完成。通用执行器用它把观察排在下一步之前，测试与
    // 宿主 sink 才不会看到「运行结束了、观察还在路上」。
    internal static Task ObserveComponentAsync(
        IRuntimeContext context,
        PipelineObservationKind kind,
        INodeComponent node,
        object? value = null,
        string? message = null)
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

    // 通用计划交给计划执行器：它自己处理批次、汇合、循环、重定向与恢复。
    // 只有它报告失败时才把 terminated 置真；失败已经写进 EndedWithError，外层据此收敛为 Stopped/Failed。
    private static async Task<(bool Terminated, bool PlanCompensated)> RunPlanAsync(
        GraphPlan plan, IRuntimeContext context, CancellationToken ct, ExecutionCheckpoint? resumeFrom)
    {
        var executor = (context as RuntimeContext)?.PlanExecutor ?? new GeneralGraphExecutor();
        var outcome = await executor.ExecuteAsync(plan, context, ct, resumeFrom);
        // 计划执行器自己拥有节点级补偿台账；外层引擎只保留宿主 IExecutionCompensation。
        return (outcome is RunOutcome.Failed or RunOutcome.TimedOut or RunOutcome.Cancelled, true);
    }

    // 形状不符就明确拒绝：恢复要驱动的是「同一个图的同一些节点」，形状对不上时继续下去只会拿别人的产物喂错节点。
    // 通用计划还要求模式一致、边指纹一致：节点顺序相同的两张图，边可以完全不同。
    private static void RequireSameShape(
        IReadOnlyList<(INodeComponent Node, string Key)> nodes,
        ExecutionCheckpoint checkpoint,
        CompiledGraph graph)
    {
        if (checkpoint.FormatVersion > ExecutionCheckpoint.CurrentFormatVersion)
            throw new InvalidOperationException(
                $"The checkpoint format {checkpoint.FormatVersion} is newer than this build understands " +
                $"({ExecutionCheckpoint.CurrentFormatVersion}); resuming would drive it with the wrong schema.");

        var checkpointMode = checkpoint.FormatVersion >= 2 ? (GraphMode)checkpoint.Mode : GraphMode.Pnfj;
        if (checkpointMode != graph.Mode)
            throw new InvalidOperationException(
                $"The checkpoint was written for the {checkpointMode} mode and this graph is {graph.Mode}; " +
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

        if (graph.Mode == GraphMode.Pnfj) return;

        var expected = graph.Plan?.Edges.Select(edge => edge.Key).ToList() ?? [];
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

    // 把检查点铺回会话：运行状态 + 产物表，并交出「已经做完的节点」集合。
    // 产物按节点键还原（RuntimeId，或没有身份时的类型#位置）—— 键不能是节点引用，那东西过不了序列化。
    private static HashSet<INodeComponent> Restore(
        IRuntimeContext context, IReadOnlyList<(INodeComponent Node, string Key)> nodes, ExecutionCheckpoint checkpoint)
    {
        context.Attempt = checkpoint.Attempt;
        context.ActiveRedirectTarget = checkpoint.ActiveRedirectTarget;
        // 检查点的 Data 是会话结果，不是节点输入：铺回 Result，并作为恢复后那一趟的链式起点。
        SetResult(context, checkpoint.Data);
        SetSeed(context, checkpoint.Data);

        var done = new HashSet<INodeComponent>(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        if (checkpoint.Outputs.Count == 0) return done;

        foreach (var (node, key) in nodes)
        {
            if (!checkpoint.Outputs.TryGetValue(key, out var value)) continue;
            context.RegisterOutput(node, value);
            done.Add(node);
        }
        return done;
    }

    // 每成功驱动一个节点就把位置写下来（配了 store 才做）。写不下来不改变运行：一行日志，照常往下走。
    internal static Task SaveCheckpointAsync(
        IRuntimeServices? capabilities, IRuntimeState? state, IRuntimeContext context,
        CancellationToken ct, bool force = false, bool ignoreDedupe = false)
    {
        if (capabilities?.CheckpointStore is not { } store) return Task.CompletedTask;
        if (state is null) return Task.CompletedTask;

        var completed = state.CompletedCount;
        var version = state.CompletedVersion;
        // 同一份快照只写一次；用登记版本而不是数量：重定向重驱同一节点时数量不变、产物却变了。
        // ignoreDedupe 只给补偿后的强制快照用：产物没变时也必须落盘，否则恢复看不到「效果已撤」。
        if (!ignoreDedupe && version == state.LastCheckpointVersion) return Task.CompletedTask;
        if (!ignoreDedupe && !force && state.CheckpointInterval > 1 && completed % state.CheckpointInterval != 0)
            return Task.CompletedTask;

        return SaveCheckpointCoreAsync(state, context, store, version, ct);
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

    // 距某个 Stopwatch.GetTimestamp 读数过了多久，供观察事件用。
    private static TimeSpan ElapsedSince(long timestamp)
        => TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - timestamp) / (double)Stopwatch.Frequency);
}
