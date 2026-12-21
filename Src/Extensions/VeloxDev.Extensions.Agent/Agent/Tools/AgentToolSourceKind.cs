namespace VeloxDev.AI.Tools;

/// <summary>Where a model-visible tool comes from.</summary>
public enum AgentToolSourceKind
{
    /// <summary>A built-in workflow toolkit tool.</summary>
    Workflow,

    /// <summary>A host-registered custom tool.</summary>
    Custom,

    /// <summary>A skill management tool.</summary>
    Skill,

    /// <summary>A sub-agent management tool.</summary>
    SubAgent,

    /// <summary>An MCP management tool.</summary>
    McpManagement,

    /// <summary>A tool exported by a connected MCP server.</summary>
    McpServer,

    /// <summary>A tool supplied by a framework-native capability provider (todos, agent modes).</summary>
    Framework,
}
