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

/// <summary>Observes every session message; cannot change it.</summary>
public interface IAgentSessionObserver
{
    /// <summary>Receives one message in order.</summary>
    ValueTask OnMessageAsync(AgentSessionContext session, AgentSessionMessage message, CancellationToken cancellationToken);
}
