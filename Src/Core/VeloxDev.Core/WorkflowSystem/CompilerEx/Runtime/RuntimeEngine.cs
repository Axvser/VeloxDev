using System.Diagnostics;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// Runtime engine: drives node execution along a compiled graph (<see cref="CompiledGraph"/>).
/// It does not rely on nodes broadcasting on their own — the engine "takes the data and drives the next node":
///  - ChainSegment: drives nodes one by one along a linear segment;
///  - BranchSegment: drives the router itself, then selects a branch via <see cref="ICompileTimeRouter.ResolveRouteKey"/> and drives the chosen subgraph;
///  - ParallelSegment: fan-out group, executes each branch in order (sequential order carries the "wait for all upstream" merge semantics).
/// When a node calls <see cref="IRunLog.Error"/>/<see cref="IRunLog.Warn"/> or throws inside ReceiveAsync,
/// it is treated as a redirect request: if the node implements <see cref="IRedirectable"/>, it returns an upstream
/// node, the engine maps that to its compile order, ends the pass there and re-runs the whole graph from it, skipping
/// nodes before the target; when the target is a Router it only re-routes without recomputing.
/// <para>
/// <b>Two levels, two outcomes.</b> <see cref="IRunLog.Warn"/> is a note: the line is written and the run
/// carries on with whatever the node returned. <see cref="IRunLog.Error"/>, and an exception a node did not
/// catch, are a stop: the line is written, that drive counts as having produced a null, and — unless the node
/// implements <see cref="IRedirectable"/>, which then gets to place the run instead — the whole flow ends with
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
        if (resumeFrom is not null) RequireSameShape(nodes!, resumeFrom);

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
        // 就是这份 seed。其余情况下，每跳过一个前缀节点都会用它的产物覆盖 Data（RunExecuteAsync）。
        var passSeed = context.Data;

        int? redirectTarget = null;
        var redirects = 0;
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
                if (redirects > 0) context.Data = passSeed;
                context.ActiveRedirectTarget = redirectTarget;   // null on the first pass; output collection uses it to tell contract-preserved prefix from stale branches
                // 已经做完的节点只在恢复的那一轮跳过；重定向要的就是重新驱动，从那一轮起交回按 Order 的旧规则。
                var terminated = await RunGraphAsync(graph, context, bindings, runToken, redirectTarget, redirects == 0 ? done : null);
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
            await CompensateAsync(capabilities, state, context, bindings, outcome);
            // 放在最后：宿主在 RunEnded 里收尾时，补偿已经走完。不传运行令牌 —— 取消之后它已取消，观察者会拒掉这条唯一能收束的观察。
            await ObserveAsync(capabilities, state, context, ExecutionObservationKind.RunEnded, null, null, ElapsedSince(startedAt), CancellationToken.None);
        }
    }

    /// <summary>Drives every entry of a graph. Returns true when the run ends here (terminal branch or error termination).</summary>
    private async Task<bool> RunGraphAsync(
        CompiledGraph? graph, IRuntimeContext? context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings,
        CancellationToken ct, int? redirectTarget, HashSet<INodeComponent>? done)
    {
        if (graph is null || context is null) return false;
        foreach (var entry in graph.Entries)
        {
            ct.ThrowIfCancellationRequested();
            context.CurrentEntry = entry;
            bool terminated;
            switch (entry)
            {
                case ChainSegment exec:
                    terminated = await RunExecuteAsync(exec, context, bindings, ct, redirectTarget, done);
                    break;
                case BranchSegment branch:
                    terminated = await RunBranchAsync(branch, context, bindings, ct, redirectTarget, done);
                    break;
                case ParallelSegment parallel:
                    terminated = await RunParallelAsync(parallel, context, bindings, ct, redirectTarget, done);
                    break;
                default:
                    terminated = false;
                    break;
            }
            if (terminated) return true;

            // 本趟已经请求回退：后面的 entry 属于下一趟从 target 起的重算，这一趟不再继续驱动。
            if (context.PendingRedirectTarget is not null) return false;
        }
        return false;
    }

    /// <summary>
    /// Drives a linear chain. On a later pass, nodes with Order &lt; the redirect target are skipped;
    /// a node error (Error/Warn/exception) is treated as a redirect request:
    /// with <see cref="IRedirectable"/> the node returns an upstream node, which the engine maps to its compile
    /// order and sets on <see cref="IRedirectState.PendingRedirectTarget"/> so RunAsync re-runs the whole graph
    /// from there; without it the flow ends with status -1. Returns true when the flow ends early.
    /// </summary>
    private async Task<bool> RunExecuteAsync(
        ChainSegment exec, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings,
        CancellationToken ct, int? redirectTarget, HashSet<INodeComponent>? done)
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
                // 跳过不等于没发生：目标读的是链式 Data，不是产物表。把被跳节点的产物按顺序补回 Data，
                // 目标才拿到与上一趟相同的载荷；不补时它拿到的是上一趟结尾留下的 null。
                if (state is not null && state.TryGetRegisteredOutput(node, out var preserved))
                    context.Data = preserved;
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
            ExecutionReportLevel? reported;
            try
            {
                await DriveAsync(node, context, bindings, ct);
                reported = ReportedLevel(context, state);
            }
            catch (OperationCanceledException)
            {
                throw;   // cancellation is not a report
            }
            catch (Exception)
            {
                // DriveAsync 已在 catch 里记过 Error（也就是 Error 档）、问过重试策略，并把 Data 置空。
                reported = ExecutionReportLevel.Error;
            }

            // 只是提醒：值照常传下去，运行继续，连 IRedirectable 都不问 —— 没出问题就没有要改的路线。
            if (reported is null or ExecutionReportLevel.Warning) continue;

            // 先问信号；Handled 即节点给出答案（包括 null = 不重定向）。
            // 信号没有处理时，旧 IRedirectable 只是迁移期 fallback；都没有才问宿主策略。
            INodeComponent? target = null;
            var signalHandled = false;

            try
            {
                var redirectSignal = new ResolveRedirectSignal(context);
                var redirectResponse = await SignalPortOf(context)
                    .SendAsync(node, redirectSignal, RuntimeSignalContext(redirectSignal, node, context), ct)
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
                return true;
            }

            if (!signalHandled)
            {
                if (node is IRedirectable redirectable)
                {
                    // With IRedirectable → its answer is the upstream node to fall back to. The engine owns the
                    // order mapping, so an implementer never has to know a compile-time execution number.
                    try
                    {
                        target = await redirectable.ResolveRedirectAsync(context, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // IRedirectable 是宿主实现的契约，它的 bug 与节点体抛异常同一种失败。
                        context.CurrentOrder = -1;
                        context.EndedWithError = true;
                        await ReportErrorAsync(capabilities, state, context, bindings, ExecutionFailurePhase.Redirect, node, ex.Message, ex, ct);
                        return true;
                    }
                }
                else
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
                            return true;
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
                        "Node reported an error but does not implement IRedirectable; the flow ends (status -1).", null, ct);
                    return true;
                }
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
        return false;
    }

    /// <summary>
    /// Drives a branch. A redirect that points at or before the router leaves the router alone — the router is a
    /// node before the target, and nodes before the target are the preserved prefix — while a redirect aimed
    /// <b>inside</b> the branch still enters it, so the nodes at and after the target are driven again.
    /// </summary>
    private async Task<bool> RunBranchAsync(
        BranchSegment branch, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings,
        CancellationToken ct, int? redirectTarget, HashSet<INodeComponent>? done)
    {
        if (branch.Router is null) return false;
        var capabilities = context as IRuntimeServices;
        var state = context as IRuntimeState;
        var routerOrder = NodeOrder(bindings, branch.Router);

        // 目标在路由器之后（含落在这条分支内部）⇒ 路由器属于目标之前的前缀，不驱动它。**但分支要进**：
        // 这里原先写的是「routerOrder < 目标 ⇒ 整条分支跳过」，方向反了 —— 目标落在分支内部时整条被吃掉，
        // 日志里有 `Redirecting to #3`，第二趟却一个节点都没驱动（2026-09-27 实测，做 demo 那张图时撞上）。
        // 目标正好是路由器时也走这一支：**只重选路、不重算**（路由器自己的 ReceiveAsync 不驱动）。
        if (redirectTarget is not int target || target < routerOrder)
        {
            await DriveAsync(branch.Router, context, bindings, ct);
        }
        else if (state is not null && state.TryGetRegisteredOutput(branch.Router, out var routerOutput))
        {
            // 路由器被跳过（目标在它之后，或目标就是它）时，分支的输入就是它上一趟的输出。
            context.Data = routerOutput;
        }

        if (branch.Router is ICompileTimeRouter router)
        {
            object? key;
            try
            {
                // 静态：用编译期锁定的键（编译那一刻的选中值）；动态：运行期重新解析。
                key = branch.IsDynamic ? await router.ResolveRouteKey(context) : branch.CompileKey;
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
                return true;
            }

            context.BranchKey = key;
            var chosen = branch.Options.FirstOrDefault(o => o is not null && Equals(o.Key, key));
            if (chosen is null || chosen.IsTerminal)
            {
                context.Log($"Branch '{key}' has no downstream node; the run ends.");
                return true;
            }
            if (chosen.Graph is not null)
                return await RunGraphAsync(chosen.Graph, context, bindings, ct, redirectTarget, done);
        }
        return false;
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
    private async Task<bool> RunParallelAsync(
        ParallelSegment parallel, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings,
        CancellationToken ct, int? redirectTarget, HashSet<INodeComponent>? done)
    {
        var sourceData = context.Data;   // the fan-out source's output, broadcast to every branch
        var branches = parallel.Branches;
        var count = branches.Count;

        // No branch, or one: nothing to interleave and nothing to merge, so keep the plain path.
        if (count == 0) return false;
        if (count == 1)
        {
            context.Data = sourceData;
            return await RunGraphAsync(branches[0], context, bindings, ct, redirectTarget, done);
        }

        // The cap is per group and comes from the optional capability interface; a context that does not
        // implement it simply runs uncapped.
        var capabilities = context as IRuntimeServices;
        var state = context as IRuntimeState;
        var limit = capabilities?.MaxParallelBranches;
        using var gate = limit is int n && n > 0 ? new SemaphoreSlim(n, n) : null;

        var branchContexts = new BranchRuntimeContext[count];
        var tasks = new Task<bool>[count];
        for (int i = 0; i < count; i++)
        {
            branchContexts[i] = new BranchRuntimeContext(context) { Data = sourceData };
            tasks[i] = RunOneBranchAsync(branches[i], branchContexts[i], bindings, i, ct, redirectTarget, done, gate);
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

        context.Data = branchContexts[count - 1].Data;   // what the sequential loop used to leave behind

        // 检查点只在组边界保存：分支内部逐节点保存会混入某一支的载荷与半组产物。
        // 已经请求重定向的这一趟不算完成，不写一个会被下一趟覆盖的恢复点。
        if (context.PendingRedirectTarget is null)
            await SaveCheckpointAsync(capabilities, state, context, ct, force: true);

        foreach (var ended in terminated)
            if (ended) return true;
        return false;
    }

    /// <summary>
    /// Runs one branch against its own <see cref="BranchRuntimeContext"/>, waiting on the group's concurrency
    /// gate first when the host set a cap (the cap bounds one fan-out, not the run).
    /// </summary>
    private async Task<bool> RunOneBranchAsync(
        CompiledGraph branch, BranchRuntimeContext branchContext,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings,
        int index, CancellationToken ct, int? redirectTarget, HashSet<INodeComponent>? done, SemaphoreSlim? gate)
    {
        if (gate is not null) await gate.WaitAsync(ct);
        var started = Stopwatch.GetTimestamp();
        try
        {
            await ObserveAsync(
                branchContext as IRuntimeServices,
                branchContext as IRuntimeState,
                branchContext, ExecutionObservationKind.BranchStarted, null, $"branch {index}", TimeSpan.Zero, ct);
            return await RunGraphAsync(branch, branchContext, bindings, ct, redirectTarget, done);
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

    // 编译序只认绑定表：节点上的 ICompileTimeAware 是通知副本，改它不该能改运行行为。
    // 不在图里的节点（别的编译产物 / 未编译）一律 -1。
    private static int NodeOrder(
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings, INodeComponent node)
        => bindings.TryGetValue(node, out var info) ? info.Order : -1;

    // 沿 Sources 反向可达即上游。用它而不是 Order 比较：分属两支的节点 Order 可以一大一小，
    // 但它们之间并没有可回退的先后关系。
    private static bool IsUpstreamOf(INodeComponent node, INodeComponent target)
        => node.SearchReverseNodes().Any(candidate => ReferenceEquals(candidate, target));

    // 驱动一个节点：注入 IRuntimeContext、经 ReceiveAsync 执行、把返回值写回 Data 供下游链式传递。
    // 抛异常照旧记 Error 再抛（RunExecuteAsync 决定谁来安排下一步）—— 除非配了重试策略并愿意再给一次机会。
    // 报了错或抛异常的驱动记成「返回 null」交给下游；只是警告的，值照传（提醒不该吃掉结果）。
    private static async Task DriveAsync(
        INodeComponent node, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings, CancellationToken ct)
    {
        if (node is null || context is null) return;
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
            ObserveComponent(context, PipelineObservationKind.NodeTargetReached, node);
        }
        // Execution status code = compile-time fixed number (stop nodes with Order = -1 are not driven, but keep the status code).
        bindings.TryGetValue(node, out var info);
        if (info is not null)
            context.CurrentOrder = info.Order;
        if (capabilities is null || capabilities.LogsEnabled)
            context.Log(node.GetType().Name);

        // 记下这次驱动的是哪个节点：节点经 context.ErrorAsync/WarnAsync 报错时要带进结构化记录。
        // 扇出里必须写在门面上 —— 写在会话上会被交错的分支互相覆盖。
        // 幂等键同样按「当前节点」写：RunId 决定运行，Order 决定逻辑节点；重试/重驱/恢复都拿到同一个键，
        // 不同 run 或不同节点则不同。
        var idempotencyKey = $"{context.RunId ?? string.Empty}:{(info is null ? -1 : info.Order)}";
        if (state is not null) state.CurrentNode = node;
        if (state is not null) state.CurrentIdempotencyKey = idempotencyKey;

        // 节点即将收到的载荷。留一份是为了重试从同一个输入开始，而不是接着失败那次留下的半成品。
        var input = context.Data;
        var failures = 0;
        while (true)
        {
            var startedAt = Stopwatch.GetTimestamp();
            await ObserveAsync(capabilities, state, context, ExecutionObservationKind.NodeStarted, node, null, TimeSpan.Zero, ct);

            try
            {
                // Join injection: when compile-time registered inputs are plural (Count > 1) → the bare Data is
                // overridden with a read-only "source Node → output" dictionary; the node reads each upstream
                // result in ReceiveAsync via context.Data is IGroupData.
                if (info?.InputNodes is { Count: > 1 } inputs)
                {
                    context.Data = new GroupData(context.CollectGroupedInputs(inputs));
                    ObserveComponent(context, PipelineObservationKind.NodeInputAggregated, node, inputs);
                }

                var nodeTimeout = timeoutCapabilities?.NodeTimeoutPolicy?.TimeoutFor(node, context)
                                  ?? timeoutCapabilities?.NodeTimeout;
                var result = nodeTimeout is { } bound
                    ? await ReceiveWithTimeoutAsync(node, context, bound, ct)
                    : await ReceiveAsyncViaEngineAsync(node, context, ct);

                // 报了错 ⇒ 这次驱动视为返回 null（日志已经忠实记下）；只是警告 ⇒ 值照常传下去，提醒不该吃掉结果。
                if (ReportedLevel(context, state) == ExecutionReportLevel.Error) result = null;

                context.RegisterOutput(node, result);   // register the output after driving, for downstream join points to aggregate
                context.Data = result;
                await ObserveAsync(capabilities, state, context, ExecutionObservationKind.NodeSucceeded, node, null, ElapsedSince(startedAt), ct);
                // 扇出内部的分支不逐节点保存：检查点在组边界保存一次，避免把半组产物写成恢复点。
                if (context is not IBranchExecutionScope)
                    await SaveCheckpointAsync(capabilities, state, context, ct);
                return;
            }
            catch (OperationCanceledException)
            {
                ObserveComponent(context, PipelineObservationKind.NodeCancelled, node);
                throw;   // 取消从不重试
            }
            catch (Exception ex)
            {
                failures++;
                var elapsed = ElapsedSince(startedAt);
                await ObserveAsync(capabilities, state, context, ExecutionObservationKind.NodeFailed, node, ex.Message, elapsed, ct);

                var delay = await NextRetryAsync(capabilities, context, node, ex, failures, elapsed, ct);
                if (delay is { } wait)
                {
                    // 重试不是新一轮：Attempt 数的是「过图的趟数」，同时是产物表的戳，重试时动它会让汇合聚合跟着变。
                    context.Log($"[Retry {failures}] {node.GetType().Name}: {ex.Message}");
                    await ObserveAsync(capabilities, state, context, ExecutionObservationKind.NodeRetried, node, failures.ToString(), TimeSpan.Zero, ct);
                    await Task.Delay(wait, ct);
                    context.Data = input;
                    continue;
                }

                await ReportErrorAsync(capabilities, state, context, bindings, ExecutionFailurePhase.Node, node, ex.Message, ex, ct);
                context.RegisterOutput(node, null);   // 同上：抛异常的这次驱动同样记为「返回 null」
                context.Data = null;
                throw;
            }
        }
    }

    private static IEngineSignalPort SignalPortOf(IRuntimeContext context)
        => (context as RuntimeContext)?.SignalPort ?? DefaultEngineSignalPort.Instance;

    private static EngineSignalContext RuntimeSignalContext(
        IEngineSignal signal, INodeComponent node, IRuntimeContext context)
        => new(
            signal,
            node,
            context,
            null,
            context,
            null,
            (context as RuntimeContext)?.SignalPublisher ?? NoOpEngineSignalPublisher.Instance);

    // 信号优先；没有 handler / NotHandled 时回退到自驱动入口 ReceiveAsync。
    private static async Task<object?> ReceiveAsyncViaEngineAsync(
        INodeComponent node, IRuntimeContext context, CancellationToken ct)
    {
        var signal = new ReceiveSignal(context);
        var response = await SignalPortOf(context)
            .SendAsync(node, signal, RuntimeSignalContext(signal, node, context), ct)
            .ConfigureAwait(false);

        if (response.Handled) return response.Value;

        var helper = node.GetHelper();
        return helper is null ? null : await helper.ReceiveAsync(context, ct).ConfigureAwait(false);
    }

    // 节点级超时：把 ReceiveAsync 与定时器赛跑。节点不配合取消时也不在这里等它 —— 任务被放弃并观察其异常。
    private static async Task<object?> ReceiveWithTimeoutAsync(
        INodeComponent node, IRuntimeContext context, TimeSpan timeout, CancellationToken ct)
    {
        if (timeout < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "A node timeout cannot be negative.");

        using var nodeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var receive = ReceiveAsyncViaEngineAsync(node, context, nodeCts.Token);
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
        ObserveComponent(context, PipelineObservationKind.NodeTimedOut, node, timeout);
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

    // 按引擎原有方式记一次失败（一行日志），并把同一条失败交给可选的 sink。
    private static async Task ReportErrorAsync(
        IRuntimeServices? capabilities, IRuntimeState? state, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings,
        ExecutionFailurePhase phase, INodeComponent? node,
        string message, Exception? error, CancellationToken ct)
    {
        context.Error(message);
        await NotifyErrorAsync(capabilities, state, context, bindings, phase, node, message, error, ct);
    }

    // 只交给 sink、不写日志：日志里已经有这条失败，或者本就不该有（宿主主动取消不是错误）。
    private static async Task NotifyErrorAsync(
        IRuntimeServices? capabilities, IRuntimeState? state, IRuntimeContext context,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings,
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
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo> bindings, RunOutcome outcome)
    {
        if (capabilities?.Compensation is not { } compensation) return;
        if (outcome is not (RunOutcome.Failed or RunOutcome.Cancelled or RunOutcome.TimedOut)) return;
        if (state is null) return;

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

    // 发一条观察给可选的观察者，它拿它做什么都不影响运行：抛异常只换回一行日志。
    // 与日志写入器的契约正好相反（那边失败本身就是证据，必须上报），观察不是证据。
    private static Task ObserveAsync(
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

        // 组件只收主体是它自己的事件。
        if (node is IEngineSignalHandler)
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

                await SignalPortOf(context)
                    .SendObservationAsync(node, observation, signalContext, ct)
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
    private static void ObserveComponent(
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

        _ = PublishObservationAsync(context, observation, node, CancellationToken.None);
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

    // 形状不符就明确拒绝：恢复要驱动的是「同一个图的同一些节点」，形状对不上时继续下去只会拿别人的产物喂错节点。
    private static void RequireSameShape(IReadOnlyList<(INodeComponent Node, string Key)> nodes, ExecutionCheckpoint checkpoint)
    {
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
    }

    // 把检查点铺回会话：运行状态 + 产物表，并交出「已经做完的节点」集合。
    // 产物按节点键还原（RuntimeId，或没有身份时的类型#位置）—— 键不能是节点引用，那东西过不了序列化。
    private static HashSet<INodeComponent> Restore(
        IRuntimeContext context, IReadOnlyList<(INodeComponent Node, string Key)> nodes, ExecutionCheckpoint checkpoint)
    {
        context.Attempt = checkpoint.Attempt;
        context.ActiveRedirectTarget = checkpoint.ActiveRedirectTarget;
        context.Data = checkpoint.Data;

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
    private static Task SaveCheckpointAsync(
        IRuntimeServices? capabilities, IRuntimeState? state, IRuntimeContext context,
        CancellationToken ct, bool force = false)
    {
        if (capabilities?.CheckpointStore is not { } store) return Task.CompletedTask;
        if (state is null) return Task.CompletedTask;

        var completed = state.CompletedCount;
        var version = state.CompletedVersion;
        // 同一份快照只写一次；用登记版本而不是数量：重定向重驱同一节点时数量不变、产物却变了。
        if (version == state.LastCheckpointVersion) return Task.CompletedTask;
        if (!force && state.CheckpointInterval > 1 && completed % state.CheckpointInterval != 0)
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

    // 这次驱动报的级别：门面自带一份（分支私有，与 Data 同理），不在门面上时读会话。
    private static ExecutionReportLevel? ReportedLevel(IRuntimeContext context, IRuntimeState? state)
        => state?.ReportedLevel;

    // 距某个 Stopwatch.GetTimestamp 读数过了多久，供观察事件用。
    private static TimeSpan ElapsedSince(long timestamp)
        => TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - timestamp) / (double)Stopwatch.Frequency);
}
