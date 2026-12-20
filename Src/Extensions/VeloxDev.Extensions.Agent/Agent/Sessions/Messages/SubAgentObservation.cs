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

/// <summary>A sub-agent lifecycle observation.</summary>
/// <param name="Id">The sub-agent row id.</param>
/// <param name="ParentId">The parent row id, or <c>null</c> for a root scope.</param>
/// <param name="Task">The task text the sub-agent was given.</param>
/// <param name="State">Current state: spawned / completed / failed / cancelled.</param>
/// <param name="Depth">The child depth.</param>
public sealed record SubAgentObservation(
    string Id,
    string? ParentId,
    string Task,
    SubAgentObservationState State,
    int Depth);
