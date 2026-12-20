using VeloxDev.AI.Safety;
using VeloxDev.AI.Workflow.Functions;

namespace VeloxDev.AI.Tools;

/// <summary>Everything the runtime needs to know about one model-visible tool.</summary>
public sealed record AgentToolDescriptor
{
    /// <summary>The unique canonical name the model sees.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The source-side name when it differs from <see cref="Name"/>, such as an MCP server tool name.</summary>
    public string? RawName { get; init; }

    /// <summary>Where the tool comes from.</summary>
    public AgentToolSource Source { get; init; } = new(AgentToolSourceKind.Workflow);

    /// <summary>What category the permission policy judges the tool in.</summary>
    public AgentActionCategory PermissionCategory { get; init; }

    /// <summary>Which call budget the tool spends.</summary>
    public AgentToolBudgetBucket BudgetBucket { get; init; }

    /// <summary>The workflow category used by category filtering, or <c>null</c> for non-workflow tools.</summary>
    public WorkflowToolCategory? WorkflowCategory { get; init; }

    /// <summary>Whether calls take the tree's readers-writer gate.</summary>
    public bool TakesTreeGate { get; init; } = true;

    /// <summary>Whether the tool survives the host's per-tool switch.</summary>
    public bool IgnoreToolSwitch { get; init; }

    /// <summary>Whether the tool survives the category filter.</summary>
    public bool IgnoreCategoryFilter { get; init; }
}
