using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;


namespace VeloxDev.Extensions.Test.Agent;

internal sealed class ChatInterceptor : IAgentChatInterceptor
{
    public ValueTask<AgentChatRequest> BeforeAsync(
        AgentChatRequest request, AgentSessionContext? session, CancellationToken cancellationToken)
        => new(request);

    public ValueTask<ChatResponse> AfterAsync(
        AgentChatRequest request, ChatResponse response, AgentSessionContext? session, CancellationToken cancellationToken)
        => new(new ChatResponse([new ChatMessage(ChatRole.Assistant, "intercepted")]));

    public ValueTask OnStreamingAsync(
        AgentChatRequest request, ChatResponseUpdate update, AgentSessionContext? session,
        CancellationToken cancellationToken)
        => default;
}
