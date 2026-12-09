using VeloxDev.AI.Safety;

namespace Demo.DependencyInjection;

/// <summary>
/// The demo's default judge for <see cref="AgentPermissionMode.Auto"/>. The demo runs at
/// <see cref="AgentPermissionMode.AutoEdit"/>, which never consults a judge, so this registration is a
/// reference for hosts that switch modes rather than a change to the demo's current behavior.
/// </summary>
public sealed class DemoPermissionJudge : IAgentPermissionJudge
{
    /// <inheritdoc />
    public PermissionDecision Judge(ToolInvocation invocation)
        => invocation.Category is AgentActionCategory.Curate
            ? PermissionDecision.Ask
            : PermissionDecision.Allow;
}
