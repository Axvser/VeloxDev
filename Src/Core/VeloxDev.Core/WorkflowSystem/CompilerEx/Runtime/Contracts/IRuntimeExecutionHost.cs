using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The optional execution-implementation overrides a session can supply: the node driver, an explicit plan executor,
/// token bounds, the signal port/publisher and the observation sinks. The built-in session implements it; a custom
/// <see cref="IRuntimeContext"/> that does not implement it runs with the defaults.
/// </summary>
/// <remarks>
/// Separate from <see cref="IRuntimeServices"/> on purpose: those are host policies the engine reads, while these
/// replace engine machinery. Keeping them here lets the executor work against a public contract instead of downcasting
/// to the concrete session.
/// </remarks>
public interface IRuntimeExecutionHost
{
    /// <summary>The node driver; <c>null</c> uses <see cref="DefaultNodeDriver"/>.</summary>
    INodeDriver? NodeDriver { get; }

    /// <summary>An explicit plan executor; <c>null</c> lets the runtime construct the default one.</summary>
    IPlanExecutor? PlanExecutor { get; }

    /// <summary>The token bounds a cyclic run applies; <c>null</c> uses the defaults.</summary>
    TokenGraphOptions? TokenOptions { get; }

    /// <summary>The port the engine uses to address nodes; <c>null</c> uses <see cref="DefaultEngineSignalPort"/>.</summary>
    IEngineSignalPort? SignalPort { get; }

    /// <summary>The publisher nodes use for source signals; <c>null</c> uses the no-op publisher.</summary>
    IEngineSignalPublisher? SignalPublisher { get; }

    /// <summary>The DI observation sinks; <c>null</c> or empty observes through components only.</summary>
    IReadOnlyList<IPipelineObservationSink>? ObservationSinks { get; }
}
