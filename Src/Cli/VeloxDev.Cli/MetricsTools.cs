using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace VeloxDev.Cli;

/// <summary>The metrics tool, registered only when the operator asked for metrics (or HTTP enabled them).</summary>
[McpServerToolType]
internal sealed class MetricsTools(WorkflowSessionHost host)
{
    [McpServerTool(Name = "GetMetrics", ReadOnly = true)]
    [Description("Reports this process's counters: per-tool call count, total duration and failures, plus execution runs active/started/completed. GetCapabilities says whether metrics are enabled; HTTP mode enables them automatically.")]
    public string GetMetrics()
    {
        if (!host.Policy.IsAllowed(nameof(GetMetrics), readOnly: true))
            return JsonSerializer.Serialize(new { status = "error", message = "Tool 'GetMetrics' is denied by the tool policy." });

        return JsonSerializer.Serialize(host.Metrics.Snapshot());
    }
}
