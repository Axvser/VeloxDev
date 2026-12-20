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

internal sealed class MemoryStore : IAgentMessageStore
{
    private readonly List<AgentSessionMessage> _messages = [];

    public ValueTask SaveAsync(
        AgentSessionContext session, AgentSessionMessage message, CancellationToken cancellationToken)
    {
        _messages.Add(message);
        return default;
    }

    public ValueTask<IReadOnlyList<AgentSessionMessage>> LoadAsync(
        AgentSessionContext session, CancellationToken cancellationToken)
        => new(_messages.ToArray());
}
