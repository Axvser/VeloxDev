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

/// <summary>Structured audit stream for sessions and tool calls.</summary>
public interface IAgentAuditSink
{
    /// <summary>Writes one audit record.</summary>
    ValueTask WriteAsync(AgentSessionContext session, AgentSessionMessage message, CancellationToken cancellationToken);
}
