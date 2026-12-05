using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace VeloxDev.Cli;

/// <summary>
/// Records a tool call for the tools that do not go through <see cref="WorkflowSessionHost.InvokeToolAsync"/> or
/// record themselves (execution, worker handles, redirects, metrics). Native and archive tools already record;
/// wrapping them would double-count.
/// </summary>
internal sealed class RecordedMcpServerTool(McpServerTool inner, WorkflowSessionHost host) : DelegatingMcpServerTool(inner)
{
    public override async ValueTask<CallToolResult> InvokeAsync(
        RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        var name = ProtocolTool.Name;
        var arguments = DescribeArguments(request.Params?.Arguments);

        try
        {
            var result = await base.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
            var text = Text(result);
            var ok = result.IsError != true && !IsErrorStatus(text);
            host.RecordToolCall(
                name, arguments, ok, text.Length,
                Stopwatch.GetElapsedTime(started),
                ok ? null : Tail(text, 500));
            return result;
        }
        catch (Exception ex)
        {
            host.RecordToolCall(
                name, arguments, ok: false, resultChars: 0,
                Stopwatch.GetElapsedTime(started), ex.Message);
            throw;
        }
    }

    private static string Text(CallToolResult result)
        => string.Join("", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static string DescribeArguments(IDictionary<string, JsonElement>? arguments)
    {
        if (arguments is null || arguments.Count == 0) return "{}";

        var json = JsonSerializer.Serialize(arguments);
        return json.Length <= 400 ? json : json[..400] + "…";
    }

    private static bool IsErrorStatus(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("status", out var status) &&
                   string.Equals(status.GetString(), "error", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string Tail(string text, int max)
        => text.Length <= max ? text : text[^max..];
}
