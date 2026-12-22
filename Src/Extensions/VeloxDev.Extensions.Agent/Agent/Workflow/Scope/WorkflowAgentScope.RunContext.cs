using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Workflow.Functions;

namespace VeloxDev.AI.Workflow;

public partial class WorkflowAgentScope
{
    private readonly object _runToolsLock = new();
    private List<AITool>? _runTools;
    private long _runToolsVersion = -1;
    // 本 scope 目录里注册过的全部工具名（含暂时关闭或已摘除的），用来认出 ChatOptions.Tools 里自己的工具。
    private readonly HashSet<string> _ownedToolNames = new(StringComparer.OrdinalIgnoreCase);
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

    // 每次模型请求前更新本 scope 拥有的工具面，并替换动态指令与 MCP 清单块。
    // provider 贡献的外来工具（todo/mode/宿主自定义 provider）原样保留。
    internal ChatOptions? RefreshRunContext(ChatOptions? options)
    {
        if (options is null) return null;

        lock (_runToolsLock)
        {
            var version = ToolCatalogVersion;
            if (_runTools is null || _runToolsVersion != version)
            {
                var registry = ToolRegistry;
                _runTools = [.. registry.SelectTools(WorkflowToolCategory.All, IsToolEnabled, SharedTools, Pipeline)];
                _runToolsVersion = version;
                foreach (var entry in registry.Entries)
                    _ownedToolNames.Add(entry.Descriptor.Name);
                foreach (var tool in _runTools)
                    if (!string.IsNullOrEmpty(tool.Name)) _ownedToolNames.Add(tool.Name);
            }

            options.Tools = MergeRunTools(options.Tools, _runTools, _ownedToolNames);
        }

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

    // 只按名字替换本 scope 的工具：重名时 scope 自己的工具优先，外来工具保持原有顺序。
    private static IList<AITool> MergeRunTools(
        IList<AITool>? current, IReadOnlyList<AITool> owned, HashSet<string> ownedNames)
    {
        if (current is null || current.Count == 0)
            return [.. owned];

        var merged = new List<AITool>(current.Count + owned.Count);
        var inserted = false;
        foreach (var tool in current)
        {
            if (!string.IsNullOrEmpty(tool.Name) && ownedNames.Contains(tool.Name))
            {
                if (!inserted)
                {
                    merged.AddRange(owned);
                    inserted = true;
                }
                continue;
            }
            merged.Add(tool);
        }

        if (!inserted) merged.AddRange(owned);
        return merged;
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
