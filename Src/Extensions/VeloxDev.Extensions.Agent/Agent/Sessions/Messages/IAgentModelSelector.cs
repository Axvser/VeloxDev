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

/// <summary>Selects the model per request.</summary>
public interface IAgentModelSelector
{
    /// <summary>Returns the model id to use, or <c>null</c> to leave the request unchanged.</summary>
    string? SelectModel(AgentChatRequest request, AgentSessionContext? session);
}
