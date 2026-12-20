using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Skills;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.SubAgents;

/// <summary>
/// One spawned child: its row, its scope, the subsystem it may spawn with, and the token that stops it.
/// </summary>
internal sealed class SubAgentEntry(
    SubAgentStatusViewModel row,
    WorkflowAgentScope scope,
    SubAgentScope subAgents,
    CancellationTokenSource cancellation)
{
    public SubAgentStatusViewModel Row { get; } = row;
    public WorkflowAgentScope Scope { get; } = scope;
    public SubAgentScope SubAgents { get; } = subAgents;
    public CancellationTokenSource Cancellation { get; } = cancellation;
    public Task? Run { get; set; }
}
