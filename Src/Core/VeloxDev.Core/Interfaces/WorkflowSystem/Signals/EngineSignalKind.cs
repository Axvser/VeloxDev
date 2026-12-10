namespace VeloxDev.WorkflowSystem;

/// <summary>The diagnostic identity of an engine signal.</summary>
/// <remarks>
/// The concrete signal type carries the payload; this enum exists for diagnostics, manifests and filtering.
/// Observation kinds live in <see cref="PipelineObservationKind"/> and are carried by
/// <see cref="PipelineObservedSignal"/>.
/// </remarks>
public enum EngineSignalKind
{
    /// <summary>Compile-time router table query.</summary>
    ProvideRouterContext = 0,

    /// <summary>Compile-time route key query.</summary>
    CompileResolveRouteKey = 1,

    /// <summary>Compile-time edge validation query.</summary>
    CompileValidateEdge = 2,

    /// <summary>Runtime node invocation.</summary>
    Receive = 3,

    /// <summary>Runtime route key query for a dynamic branch.</summary>
    RuntimeResolveRouteKey = 4,

    /// <summary>Runtime edge validation query.</summary>
    RuntimeValidateEdge = 5,

    /// <summary>Runtime redirect decision query.</summary>
    ResolveRedirect = 6,

    /// <summary>A pipeline observation.</summary>
    PipelineObserved = 7,

    /// <summary>Compile-time diagnostic reported by a component.</summary>
    CompileDiagnostic = 8,

    /// <summary>Runtime log, warning or error reported by a component.</summary>
    RuntimeReport = 9,

    /// <summary>Runtime redirect request published by a component.</summary>
    RedirectRequested = 10,

    /// <summary>Runtime advisory status report published by a component.</summary>
    NodeStatusReport = 11,

    /// <summary>Runtime advisory progress report published by a component.</summary>
    NodeProgressReport = 12,

    /// <summary>Compile-time join policy query for a join node.</summary>
    ProvideJoinPolicy = 13,

    /// <summary>Compile-time loop policy query for a loop header.</summary>
    ProvideLoopPolicy = 14,
}