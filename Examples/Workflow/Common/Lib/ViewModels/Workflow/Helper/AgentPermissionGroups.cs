using System.Collections.Generic;
using VeloxDev.AI.Safety;

namespace Demo.ViewModels.Workflow.Helper;

/// <summary>The selectable permission groups shown by every demo's session policy checkboxes.</summary>
public static class AgentPermissionGroups
{
    /// <summary>The five concrete permission bits, in display order.</summary>
    public static IReadOnlyList<AgentPermissions> All { get; } =
    [
        AgentPermissions.Observe,
        AgentPermissions.Modify,
        AgentPermissions.Execute,
        AgentPermissions.Configure,
        AgentPermissions.Interact,
    ];

    /// <summary>The default grant: every group except human interaction.</summary>
    public static AgentPermissions Default { get; } =
        AgentPermissions.Observe | AgentPermissions.Modify | AgentPermissions.Execute | AgentPermissions.Configure;
}
