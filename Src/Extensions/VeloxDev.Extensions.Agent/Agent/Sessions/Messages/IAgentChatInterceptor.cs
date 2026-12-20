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

/// <summary>Intercepts chat requests and responses at the <c>IChatClient</c> boundary.</summary>
public interface IAgentChatInterceptor
{
    /// <summary>Returns the request to send.</summary>
    ValueTask<AgentChatRequest> BeforeAsync(
        AgentChatRequest request, AgentSessionContext? session, CancellationToken cancellationToken);

    /// <summary>Returns the response the caller sees.</summary>
    ValueTask<ChatResponse> AfterAsync(
        AgentChatRequest request, ChatResponse response, AgentSessionContext? session, CancellationToken cancellationToken);

    /// <summary>Observes one streaming update; the update itself is not replaced.</summary>
    ValueTask OnStreamingAsync(
        AgentChatRequest request, ChatResponseUpdate update, AgentSessionContext? session, CancellationToken cancellationToken);
}
