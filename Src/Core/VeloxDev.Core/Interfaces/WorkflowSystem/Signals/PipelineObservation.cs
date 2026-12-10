using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>One pipeline event delivered to component and DI observers.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="Phase">The phase it happened in.</param>
/// <param name="Sequence">A monotonic sequence number within the compile or run.</param>
/// <param name="Timestamp">When the event was created.</param>
public abstract record PipelineObservation(
    PipelineObservationKind Kind,
    EngineSignalPhase Phase,
    long Sequence,
    DateTimeOffset Timestamp);