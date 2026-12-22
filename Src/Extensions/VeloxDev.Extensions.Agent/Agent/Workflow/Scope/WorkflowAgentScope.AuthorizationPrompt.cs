using System.Text;
using VeloxDev.AI.Safety;

namespace VeloxDev.AI.Workflow;

public partial class WorkflowAgentScope
{
    private void AppendPermissionAuthorization(StringBuilder sb)
    {
        var permissions = Permissions;
        if (permissions == AgentPermissions.None) return;

        sb.AppendLine("## Authorized Permissions");
        sb.AppendLine();
        sb.AppendLine($"The host grants this session: {permissions}.");
        sb.AppendLine();

        if ((permissions & AgentPermissions.Observe) != 0)
            sb.AppendLine("- **Observe** — read, query, inspect, preview and validate workflow state and context.");
        if ((permissions & AgentPermissions.Modify) != 0)
            sb.AppendLine("- **Modify** — change workflow/model state and documents.");
        if ((permissions & AgentPermissions.Execute) != 0)
            sb.AppendLine("- **Execute** — execute nodes, commands, compiled runs, external tools and sub-agents.");
        if ((permissions & AgentPermissions.Configure) != 0)
            sb.AppendLine("- **Configure** — MCP server management and configuration are authorized: "
                + "`ListMcpServers` reports each server's complete launch configuration JSON, and "
                + "`SetMcpServerArguments` updates an existing local server (restarting that server; replace with "
                + "`argumentsJson` or incrementally append/remove with `addArgumentsJson` / `removeArgumentsJson`), "
                + "alongside `AddMcpServer`, `LoadMcpServers`, `UnloadMcpServer`, `RemoveMcpServer`, `DescribeMcpServer`, skill "
                + "configuration, session permission changes (`RestrictPermissions`, `RestorePermissions`) and "
                + "budget reset (`ResetToolCallLimit`).");
        if ((permissions & AgentPermissions.Interact) != 0)
            sb.AppendLine("- **Interact** — ask the user for input or confirmation.");
        sb.AppendLine();
    }
}
