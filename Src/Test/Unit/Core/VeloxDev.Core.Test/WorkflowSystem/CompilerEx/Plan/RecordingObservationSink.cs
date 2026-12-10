using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>Collects every pipeline observation a general run publishes.</summary>
internal sealed class RecordingObservationSink : IPipelineObservationSink
{
    private readonly object _gate = new();
    private readonly List<PipelineObservation> _observations = [];

    public IReadOnlyList<PipelineObservation> Observations
    {
        get { lock (_gate) return _observations.ToArray(); }
    }

    public Task OnObservedAsync(PipelineObservation observation, CancellationToken cancellationToken)
    {
        lock (_gate) _observations.Add(observation);
        return Task.CompletedTask;
    }

    public bool Has(PipelineObservationKind kind)
    {
        foreach (var observation in Observations)
            if (observation.Kind == kind) return true;
        return false;
    }

    public int CountOf(PipelineObservationKind kind)
    {
        var count = 0;
        foreach (var observation in Observations)
            if (observation.Kind == kind) count++;
        return count;
    }
}
