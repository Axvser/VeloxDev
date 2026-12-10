namespace VeloxDev.WorkflowSystem;

/// <summary>Every event the compile and execution pipeline can report.</summary>
/// <remarks>
/// Component-addressed kinds are delivered through <see cref="IEngineSignalPort"/>; the rest are
/// DI-only. The generator emits a partial only for component-addressed kinds.
/// </remarks>
public enum PipelineObservationKind
{
    // Compile / analysis / plan.
    CompilePipelineStarting,
    CompilePipelineStarted,
    CompilePipelineCompleted,
    CompilePipelineFailed,
    CompilePipelineCancelled,
    GraphAnalysisStarting,
    GraphAnalysisCompleted,
    GraphAnalysisFailed,
    GraphShapeViolation,
    PlanCompilationStarting,
    PlanCompilationCompleted,
    PlanCompilationFailed,
    NodeCompiled,
    NodeCompileSkipped,
    NodeJoinRegistered,
    ChainCompiled,
    BranchCompiled,
    ParallelCompiled,
    EdgePruned,
    RouteKeyResolved,
    EntryPointRegistered,
    EntryPointOpened,
    EntryPointClosed,

    // Run lifecycle.
    RunStarting,
    RunStarted,
    RunPausing,
    RunPaused,
    RunResuming,
    RunResumed,
    RunCompleting,
    RunCompleted,
    RunFailed,
    RunCancelled,
    RunTimedOut,
    RunRedirecting,
    RunResumedFromCheckpoint,
    RunCompensationStarting,
    RunCompensationStarted,
    RunCompensationCompleted,
    RunCompensationFailed,

    // Node lifecycle.
    NodeScheduling,
    NodeScheduled,
    NodeStarted,
    NodeSucceeded,
    NodeFailed,
    NodeRetried,
    NodeSkipped,
    NodeTimedOut,
    NodeCancelled,
    NodeInputAggregated,
    NodeOutputRegistered,
    NodeIdempotencyKeyAssigned,
    NodeStatusChanged,
    NodeTargetReached,
    NodeCompensating,
    NodeCompensated,
    NodeCompensationFailed,

    // Segments and branches.
    ChainStarted,
    ChainCompleted,
    BranchStarting,
    BranchStarted,
    BranchCompleted,
    BranchSkipped,
    ParallelGroupStarting,
    ParallelGroupStarted,
    ParallelGroupCompleted,
    ParallelGroupFailed,
    DagNodeReady,
    DagJoinSatisfied,
    DagNodeSkipped,
    DagLoopIterationStarted,
    DagLoopIterationCompleted,

    // Redirect.
    RedirectRequested,
    RedirectAccepted,
    RedirectRejected,
    RedirectLimitExceeded,

    // Checkpoint.
    CheckpointSaving,
    CheckpointSaved,
    CheckpointSaveFailed,
    CheckpointLoaded,
    CheckpointRestored,
    CheckpointShapeMismatch,
    CheckpointRekeyed,

    // Gate and cancellation.
    GateClosed,
    GateOpened,
    CancellationRequested,
    CancellationObserved,

    // Errors and logs.
    LogWritten,
    LogWriteFailed,
    ErrorSinkReported,
    DiagnosticReported,
    RuntimeReported,

    // Data and state.
    SharedVariableSet,
    SharedVariableRead,
    OutputsReset,
    RunStatusChanged,
}