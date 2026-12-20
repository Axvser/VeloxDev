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

/// <summary>The lifecycle point a <see cref="SubAgentObservation"/> reports.</summary>
public enum SubAgentObservationState
{
    /// <summary>The child was queued.</summary>
    Spawned,

    /// <summary>The child returned a result.</summary>
    Completed,

    /// <summary>The child failed.</summary>
    Failed,

    /// <summary>The child was cancelled.</summary>
    Cancelled,
}
