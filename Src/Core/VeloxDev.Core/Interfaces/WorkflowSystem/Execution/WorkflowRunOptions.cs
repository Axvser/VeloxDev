using System;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>Per-run execution policy for <see cref="RuntimeEngine.RunAsync(CompiledGraph, IRuntimeContext, CancellationToken, ExecutionCheckpoint?)"/>.</summary>
/// <remarks>
/// <para>
/// These options only affect the run they are passed to. Omitting them (or passing <c>null</c>) selects the
/// default <see cref="ExecutionThreading.Inline"/>, so existing callers keep their behavior.
/// </para>
/// <para>
/// With <see cref="ExecutionThreading.ThreadPool"/> the framework may run node bodies concurrently on the pool.
/// The node author owns thread safety and UI marshalling; the framework does not inspect, mark or gate nodes.
/// </para>
/// </remarks>
public sealed class WorkflowRunOptions
{
    /// <summary>How node bodies are scheduled; defaults to <see cref="ExecutionThreading.Inline"/>.</summary>
    public ExecutionThreading Threading { get; init; } = ExecutionThreading.Inline;

    /// <summary>
    /// The most node bodies that may run at once, for both the executor's batches and the thread-pool scheduler.
    /// <c>null</c> falls back to the session's <c>MaxParallelBranches</c> and then to no batch cap (thread pool:
    /// <see cref="Environment.ProcessorCount"/>). When both this and the session cap are set, the smaller value wins.
    /// </summary>
    /// <remarks>
    /// The cap applies to a fan-out batch in <see cref="ExecutionThreading.Inline"/> too: a value of one serialises
    /// the group instead of interleaving its branches.
    /// </remarks>
    public int? MaxParallelBranches { get; init; }
}
