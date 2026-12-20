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

/// <summary>Intercepts every session message; may replace it or drop it by returning <c>null</c>.</summary>
/// <remarks>
/// Exceptions from an interceptor are not allowed to break a run: event and outbound paths fail open (the
/// original message is used), while the inbound path also keeps the original. Tool interception is the exception —
/// a tool interceptor that throws fails the call, because it ran at the point where the invocation is decided.
/// </remarks>
public interface IAgentSessionInterceptor
{
    /// <summary>Returns the message to use, or <c>null</c> to drop it.</summary>
    ValueTask<AgentSessionMessage?> InterceptAsync(
        AgentSessionContext session, AgentSessionMessage message, CancellationToken cancellationToken);
}
