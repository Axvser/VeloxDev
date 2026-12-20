using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Sessions;

/// <summary>Observes sub-agent lifecycle.</summary>
public interface ISubAgentObserver
{
    /// <summary>Receives one lifecycle observation.</summary>
    ValueTask OnEventAsync(SubAgentObservation observation, CancellationToken cancellationToken);
}
