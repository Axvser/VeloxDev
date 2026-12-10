using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>Carries a pipeline observation to the component it addresses.</summary>
public sealed class PipelineObservedSignal : IEngineSignal
{
    /// <summary>Wraps one observation.</summary>
    /// <param name="observation">The observation to deliver.</param>
    /// <exception cref="ArgumentNullException"><paramref name="observation"/> is <see langword="null"/>.</exception>
    public PipelineObservedSignal(PipelineObservation observation)
    {
        Observation = observation ?? throw new ArgumentNullException(nameof(observation));
    }

    /// <summary>The observation being delivered.</summary>
    public PipelineObservation Observation { get; }

    /// <inheritdoc />
    public EngineSignalKind Kind => EngineSignalKind.PipelineObserved;

    /// <inheritdoc />
    public EngineSignalPhase Phase => Observation.Phase;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.EngineToComponent;
}