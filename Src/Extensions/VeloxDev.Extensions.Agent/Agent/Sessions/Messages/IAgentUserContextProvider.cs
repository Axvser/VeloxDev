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

/// <summary>Contributes user identity or other per-user context to the prompt.</summary>
public interface IAgentUserContextProvider
{
    /// <summary>Returns a prompt fragment, or <c>null</c> for none.</summary>
    ValueTask<string?> GetContextAsync(AgentSessionContext? session, CancellationToken cancellationToken);
}
