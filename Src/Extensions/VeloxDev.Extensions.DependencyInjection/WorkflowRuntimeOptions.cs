using System;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection;

/// <summary>Convenience values that are not naturally resolved by type alone.</summary>
public sealed class WorkflowRuntimeOptions
{
    /// <summary>Fan-out branch cap; <c>null</c> keeps the context value.</summary>
    public int? MaxParallelBranches { get; set; }

    /// <summary>Whole-run bound; <c>null</c> keeps the context value.</summary>
    public TimeSpan? RunTimeout { get; set; }

    /// <summary>Per-node fallback bound; <c>null</c> keeps the context value.</summary>
    public TimeSpan? NodeTimeout { get; set; }

    /// <summary>Per-node timeout policy.</summary>
    public INodeTimeoutPolicy? NodeTimeoutPolicy { get; set; }

    /// <summary>Log writer, when the host wants a file or another sink.</summary>
    public ILogWriter? LogWriter { get; set; }

    /// <summary>Bounded in-memory log cap; <c>null</c> keeps every line.</summary>
    public int? MaxRetainedLogs { get; set; }

    /// <summary>Host fallback when a failing node has no redirect contract.</summary>
    public Func<IRuntimeContext, INodeComponent, INodeComponent?>? HostRedirect { get; set; }
}
