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

/// <summary>Rewrites the rendered system prompt.</summary>
public interface IAgentPromptInterceptor
{
    /// <summary>Returns the prompt to use.</summary>
    string Transform(AgentSessionContext? session, string prompt);
}
