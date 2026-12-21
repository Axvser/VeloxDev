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

internal sealed class CompiledRun(string handle, ManualExecutionGate gate) : IDisposable
{
    public string Handle { get; } = handle;

    /// <summary>
    /// The run scope this session was built from, or <see langword="null"/> when the tree had no container.
    /// Disposing the run releases it exactly once; the engine reads services from the context while running.
    /// </summary>
    public WorkflowRunContext? Scope { get; set; }
    /// <summary>
    /// The gate the engine is actually waiting on. Settled once the session is built: a host that brings its
    /// own is adopted, so that pausing the run pauses the gate the run is parked on.
    /// </summary>
    public ManualExecutionGate Gate { get; set; } = gate;
    public RuntimeContext? Context { get; set; }

    /// <summary>The graph this run was compiled from, used to report compiled nodes that were not driven.</summary>
    public CompiledGraph? Graph { get; set; }
    public CancellationTokenSource Cts { get; } = new();
    public Task Task { get; set; } = Task.CompletedTask;

    // 引擎在跑的同时 `GetCompiledRunStatus` 会来读这份记录：`List<T>` 两边都用就会互相踩
    // （枚举中被 Append 会抛 "Collection was modified"）。写与读都从这把锁过。
    private readonly object _failuresGate = new();
    private readonly List<ExecutionError> _failures = [];

    /// <summary>What the run recorded, as records — the same failures the session logged, as data.</summary>
    public void AddFailure(ExecutionError error)
    {
        lock (_failuresGate) _failures.Add(error);
    }

    /// <summary>How many failures the run has recorded so far.</summary>
    public int FailureCount
    {
        get { lock (_failuresGate) return _failures.Count; }
    }

    /// <summary>A point-in-time copy of the recorded failures, safe to enumerate while the run is recording.</summary>
    public ExecutionError[] SnapshotFailures()
    {
        lock (_failuresGate) return [.. _failures];
    }

    /// <summary>Set only when the engine itself let an exception escape — a host contract that threw.</summary>
    public Exception? Escaped { get; set; }

    /// <summary>Releases the run scope and the cancellation source. Safe to call more than once.</summary>
    public void Dispose()
    {
        Scope?.Dispose();
        Scope = null;
        Cts.Dispose();
    }
}
