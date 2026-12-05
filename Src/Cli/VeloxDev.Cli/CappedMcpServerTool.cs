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

        var text = string.Join("", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        if (text.Length <= maxChars) return result;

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
}
