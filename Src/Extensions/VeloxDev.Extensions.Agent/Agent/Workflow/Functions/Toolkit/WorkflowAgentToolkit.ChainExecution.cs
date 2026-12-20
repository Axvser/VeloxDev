using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Workflow;
using VeloxDev.Serialization;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow.Functions;

public sealed partial class WorkflowAgentToolkit : IDisposable
{
    // ────────────────────────── Chain Execution (Compiler) ──────────────────────────

    /// <summary>
    /// Compiles the sub-graph reachable from a start node (typically a controller) and runs it
    /// through the runtime engine (<see cref="RuntimeEngine"/>), exactly like the demo's Run
    /// button. The engine drives the CHAIN: it injects an <see cref="IRuntimeContext"/> session into
    /// every node, selects branches via the <c>RuntimeResolveRouteKey</c> signal,
    /// and handles redirects — the node's own ReceiveAsync executes in "compiled-step" mode and does
    /// NOT auto-broadcast (the engine owns downstream dispatch). This is the chain-level entry,
    /// distinct from <see cref="ExecuteNode"/> (node-level EXEC via ReceiveCommand).
    /// </summary>
    [Description("Runs the compiled workflow (chain-level execution) from a start node, typically a controller. Compiles the reachable sub-graph, creates a runtime session (IRuntimeContext), and drives the whole chain via the execution engine — the same entry the demo's Run button uses. Nodes execute their ReceiveAsync with an IRuntimeContext (compiled-step semantics; no auto-broadcast — the engine drives the chain). Returns the session outcome: runStatus (Completed/Stopped), outcome (Completed/Cancelled/Failed — the precise reading, since runStatus has to share 'Stopped' between a failure and a cancellation), execution log, final data, attempts, whether it ended with an error, failures (the same failures as records: phase/level/message/attempt/order), and logFile (an absolute path, present only when the host sent the lines to a file — open it with your own file tool to read the whole log rather than the returned excerpt). Disabled by default: requires WithAllowNodeExecution(true).")]
    private Task<string> RunCompiledWorkflow(
        [Description("Node index of the compile entry point (usually a controller).")] int startNodeIndex,
        [Description("Optional seed payload injected into the runtime session (becomes the run's entry seed).")] string? seed = null,
        [Description("Optional timeout in milliseconds. Omit to wait for the run to end.")] int? timeoutMs = null,
        CancellationToken cancellationToken = default)
        => RunCompiledRoleAsync(startNodeIndex, CompileRole.Root, nameof(RunCompiledWorkflow), seed, timeoutMs, cancellationToken);

    [Description("Computes a node's RESULT in isolation (Terminal role): discovers the node's ancestor cone — all upstream producers feeding it, traced backward from its input slots — and drives it with the execution engine from the cone's own entry frontier, so no controller/start node is needed. Routers inside the cone KEEP real branch selection: only the branch leading to this node is compiled, so the result exactly matches a normal run that took that branch. IMPORTANT error contract: if a router on the cone actually selects a SIBLING branch at runtime, the target is NOT reached — the tool returns status:error with message naming the target ('... was NOT reached ... No result was produced.') and no data; never treat another branch's final payload as this node's result. Returns targetReached:true when the node was driven. Disabled by default: requires WithAllowNodeExecution(true).")]
    private Task<string> GetNodeResult(
        [Description("Node index whose result to compute (its output becomes the run's final data).")] int nodeIndex,
        [Description("Optional seed payload injected into the runtime session (becomes the run's entry seed).")] string? seed = null,
        [Description("Optional timeout in milliseconds. Omit to wait for the run to end.")] int? timeoutMs = null,
        CancellationToken cancellationToken = default)
        => RunCompiledRoleAsync(nodeIndex, CompileRole.Terminal, nameof(GetNodeResult), seed, timeoutMs, cancellationToken);

    [Description("Starts a compiled workflow run (chain-level, same compile + engine path as RunCompiledWorkflow) and returns AT ONCE with a handle, instead of waiting for the run to end. Use it when the run may be long or may need holding: the handle is what PauseCompiledRun / ResumeCompiledRun / StopCompiledRun / GetCompiledRunStatus take. The run keeps going on the host's thread while you do other things — status is polled with GetCompiledRunStatus, whose 'outcome' tells you how it ended. Disabled by default: requires WithAllowNodeExecution(true).")]
    private Task<string> StartCompiledWorkflow(
        [Description("Node index of the compile entry point (usually a controller).")] int startNodeIndex,
        [Description("Optional seed payload injected into the runtime session (becomes the run's entry seed).")] string? seed = null)
        => StartCompiledAsync(startNodeIndex, seed, resume: false, nameof(StartCompiledWorkflow));

    [Description("Starts a compiled run that CARRIES ON from the last place a previous run left in the checkpoint store that run wrote to, instead of starting over: the nodes that place records as done are not driven again and what they produced is restored for the nodes behind them. Returns a handle at once, exactly like StartCompiledWorkflow. Use it after a run was stopped (StopCompiledRun) or ended badly, once whatever it needed has been fixed. Errors when there is no checkpoint to carry on from — run the workflow once first. Disabled by default: requires WithAllowNodeExecution(true).")]
    private Task<string> ContinueCompiledWorkflow(
        [Description("Node index of the compile entry point (usually a controller) — the same graph the checkpoint was taken over.")] int startNodeIndex,
        [Description("Optional seed payload injected into the runtime session.")] string? seed = null)
        => StartCompiledAsync(startNodeIndex, seed, resume: true, nameof(ContinueCompiledWorkflow));

    /// <summary>Shared body of the two background entries: compile, build the session, start driving, return a handle.</summary>
    private async Task<string> StartCompiledAsync(int nodeIndex, string? seed, bool resume, string toolName)
    {
        if (!_scope.AllowNodeExecution)
            return Error($"{toolName} is disabled by host policy. The host must enable node execution via WithAllowNodeExecution(true).");
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;

        try
        {
            ExecutionCheckpoint? place = null;
            if (resume)
            {
                var store = _lastCheckpointStore ?? _scope.EffectiveCheckpointStore;
                place = await store.LoadAsync(CancellationToken.None);
                if (place is null)
                    return Error("There is no checkpoint to carry on from: nothing has been written yet. Run the workflow once (StartCompiledWorkflow) and stop it mid-way, then continue.");
            }

            var graphs = await WorkflowEngine.CompileAsync(node, CompileRole.Root);
            if (graphs.Count == 0) return Error("Compile produced no graphs from this start node.");
            _lastCompiledGraph = graphs[0];

            var run = new CompiledRun(NextHandle(), new ManualExecutionGate());
            try
            {
                run.Context = NewSession(seed, target: null, run);
            }
            catch
            {
                run.Dispose();
                throw;
            }

            lock (_runsGate) _runs[run.Handle] = run;
            run.Task = DriveAsync(graphs[0], run, place);

            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["handle"] = run.Handle,
                ["resumed"] = resume,
                ["message"] = resume
                    ? "Carrying on from the last checkpoint. Poll GetCompiledRunStatus with the handle."
                    : "Run started. Poll GetCompiledRunStatus with the handle.",
            }.ToJson();
        }
        catch (Exception ex)
        {
            return Error($"Run failed to start: {ex.Message}");
        }
    }

    /// <summary>The run itself, in the background. An exception the engine lets escape is a host contract that threw.</summary>
    private static async Task DriveAsync(CompiledGraph graph, CompiledRun run, ExecutionCheckpoint? place)
    {
        try
        {
            await new RuntimeEngine().RunAsync(graph, run.Context!, run.Cts.Token, place);
        }
        catch (Exception ex)
        {
            run.Escaped = ex;
        }
    }

    [Description("Lists every compiled run handle this scope still holds, with its running state and outcome. Use when you have lost a handle; GetCompiledRunStatus reports the details of one.")]
    private string ListCompiledRuns()
    {
        var arr = new VeloxJsonArray();
        lock (_runsGate)
        {
            foreach (var run in _runs.Values.OrderBy(r => r.Handle, StringComparer.OrdinalIgnoreCase))
            {
                arr.Add(new VeloxJsonObject
                {
                    ["handle"] = run.Handle,
                    ["isRunning"] = !run.Task.IsCompleted,
                    ["outcome"] = run.Context?.Outcome.ToString(),
                    ["failureCount"] = run.FailureCount,
                });
            }
        }
        return new VeloxJsonObject { ["status"] = "ok", ["count"] = arr.Count, ["runs"] = arr }.ToJson();
    }

    [Description("Retires every finished compiled run handle this scope holds, releasing the run's task and cancellation source. Running handles are left alone. Use after collecting a run's status if you do not intend to ask again.")]
    private string ClearFinishedRuns()
    {
        var removed = 0;
        lock (_runsGate)
        {
            foreach (var handle in _runs.Where(kv => kv.Value.Task.IsCompleted).Select(kv => kv.Key).ToList())
            {
                if (!_runs.TryGetValue(handle, out var run)) continue;
                _runs.Remove(handle);
                run.Dispose();
                removed++;
            }
        }
        return Ok($"Cleared {removed} finished compiled run(s).");
    }

    /// <summary>
    /// Cancels every compiled run this toolkit still holds and releases its run scope and cancellation source.
    /// Safe to call more than once.
    /// </summary>
    public void Dispose()
    {
        var runs = TakeRuns();
        foreach (var run in runs)
        {
            run.Cts.Cancel();
            run.Dispose();
        }
    }

    /// <summary>
    /// Cancels every compiled run, waits for it to end, then releases its run scope and cancellation source.
    /// </summary>
    /// <returns>A task that completes when every held run has ended.</returns>
    public async ValueTask DisposeAsync()
    {
        var runs = TakeRuns();
        foreach (var run in runs) run.Cts.Cancel();

        foreach (var run in runs)
        {
            try
            {
                await run.Task.ConfigureAwait(false);
            }
            catch
            {
                // 运行自己的异常已经记在 run.Escaped 上；释放路径不再重抛。
            }

            run.Dispose();
        }
    }

    private CompiledRun[] TakeRuns()
    {
        lock (_runsGate)
        {
            var runs = new CompiledRun[_runs.Count];
            _runs.Values.CopyTo(runs, 0);
            _runs.Clear();
            return runs;
        }
    }

    [Description("Reports on a run started by StartCompiledWorkflow / ContinueCompiledWorkflow: isRunning, runStatus, outcome (Completed / Cancelled / Failed — the precise reading, since runStatus shares 'Stopped' between a failure and a cancellation), isPaused, attempts, endedWithError, the final data, failures (the failures the run recorded, as records: phase / level / message / attempt / order), the last lines of the log, and logFile (an absolute path when the host sent the lines to a file — open it with your own file tool for the whole log). Also the way to learn a run has finished: a completed run's outcome stops being 'Unknown'. A payload over maxDataChars is split: data becomes {status:'truncated', dataOffset, maxChars, totalLength, hash, chunk, nextOffset} and you pass nextOffset back as dataOffset until nextOffset is null; concatenate the chunks in order to rebuild the canonical JSON, and compare hash if you suspect it changed. A finished run is retired only after its final data chunk has been delivered (or its data already fits); a run abandoned half-read stays listed until ClearFinishedRuns.")]
    private string GetCompiledRunStatus(
        [Description("The handle returned when the run was started.")] string handle,
        [Description("Maximum characters of the final data payload per reply. 0 = no cap.")] int maxDataChars = 16384,
        [Description("UTF-16 character offset into the canonical data payload. Default 0; pass the reply's nextOffset to continue.")] int dataOffset = 0)
    {
        if (dataOffset < 0) return Error("dataOffset must be 0 or greater.");
        if (maxDataChars < 0) return Error("maxDataChars must be 0 or greater (0 = no cap).");

        if (!TryGetRun(handle, out var run, out var error)) return error;

        var context = run.Context!;

        // 只读一次：这一次调用回答的是「结束了吗」，退休的也是同一件事。分两次读会给出自相矛盾的答案
        // —— 「还在跑」的回答配上一具已经被退休的句柄，再问就成了未知句柄。
        // 读任务而不是 context.IsRunning：后者是引擎在后台线程里才置起来的，抢在同一瞬会读到「没在跑」。
        var finished = run.Task.IsCompleted;
        var (data, dataComplete) = PagedRunData(context.Result, maxDataChars, dataOffset);
        var status = new VeloxJsonObject
        {
            ["status"] = "ok",
            ["handle"] = run.Handle,
            ["isRunning"] = !finished,
            ["runStatus"] = context.Status,
            ["outcome"] = context.Outcome.ToString(),
            ["isPaused"] = run.Gate.IsPaused,
            ["attempts"] = context.Attempt,
            ["endedWithError"] = context.EndedWithError,
            ["data"] = data,
            ["failureCount"] = run.FailureCount,
            ["failures"] = VeloxJsonValue.From(run.SnapshotFailures().Select(FailureJson)),
            ["logCount"] = context.Logs.Count,
            ["logs"] = LogTail(context.SnapshotLogs()),
            ["logFile"] = (context.LogWriter as TextWriterLogWriter)?.Path is { } path ? path : VeloxJsonValue.Null,
        };
        if (run.Escaped is { } escaped)
            status["escaped"] = escaped.Message;

        // 只有「结束且数据已完整交付」才退休：大载荷可能还差几块，先退休会让后面的块永远读不到。
        // 模型读了一半就放弃时，ClearFinishedRuns 仍然可以释放句柄。
        if (finished && dataComplete)
        {
            lock (_runsGate) _runs.Remove(run.Handle);
            run.Dispose();
        }
        return status.ToJson();
    }

    [Description("Holds a running compiled workflow at its next node boundary: the node being driven finishes, nothing new starts, and runStatus becomes 'Paused'. The same gate the host may have configured itself — this only fills in when the host left it unset. Idempotent. Nothing else about the run changes.")]
    private string PauseCompiledRun(
        [Description("The handle returned when the run was started.")] string handle)
    {
        if (!TryGetRun(handle, out var run, out var error)) return error;
        if (!RunsOnOurGate(run)) return GateNotOurs(run);

        run.Gate.Pause();
        return Ok($"Run '{run.Handle}' is held at its next node boundary (currently {run.Context!.Status}). Release it with ResumeCompiledRun.");
    }

    [Description("Lets a held compiled workflow go again from where it stopped. A no-op when it was not held.")]
    private string ResumeCompiledRun(
        [Description("The handle returned when the run was started.")] string handle)
    {
        if (!TryGetRun(handle, out var run, out var error)) return error;
        if (!RunsOnOurGate(run)) return GateNotOurs(run);

        run.Gate.Resume();
        return Ok($"Run '{run.Handle}' is going again (currently {run.Context!.Status}).");
    }

    [Description("Stops a running compiled workflow: the node being driven finishes, the run ends at that boundary with outcome Cancelled, and the checkpoint it left stays in the store the run wrote to — ContinueCompiledWorkflow can carry on from it. Different from PauseCompiledRun, which holds the run without ending it.")]
    private string StopCompiledRun(
        [Description("The handle returned when the run was started.")] string handle)
    {
        if (!TryGetRun(handle, out var run, out var error)) return error;

        run.Cts.Cancel();
        return Ok($"Run '{run.Handle}' was asked to stop; it ends at the current node boundary.");
    }

    /// <summary>Shared chain-run body for the two compile roles (RunCompiledWorkflow = Root, GetNodeResult = Terminal).</summary>
    private async Task<string> RunCompiledRoleAsync(
        int nodeIndex, CompileRole role, string toolName, string? seed, int? timeoutMs, CancellationToken ct)
    {
        if (!_scope.AllowNodeExecution)
            return Error($"{toolName} is disabled by host policy. The host must enable node execution via WithAllowNodeExecution(true).");
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;

        try
        {
            var graphs = await WorkflowEngine.CompileAsync(node, role);
            if (graphs.Count == 0)
                return Error(role == CompileRole.Terminal
                    ? "Compile produced no graph for this terminal node."
                    : "Compile produced no graphs from this start node.");
            _lastCompiledGraph = graphs[0];

            // The same session a background run gets — the scope's log writer, the host's configuration, the
            // checkpoint place, the failure records — apart from a gate, which this entry has no use for: it waits
            // for the end, so there is nothing to hold.
            using var run = new CompiledRun(NextHandle(), new ManualExecutionGate());
            var context = NewSession(seed, role == CompileRole.Terminal ? node : null, run);
            using var timeoutCts = timeoutMs is int ms && ms > 0
                ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                : null;
            timeoutCts?.CancelAfter(timeoutMs!.Value);
            try
            {
                await new RuntimeEngine().RunAsync(graphs[0], context, timeoutCts?.Token ?? ct);
            }
            catch (OperationCanceledException) when (timeoutCts is { IsCancellationRequested: true } && !ct.IsCancellationRequested)
            {
                return Error($"{toolName} timed out after {timeoutMs} ms.");
            }

            // The engine reports a cancelled run as a normal outcome rather than throwing, so the timeout has
            // to be recognised here too — otherwise a timed-out run answers "ok, Cancelled", which reads as a
            // finished run the caller chose to stop.
            if (timeoutCts is { IsCancellationRequested: true } && !ct.IsCancellationRequested)
                return Error($"{toolName} timed out after {timeoutMs} ms.");

            // Forward-consistent semantics: a Terminal run only reports a result when the target node was
            // actually driven. If a router on its cone decided on a sibling branch, the target is simply not
            // reached and no value is fabricated.
            if (role == CompileRole.Terminal && !context.TargetReached)
            {
                return Error(
                    $"Target node '{node.GetType().Name}' (id {GetComponentId(node)}) was NOT reached in this run: " +
                    "the router selected a branch that does not lead to it, so its condition was not satisfied. " +
                    "No result was produced.");
            }

            var outcome = new VeloxJsonObject
            {
                ["status"] = "ok",
                ["role"] = role.ToString(),
                ["runStatus"] = context.Status,
                // How it ended, precisely: Status has to share "Stopped" between a failure and a cancellation.
                ["outcome"] = context.Outcome.ToString(),
                ["endedWithError"] = context.EndedWithError,
                ["attempts"] = context.Attempt,
                ["data"] = DataJson(context.Result),
                // The same failures the log carries, as records: phase / level / message / attempt / order.
                ["failures"] = VeloxJsonValue.From(run.SnapshotFailures().Select(FailureJson)),
                ["logCount"] = context.Logs.Count,
                ["logs"] = LogTail(context.Logs),
                // Present only when the host sent the lines to a file; an absolute path the model can open itself.
                ["logFile"] = (context.LogWriter as TextWriterLogWriter)?.Path is { } path ? path : VeloxJsonValue.Null,
            };
            // targetReached is meaningful only for Terminal (result) runs; a Root chain run has no target.
            if (role == CompileRole.Terminal)
                outcome["targetReached"] = context.TargetReached;
            return outcome.ToJson();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Error("Run was cancelled.");
        }
        catch (Exception ex)
        {
            return Error($"Run failed: {ex.Message}");
        }
    }
}
