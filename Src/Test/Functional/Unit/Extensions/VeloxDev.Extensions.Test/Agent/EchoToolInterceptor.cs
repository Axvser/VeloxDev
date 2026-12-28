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

internal sealed class EchoToolInterceptor : IAgentToolInterceptor
{
    public ValueTask<ToolInvocation> BeforeAsync(
        AgentSessionContext session, ToolInvocation invocation, CancellationToken cancellationToken)
        => new(invocation with
        {
            Arguments = new Dictionary<string, object?> { ["text"] = "changed" },
        });

    public ValueTask<object?> AfterAsync(
        AgentSessionContext session, ToolInvocation invocation, AgentToolResult result, CancellationToken cancellationToken)
        => new(result.Result + "!");
}
