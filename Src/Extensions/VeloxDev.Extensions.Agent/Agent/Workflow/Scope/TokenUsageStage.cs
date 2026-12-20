using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Sessions;
using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Workflow;

/// <summary>Accumulates provider-reported token usage from the run's pipeline events.</summary>
internal sealed class TokenUsageStage(WorkflowAgentScope owner) : IAgentPipelineStage
{
    public ValueTask OnEventAsync(
        AgentEvent agentEvent, Func<AgentEvent, ValueTask> next, CancellationToken cancellationToken)
    {
        switch (agentEvent)
        {
            case AgentTurnCompleted { Usage: { } usage }:
                owner.AddUsage(usage);
                break;
            case AgentUsageReported reported:
                owner.AddUsage(reported.Usage);
                break;
        }

        return next(agentEvent);
    }
}
