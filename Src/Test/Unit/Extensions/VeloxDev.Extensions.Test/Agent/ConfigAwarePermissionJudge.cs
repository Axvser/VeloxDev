using VeloxDev.AI.Configuration;
using VeloxDev.AI.Safety;

namespace VeloxDev.Extensions.Test.Agent;

internal sealed class ConfigAwarePermissionJudge(AgentConfigViewModel config) : IAgentPermissionJudge
{
    public AgentConfigViewModel Config { get; } = config;

    public PermissionDecision Judge(ToolInvocation invocation) => PermissionDecision.Deny;
}
