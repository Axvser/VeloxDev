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
    /// The most node bodies that may run at once under <see cref="ExecutionThreading.ThreadPool"/>.
    /// <c>null</c> falls back to the session's <c>MaxParallelBranches</c> and then to
    /// <see cref="Environment.ProcessorCount"/>.
    /// </summary>
    public int? MaxParallelBranches { get; init; }
}
