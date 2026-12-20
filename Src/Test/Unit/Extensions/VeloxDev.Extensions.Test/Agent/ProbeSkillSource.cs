using System;
using System.Collections.Generic;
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
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.Extensions.Test.Agent.SubAgents;
using VeloxDev.Extensions.Test.Agent.Workflow.Functions;
using VeloxDev.WorkflowSystem;


namespace VeloxDev.Extensions.Test.Agent;

internal sealed class ProbeSkillSource : ISkillSource
{
    public SkillSourceKind Kind => SkillSourceKind.Embedded;

    public IReadOnlyList<SkillDescriptor> Discover()
        => [new SkillDescriptor { Name = "probe", Description = "probe skill", Source = SkillSourceKind.Embedded }];

    public string? ReadBody(string skillName, AgentLanguages language) => "probe body";

    public string? ReadResource(string skillName, string relativePath, AgentLanguages language) => null;
}
