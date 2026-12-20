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

/// <summary>One request crossing the chat-client boundary.</summary>
/// <param name="Messages">The messages about to be sent.</param>
/// <param name="Options">The chat options, or <c>null</c>.</param>
public sealed record AgentChatRequest(
    IReadOnlyList<ChatMessage> Messages,
    ChatOptions? Options);
