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

/// <summary>Contributes initial permission rules.</summary>
public interface IAgentPermissionRuleProvider
{
    /// <summary>Returns the rules to apply when the host configured none.</summary>
    IReadOnlyList<VeloxDev.AI.Safety.AgentPermissionRule> GetRules();
}
