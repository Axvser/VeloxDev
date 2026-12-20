using System.Collections.Generic;
using Microsoft.Extensions.AI;
using Microsoft.Agents.AI;

namespace VeloxDev.AI.Workflow;

/// <summary>One turn's contribution, and the keys it was built for.</summary>
internal sealed class WorkflowAgentRender
{
    /// <summary>The <see cref="WorkflowAgentScope.ContextKey"/> this was built for.</summary>
    public long Key;

    /// <summary>The tool catalog version the tool list was built for.</summary>
    public long ToolsVersion;

    /// <summary>The tool list contributed on that turn.</summary>
    public IReadOnlyList<AITool>? Tools;

    /// <summary>The rendered context.</summary>
    public AIContext Context = null!;
}
