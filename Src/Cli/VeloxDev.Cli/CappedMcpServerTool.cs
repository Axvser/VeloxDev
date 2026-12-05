using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace VeloxDev.Cli;

/// <summary>
/// Applies the CLI-level <c>--max-result-chars</c> cap. The library already caps native tool results at its own
/// limit; this wrapper is the outermost CLI guarantee and covers archive, execution and worker tools too.
/// </summary>
internal sealed class CappedMcpServerTool(McpServerTool inner, int maxChars) : DelegatingMcpServerTool(inner)
{
    public override async ValueTask<CallToolResult> InvokeAsync(
        RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
    {
        var result = await base.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
        if (maxChars <= 0) return result;

        // An error message is the payload the caller needs; replacing it with a truncation envelope would hide
        // the cause. Errors are small and bounded by the tool itself, so they bypass the CLI cap.
        if (result.IsError == true) return result;

        var text = string.Join("", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        if (text.Length <= maxChars) return result;
        if (IsErrorEnvelope(text)) return result;

        var envelope = JsonSerializer.Serialize(new
        {
            status = "truncated",
            message = $"The tool result was {text.Length} characters, over the {maxChars}-character limit set by "
                    + "--max-result-chars. Narrow the request (filters, smaller ranges, or a summary tool) and retry, "
                    + "or raise the limit.",
            originalLength = text.Length,
            limit = maxChars,
        });

        return new CallToolResult
        {
            Content = new List<ContentBlock> { new TextContentBlock { Text = envelope } },
            IsError = result.IsError,
        };
    }

    // Archive and execution tools report failures as {"status":"error"} without setting IsError. Keep those
    // readable even when a small --max-result-chars would otherwise replace the whole object.
    private static bool IsErrorEnvelope(string text)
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
}
