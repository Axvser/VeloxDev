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

internal sealed class ProbeValidator : IWorkflowTreeValidator
{
    internal const string Message = "scoped validator ran";

    public string Name => "scoped-probe";

    public IEnumerable<WorkflowValidationIssue> Validate(ITreeComponent tree)
        => [new WorkflowValidationIssue("info", -1, null, Message, "PROBE")];
}
