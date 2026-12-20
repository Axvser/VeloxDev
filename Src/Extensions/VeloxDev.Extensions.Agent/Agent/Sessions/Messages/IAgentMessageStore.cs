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

/// <summary>Persists forwarded session messages and reloads that log at the next session start.</summary>
/// <remarks>
/// This is a message log, not MAF's <c>AgentSessionStore</c>: the framework's store persists the agent's
/// own session state and is what <c>SerializeSessionAsync</c> / <c>ForkSessionAsync</c> operate on. Use both
/// when a host needs durable conversations and a durable audit/display log.
/// </remarks>
public interface IAgentMessageStore
{
    /// <summary>Saves one message.</summary>
    ValueTask SaveAsync(AgentSessionContext session, AgentSessionMessage message, CancellationToken cancellationToken);

    /// <summary>Loads prior messages for the session; empty when there is no history.</summary>
    ValueTask<IReadOnlyList<AgentSessionMessage>> LoadAsync(AgentSessionContext session, CancellationToken cancellationToken);
}
