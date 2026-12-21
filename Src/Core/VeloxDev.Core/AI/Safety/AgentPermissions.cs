using System;

namespace VeloxDev.AI.Safety;

/// <summary>
/// Composable permission bits for the AI tool surface. <see cref="None"/> (0) is reserved for a hidden
/// requirement: a tool or member carrying it must be invisible to the Agent through every channel.
/// </summary>
[Flags]
public enum AgentPermissions
{
    /// <summary>Hidden from the Agent by any means. Not a grantable permission.</summary>
    None = 0,

    /// <summary>Read, query, inspect, preview and validate.</summary>
    Observe = 1 << 0,

    /// <summary>Modify workflow/model state and documents.</summary>
    Modify = 1 << 1,

    /// <summary>Execute nodes, commands, compiled runs, external tools and sub-agents.</summary>
    Execute = 1 << 2,

    /// <summary>Configure capabilities and the Agent's own session (MCP servers, skills, permissions, budget).</summary>
    Configure = 1 << 3,

    /// <summary>Ask the user for input or confirmation.</summary>
    Interact = 1 << 4,

    /// <summary>Every non-hidden permission bit.</summary>
    All = Observe | Modify | Execute | Configure | Interact,
}
