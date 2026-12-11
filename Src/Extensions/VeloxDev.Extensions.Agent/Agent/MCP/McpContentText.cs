using Microsoft.Extensions.AI;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace VeloxDev.AI.MCP;

// A clean MCP call answers with an AIContent or AIContent[]; the function-invoking layer stringifies a
// collection to its type name. Flatten the text blocks into the string both the model and the transcript read.
internal static class McpContentText
{
    public static object? Normalize(object? result) => result switch
    {
        null => null,
        string => result,
        TextContent text => text.Text,
        AIContent content => Describe(content),
        IEnumerable<AIContent> contents => Join(contents),
        JsonElement json => json.GetRawText(),
        _ => result,
    };

    private static string Join(IEnumerable<AIContent> contents)
    {
        var blocks = contents.Select(Describe).Where(static text => !string.IsNullOrEmpty(text)).ToList();
        return blocks.Count == 0 ? string.Empty : string.Join("\n\n", blocks);
    }

    private static string Describe(AIContent content) => content switch
    {
        TextContent text => text.Text ?? string.Empty,
        DataContent data => $"[{data.MediaType ?? "binary"} content: {data.Data.Length} bytes]",
        UriContent uri => $"[{uri.MediaType ?? "media"}: {uri.Uri}]",
        _ => content.ToString() ?? string.Empty,
    };
}
