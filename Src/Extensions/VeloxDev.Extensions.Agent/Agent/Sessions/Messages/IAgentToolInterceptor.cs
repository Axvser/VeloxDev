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

/// <summary>Transforms the invocation before a tool runs and/or the result after it returns.</summary>
public interface IAgentToolInterceptor
{
    /// <summary>Returns the invocation to run; the arguments may be changed, the name may not.</summary>
    ValueTask<ToolInvocation> BeforeAsync(
        AgentSessionContext session, ToolInvocation invocation, CancellationToken cancellationToken);

    /// <summary>Returns the result the model will see.</summary>
    ValueTask<object?> AfterAsync(
        AgentSessionContext session, ToolInvocation invocation, AgentToolResult result, CancellationToken cancellationToken);
}
