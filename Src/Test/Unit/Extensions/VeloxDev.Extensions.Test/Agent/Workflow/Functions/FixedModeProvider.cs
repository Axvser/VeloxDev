using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using VeloxDev.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.Extensions.Test.Agent.SubAgents;
using VeloxDev.Serialization;
using VeloxDev.Testing;
using VeloxDev.WorkflowSystem;


namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

internal sealed class FixedModeProvider(AgentPermissionMode mode) : IAgentPermissionModeProvider
{
    public AgentPermissionMode? GetMode() => mode;
}
