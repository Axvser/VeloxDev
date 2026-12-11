using System;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>Convenience values that are not naturally resolved by type alone.</summary>
public sealed class RuntimeOptions
{
    /// <summary>Fan-out branch cap; <c>null</c> keeps the context value.</summary>
    public int? MaxParallelBranches { get; set; }

    /// <summary>Whole-run bound; <c>null</c> keeps the context value.</summary>
    public TimeSpan? RunTimeout { get; set; }

    /// <summary>Per-node fallback bound; <c>null</c> keeps the context value.</summary>
    public TimeSpan? NodeTimeout { get; set; }

    /// <summary>Per-node timeout policy.</summary>
    public INodeTimeoutPolicy? NodeTimeoutPolicy { get; set; }

    /// <summary>
    /// Bound for one compensating drive; <c>null</c> keeps the context value and lets it compensate with no
    /// additional bound. This is the DI-reachable form of <c>IRuntimeServices.CompensationTimeout</c>.
    /// </summary>
    public TimeSpan? CompensationTimeout { get; set; }

    /// <summary>Log writer, when the host wants a file or another sink.</summary>
    public ILogWriter? LogWriter { get; set; }

    /// <summary>Bounded in-memory log cap; <c>null</c> keeps every line.</summary>
    public int? MaxRetainedLogs { get; set; }

    /// <summary>Host fallback when a failing node has no redirect contract.</summary>
    public Func<IRuntimeContext, INodeComponent, INodeComponent?>? HostRedirect { get; set; }
}
