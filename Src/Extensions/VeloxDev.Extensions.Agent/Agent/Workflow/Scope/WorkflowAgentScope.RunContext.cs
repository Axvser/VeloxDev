using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using VeloxDev.AI.MCP;

namespace VeloxDev.AI.Workflow;

public partial class WorkflowAgentScope
{
    private IList<AITool>? _runTools;
    private long _runToolsVersion = -1;
    private string _runWorkflowInstructions = string.Empty;
    private bool _runWorkflowInstructionsInitialized;
    private string _runMcpInstructions = string.Empty;
    private bool _runMcpInstructionsInitialized;

    // 每次 agent run 开始时重新对齐指令快照；工具缓存按 ToolCatalogVersion 失效。
    internal void BeginAgentRun()
    {
        _runWorkflowInstructionsInitialized = false;
        _runMcpInstructionsInitialized = false;
    }

    /// <summary>
    /// Rebuilds the tool list and provider instruction blocks before a model request inside the
    /// current run. The same ChatOptions instance is mutated so the active function loop sees the
    /// replacement.
    /// </summary>
    internal ChatOptions? RefreshRunContext(ChatOptions? options)
    {
        if (options is null) return null;

        var version = ToolCatalogVersion;
        if (_runTools is null || _runToolsVersion != version)
        {
            _runTools = [.. BuildDynamicTools()];
            _runToolsVersion = version;
        }
        options.Tools = _runTools;

        UpdateInstructionBlock(
            ref _runWorkflowInstructions, ref _runWorkflowInstructionsInitialized,
            ref options, BuildDynamicInstructions());

        if (_mcpProvider is McpAgentContextProvider mcp)
        {
            UpdateInstructionBlock(
                ref _runMcpInstructions, ref _runMcpInstructionsInitialized,
                ref options, mcp.BuildContext().Instructions ?? string.Empty);
        }

        return options;
    }

    private static void UpdateInstructionBlock(
        ref string tracked, ref bool initialized, ref ChatOptions options, string fresh)
    {
        if (!initialized)
        {
            tracked = fresh;
            initialized = true;
            return;
        }

        if (string.Equals(tracked, fresh, StringComparison.Ordinal)) return;

        var current = options.Instructions ?? string.Empty;
        if (tracked.Length > 0)
            current = current.Replace(tracked, fresh);
        else if (fresh.Length > 0)
            current = current.Length == 0 ? fresh : current + Environment.NewLine + fresh;
        options.Instructions = current;
        tracked = fresh;
    }
}
