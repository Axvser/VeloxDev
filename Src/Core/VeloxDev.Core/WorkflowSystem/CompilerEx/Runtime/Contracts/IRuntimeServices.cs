using System;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>
/// The optional host services a run can consume: pause gate, observation, retry, failure records, compensation,
/// checkpointing, fan-out limits, redirect fallback and timeouts. The engine resolves this interface from the
/// run context; a context that does not implement it still runs the linear contract with no optional behaviour.
/// </summary>
public interface IRuntimeServices
{
    /// <summary>Where the run pauses between nodes; <c>null</c> means it never pauses.</summary>
    IExecutionGate? ExecutionGate { get; }

    /// <summary>Watches what the run does; <c>null</c> observes nothing.</summary>
    IExecutionObserver? Observer { get; }

    /// <summary>Decides whether a node that threw gets another go; <c>null</c> means it does not.</summary>
    INodeRetryPolicy? RetryPolicy { get; }

    /// <summary>Receives every failure the run records; <c>null</c> leaves them in the log only.</summary>
    IExecutionErrorSink? ErrorSink { get; }

    /// <summary>
    /// Receives the nodes a run that ends failed, cancelled or timed out already drove, except nodes that carry their
    /// own <see cref="VeloxDev.WorkflowSystem.ICompensator"/>; <c>null</c> tells nobody.
    /// </summary>
    IExecutionCompensation? Compensation { get; }

    /// <summary>Where the run's place is kept; <c>null</c> keeps no place.</summary>
    IExecutionCheckpointStore? CheckpointStore { get; }

    /// <summary>How many fan-out branches may be in flight at once; <c>null</c> means no cap.</summary>
    int? MaxParallelBranches { get; }

    /// <summary>A run-scoped join policy override; <c>null</c> uses the plan's inferred kind.</summary>
    IJoinPolicy? JoinPolicy { get; }

    /// <summary>A run-scoped loop policy override; <c>null</c> uses the region's kind and cap.</summary>
    ILoopPolicy? LoopPolicy { get; }

    /// <summary>A bound for one compensator call; <c>null</c> means no per-call bound.</summary>
    TimeSpan? CompensationTimeout { get; }

    /// <summary>Asked where to go when a failing node has no redirect contract; <c>null</c> ends the flow.</summary>
    Func<IRuntimeContext, INodeComponent, INodeComponent?>? HostRedirect { get; }

    /// <summary>Whether the run should build log lines at all.</summary>
    bool LogsEnabled { get; }

    /// <summary>A bound for the whole run, or <c>null</c> when it has none.</summary>
    TimeSpan? RunTimeout { get; }

    /// <summary>A fallback bound for every node drive, or <c>null</c> when none.</summary>
    TimeSpan? NodeTimeout { get; }

    /// <summary>A per-node bound that takes precedence over <see cref="NodeTimeout"/>.</summary>
    INodeTimeoutPolicy? NodeTimeoutPolicy { get; }
}
