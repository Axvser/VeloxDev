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
    // ────────────────────────── Bulk Operations ──────────────────────────

    [Description("Executes ReceiveCommand on multiple nodes, waiting for each to complete. Accepts a parameter shared by all nodes and a per-node timeout. Requires host node-execution enablement.")]
    private async Task<string> ExecuteNodes(
        [Description("JSON array of node indices, e.g. [0,1,2].")] string nodeIndicesJson,
        [Description("Optional parameter passed to each ReceiveCommand (becomes the node's single input arrival).")] string? parameter = null,
        [Description("Optional per-node timeout in milliseconds. Omit to wait indefinitely.")] int? timeoutMs = null,
        [Description("How to interpret 'parameter': auto (default) parses valid JSON into a structured object/array/scalar and keeps non-JSON as a string; json requires valid JSON and rejects invalid text; text always passes the raw string.")] string parameterMode = "auto",
        CancellationToken cancellationToken = default)
    {
        if (!_scope.AllowNodeExecution)
            return Error("ExecuteNodes is disabled by host policy. The host must enable node execution via Config.AllowNodeExecution.");
        int[] indices;
        try { indices = [.. ((VeloxJsonArray)VeloxJsonValue.Parse(nodeIndicesJson)).Select(t => ((VeloxJsonScalar)t).AsInt32())]; }
        catch (Exception ex) { return Error($"Invalid JSON array: {ex.Message}"); }
        if (!TryResolveNodeParameter(parameter, parameterMode, out var nodeInput, out var parameterError))
            return Error(parameterError);

        int completed = 0;
        var errors = new VeloxJsonArray();
        foreach (var idx in indices)
        {
            if (idx < 0 || idx >= Tree.Nodes.Count)
            {
                errors.Add($"Index {idx} out of range.");
                continue;
            }
            try
            {
                await WaitForCommandAsync(Tree.Nodes[idx].ReceiveCommand,
                    new TaskContext(NodeInput.Single(new InputArrival(value: nodeInput))), cancellationToken, timeoutMs);
                completed++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"Node {idx}: {ex.Message}");
            }
        }

        if (errors.Count > 0 && completed == 0)
            throw new AgentToolException(
                AgentToolErrorCodes.Failed,
                $"ExecuteNodes: none of the {indices.Length} node(s) completed.",
                new Dictionary<string, object?>
                {
                    ["total"] = indices.Length,
                    ["completed"] = 0,
                    ["failed"] = errors.Count,
                    ["errors"] = errors,
                });

        var result = new VeloxJsonObject
        {
            ["status"] = errors.Count == 0 ? "ok" : "partial",
            ["total"] = indices.Length,
            ["completed"] = completed,
            ["failed"] = errors.Count,
        };
        if (errors.Count > 0) result["errors"] = errors;
        return result.ToJson();
    }

    // ────────────────────────── Compiled runs the Agent holds ──────────────────────────
    // RunCompiledWorkflow waits for the end; a run the Agent must be able to hold, let go or stop cannot. So a
    // second entry starts one and returns a handle, and these tools act on it. One registry per toolkit, i.e. per
    // scope — a handle means nothing outside the scope that started it.



    private readonly Dictionary<string, CompiledRun> _runs = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _runsGate = new();
    private int _runCounter;

    // ContinueCompiledWorkflow 没有句柄参数，「上一次运行留下的位置」只能按最近一次会话的存储找。
    // 宿主可以在 SetSessionConfiguration 里换掉 context.CheckpointStore；这时 scope 的默认存储里没有东西可读。
    private IExecutionCheckpointStore? _lastCheckpointStore;

    private string NextHandle() => $"run-{Interlocked.Increment(ref _runCounter)}";

    // 工具操作的门必须就是引擎在等的那把。宿主配了一把我们驱动不了的门时（`DelegateExecutionGate` 之类），
    // 暂停会作用在一把没人等的门上 —— 报 ok 却什么都没停住，比报错更糟，所以这里明说。
    private static bool RunsOnOurGate(CompiledRun run)
        => ReferenceEquals(run.Context?.ExecutionGate, run.Gate);

    private static string GateNotOurs(CompiledRun run)
        => Error($"Run '{run.Handle}' is held by an execution gate this tool cannot drive — the host brought its own. " +
                 "Pause and resume it through the host's controls; StopCompiledRun still works.");

    // 取消会话对应的后台运行：宿主没拿到句柄时，按它配置过的 RuntimeContext 找回 run。
    internal bool TryStopRun(IRuntimeContext context)
    {
        lock (_runsGate)
        {
            foreach (var run in _runs.Values)
            {
                if (!ReferenceEquals(run.Context, context)) continue;
                run.Cts.Cancel();
                return true;
            }
        }

        return false;
    }

    private bool TryGetRun(string handle, out CompiledRun run, out string error)
    {
        lock (_runsGate)
        {
            if (_runs.TryGetValue(handle, out var found))
            {
                run = found;
                error = string.Empty;
                return true;
            }
        }
        run = null!;
        error = Error($"Unknown run handle '{handle}'. Handles come from StartCompiledWorkflow / ContinueCompiledWorkflow and belong to one scope; list the run you started rather than inventing one.");
        return false;
    }

    /// <summary>
    /// The session a compiled run uses. The order is the contract: the scope's own settings first, then whatever
    /// the host registered with <c>SetSessionConfiguration</c>, then the two things these tools need — and each
    /// of those only fills in what is still unset, so a capability the host configured is never overwritten.
    /// </summary>
    private RuntimeContext NewSession(object? seed, INodeComponent? target, CompiledRun run)
    {
        // 从树的 graph scope 建 run scope：RuntimeServices 里的门、观察者、重试、错误汇、补偿、检查点和
        // RuntimeOptions 由 WorkflowRunContext 统一搬进上下文；未绑定容器时仍是裸上下文。
        var session = WorkflowRunContext.Create(_scope.Tree);
        run.Scope = session;
        var context = session.Context;

        try
        {
            context.Seed = seed;
            context.Target = target;
            // scope 的显式 LogWriter 优先；没有时保留 run scope 提供的那一个。
            if (_scope.LogWriter is { } writer) context.LogWriter = writer;

            _scope.SessionConfiguration?.Invoke(context);

            // PauseCompiledRun / ResumeCompiledRun 操作的是 run.Gate，所以 run.Gate 必须**就是引擎在等的那把**。
            // 宿主自己的设置在上一行刚跑完：它带了门时，`??=` 会让我们的门整个用不上 ——
            // 两个工具照样报 ok、`isPaused` 也如实反映那把没人等的门，**而运行根本没被停住**。
            if (context.ExecutionGate is ManualExecutionGate hostGate)
            {
                run.Gate = hostGate;                                             // 宿主自带：接过来，工具才操作得动
            }
            else
            {
                context.ExecutionGate ??= run.Gate;                              // 宿主没给：用我们的
            }

            context.CheckpointStore ??= _scope.EffectiveCheckpointStore;          // so ContinueCompiledWorkflow has a place to read
            _lastCheckpointStore = context.CheckpointStore;                      // the host may have replaced it above
            context.ErrorSink = new RecordingErrorSink(run, context.ErrorSink);
            context.Observer = new DirtyMarkingExecutionObserver(context.Observer, MarkTreeDirty);
            return context;
        }
        catch
        {
            run.Scope = null;
            session.Dispose();
            throw;
        }
    }

    /// <summary>Compiled nodes this run did not drive, with whether they were pruned or skipped by a branch.</summary>
    private VeloxJsonArray SkippedNodesJson(CompiledGraph graph, RuntimeContext context)
    {
        var driven = ((IRuntimeState)context).CompletedThisRun;
        var skipped = new VeloxJsonArray();
        for (var i = 0; i < Tree.Nodes.Count; i++)
        {
            var node = Tree.Nodes[i];
            var wasDriven = false;
            for (var j = 0; j < driven.Count; j++)
            {
                if (ReferenceEquals(driven[j].Node, node)) { wasDriven = true; break; }
            }
            if (wasDriven) continue;

            var compiled = graph.TryGetNodePlan(node, out var plan);
            var reason = compiled && plan is { Order: >= 0 }
                ? "branch-not-selected"
                : "pruned";
            skipped.Add(new VeloxJsonObject
            {
                ["i"] = i,
                ["id"] = GetComponentId(node),
                ["t"] = node.GetType().Name,
                ["reason"] = reason,
            });
        }
        return skipped;
    }

    private static VeloxJsonObject FailureJson(ExecutionError failure) => new()
    {
        ["phase"] = failure.Phase.ToString(),
        ["level"] = failure.Level.ToString(),
        ["message"] = failure.Message,
        ["error"] = failure.Error?.Message is { } message ? message : VeloxJsonValue.Null,
        ["attempt"] = failure.Attempt,
        ["order"] = failure.Order,
    };

    /// <summary>Default number of most recent log entries returned by compiled-run tools.</summary>
    internal const int DefaultRunLogEntries = 40;

    /// <summary>
    /// Returns the newest log entries within the requested entry and character budgets. maxLogEntries = 0 means
    /// all entries; maxLogChars = 0 means no character cap. If the character budget cuts the newest line, that
    /// line is truncated with an ellipsis; older lines that no longer fit are omitted.
    /// </summary>
    private static (VeloxJsonArray Logs, bool Truncated) LogTail(
        IEnumerable<string> lines, int maxLogEntries, int maxLogChars)
    {
        var all = lines.ToList();
        var take = maxLogEntries <= 0 ? all.Count : Math.Min(maxLogEntries, all.Count);
        var start = all.Count - take;
        var kept = new List<string>();
        var used = 0;
        var truncated = start > 0;
        for (var i = all.Count - 1; i >= start; i--)
        {
            var line = all[i] ?? string.Empty;
            if (maxLogChars > 0)
            {
                var remaining = maxLogChars - used;
                if (remaining <= 0) { truncated = true; break; }
                if (line.Length > remaining)
                {
                    if (kept.Count == 0)
                    {
                        var keep = Math.Max(0, remaining - 1);
                        kept.Add(line.Substring(0, keep) + "…");
                    }
                    truncated = true;
                    break;
                }
                used += line.Length;
            }
            kept.Add(line);
        }
        kept.Reverse();
        var tail = new VeloxJsonArray();
        foreach (var line in kept) tail.Add(line);
        return (tail, truncated);
    }
}
