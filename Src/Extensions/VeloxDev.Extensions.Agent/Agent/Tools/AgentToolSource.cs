using System;

namespace VeloxDev.AI.Tools;

/// <summary>Where a tool came from, in the vocabulary permission rules and audit records use.</summary>
/// <param name="Kind">The source category.</param>
/// <param name="Id">The source identity, such as an MCP server name.</param>
public sealed record AgentToolSource(AgentToolSourceKind Kind, string? Id = null)
{
    /// <summary>The stable source key used by rules, audit and events.</summary>
    public string Key => Kind switch
    {
        AgentToolSourceKind.Workflow => "workflow",
        AgentToolSourceKind.Custom => "custom",
        AgentToolSourceKind.Skill => "skill",
        AgentToolSourceKind.SubAgent => "subagent",
        AgentToolSourceKind.McpManagement => "mcp:management",
        AgentToolSourceKind.McpServer => "mcp:" + (Id ?? throw new InvalidOperationException("An MCP server source requires an id.")),
        AgentToolSourceKind.Framework => "framework",
        _ => throw new ArgumentOutOfRangeException(nameof(Kind)),
    };
}
