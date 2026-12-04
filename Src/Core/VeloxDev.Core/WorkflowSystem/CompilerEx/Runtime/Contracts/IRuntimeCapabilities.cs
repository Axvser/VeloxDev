using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// Optional host capabilities the runtime engine reads from a session. Implement this alongside
/// <see cref="IRuntimeContext"/> to opt into the pause gate, observer, retry, error sink, compensation,
/// checkpointing and the other host hooks.
/// </summary>
/// <remarks>
/// These members stay off <see cref="IRuntimeContext"/> so an existing external implementation of that contract
/// keeps compiling. The engine resolves this interface from the context; a context that does not implement it
/// still runs the linear contract and simply has no optional behaviour.
/// </remarks>
public interface IRuntimeCapabilities
{
    /// <summary>Where the run pauses between nodes; <c>null</c> means it never pauses.</summary>
    IExecutionGate? ExecutionGate { get; }

    /// <summary>Watches what the run does; <c>null</c> observes nothing.</summary>
    IExecutionObserver? Observer { get; }

    /// <summary>Decides whether a node that threw gets another go; <c>null</c> means it does not.</summary>
    INodeRetryPolicy? RetryPolicy { get; }

    /// <summary>Receives every failure the run records; <c>null</c> leaves them in the log only.</summary>
    IExecutionErrorSink? ErrorSink { get; }

    /// <summary>Receives the nodes a run that ends badly already drove; <c>null</c> tells nobody.</summary>
    IExecutionCompensation? Compensation { get; }

    /// <summary>Where the run's place is kept; <c>null</c> keeps no place.</summary>
    IExecutionCheckpointStore? CheckpointStore { get; }

    /// <summary>How many fan-out branches may be in flight at once; <c>null</c> means no cap.</summary>
    int? MaxParallelBranches { get; }

    /// <summary>Asked where to go when a failing node has no redirect contract; <c>null</c> lets it end the flow.</summary>
    Func<IRuntimeContext, INodeComponent, INodeComponent?>? HostRedirect { get; }

    /// <summary>Whether the run should build log lines at all.</summary>
    bool LogsEnabled { get; }

    /// <summary>The run this session belongs to, or <c>null</c> before the engine assigns one.</summary>
    string? RunId { get; set; }

    /// <summary>How the run ended; <see cref="RunOutcome.Unknown"/> until it ends.</summary>
    RunOutcome Outcome { get; set; }
}
