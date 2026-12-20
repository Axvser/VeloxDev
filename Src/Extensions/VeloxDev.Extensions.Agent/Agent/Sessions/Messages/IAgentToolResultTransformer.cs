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

/// <summary>Post-processes a successful tool result before it is capped and reported.</summary>
public interface IAgentToolResultTransformer
{
    /// <summary>Returns the transformed result.</summary>
    ValueTask<object?> TransformAsync(
        AgentSessionContext session, ToolInvocation invocation, object? result, CancellationToken cancellationToken);
}
