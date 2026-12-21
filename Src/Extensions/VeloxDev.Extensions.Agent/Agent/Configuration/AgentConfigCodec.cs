using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using VeloxDev.AI.Safety;

namespace VeloxDev.AI.Configuration;

internal static class AgentConfigCodec
{
    public static string Serialize(AgentConfigViewModel config)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("permissions", config.Permissions.ToString());
            writer.WriteStartArray("permissionRules");
            foreach (var rule in config.PermissionRules)
            {
                writer.WriteStartObject();
                writer.WriteString("decision", rule.Decision.ToString());
                writer.WriteString("pattern", rule.Pattern);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteString("promptLanguage", config.PromptLanguage.ToString());
            if (config.OutputLanguage.HasValue) writer.WriteString("outputLanguage", config.OutputLanguage.Value.ToString());
            else writer.WriteNull("outputLanguage");
            WriteNullableInt(writer, "maxToolCalls", config.MaxToolCalls);
            writer.WriteNumber("maxToolIterationsPerRequest", config.MaxToolIterationsPerRequest);
            WriteNullableInt(writer, "maxReadToolCalls", config.MaxReadToolCalls);
            WriteNullableInt(writer, "maxWriteToolCalls", config.MaxWriteToolCalls);
            writer.WriteNumber("maxToolResultChars", config.MaxToolResultChars);
            WriteNullableInt(writer, "maxTokens", config.MaxTokens);
            writer.WriteBoolean("allowNodeExecution", config.AllowNodeExecution);
            WriteStringArray(writer, "allowedGenericCommands", config.AllowedGenericCommands);
            WriteStringArray(writer, "disabledTools", config.DisabledTools);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static AgentConfigViewModel Deserialize(string json)
    {
        var result = new AgentConfigViewModel();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return result;

        if (root.TryGetProperty("permissions", out var permissions)
            && permissions.ValueKind == JsonValueKind.String
            && Enum.TryParse<AgentPermissions>(permissions.GetString(), true, out var parsed))
        {
            result.Permissions = parsed;
        }

        if (root.TryGetProperty("permissionRules", out var rules) && rules.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in rules.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                if (!entry.TryGetProperty("decision", out var decisionElement)
                    || decisionElement.ValueKind != JsonValueKind.String
                    || !Enum.TryParse<PermissionDecision>(decisionElement.GetString(), true, out var decision))
                    continue;
                if (!entry.TryGetProperty("pattern", out var patternElement)
                    || patternElement.ValueKind != JsonValueKind.String)
                    continue;
                var pattern = patternElement.GetString();
                if (string.IsNullOrWhiteSpace(pattern)) continue;
                result.PermissionRules.Add(new AgentPermissionRule(decision, pattern!));
            }
        }

        if (TryString(root, "promptLanguage", out var prompt)
            && Enum.TryParse<AgentLanguages>(prompt, true, out var promptLanguage))
            result.PromptLanguage = promptLanguage;
        if (TryString(root, "outputLanguage", out var output)
            && Enum.TryParse<AgentLanguages>(output, true, out var outputLanguage))
            result.OutputLanguage = outputLanguage;

        if (TryInt(root, "maxToolCalls", out var maxToolCalls)) result.MaxToolCalls = maxToolCalls;
        if (TryInt(root, "maxToolIterationsPerRequest", out var iterations) && iterations >= 1)
            result.MaxToolIterationsPerRequest = iterations;
        if (TryInt(root, "maxReadToolCalls", out var readCalls)) result.MaxReadToolCalls = readCalls;
        if (TryInt(root, "maxWriteToolCalls", out var writeCalls)) result.MaxWriteToolCalls = writeCalls;
        if (TryInt(root, "maxToolResultChars", out var resultChars)) result.MaxToolResultChars = resultChars;
        if (TryInt(root, "maxTokens", out var tokens)) result.MaxTokens = tokens;
        if (root.TryGetProperty("allowNodeExecution", out var allowNode)
            && (allowNode.ValueKind == JsonValueKind.True || allowNode.ValueKind == JsonValueKind.False))
            result.AllowNodeExecution = allowNode.GetBoolean();

        if (ReadStringArray(root, "allowedGenericCommands") is { } commands)
            result.SetAllowedGenericCommands(commands);
        if (ReadStringArray(root, "disabledTools") is { } disabled)
            foreach (var tool in disabled)
                result.SetToolEnabled(tool, false);

        return result;
    }

    private static void WriteNullableInt(Utf8JsonWriter writer, string name, int? value)
    {
        if (value.HasValue) writer.WriteNumber(name, value.Value);
        else writer.WriteNull(name);
    }

    private static void WriteStringArray(Utf8JsonWriter writer, string name, System.Collections.Generic.IReadOnlyList<string> values)
    {
        writer.WriteStartArray(name);
        foreach (var value in values) writer.WriteStringValue(value);
        writer.WriteEndArray();
    }

    private static bool TryString(JsonElement root, string name, out string? value)
    {
        if (root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString();
            return !string.IsNullOrWhiteSpace(value);
        }
        value = null;
        return false;
    }

    private static bool TryInt(JsonElement root, string name, out int value)
    {
        if (root.TryGetProperty(name, out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out value))
            return true;
        value = 0;
        return false;
    }

    private static string[]? ReadStringArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Array)
            return null;
        return [.. element.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString()!)
            .Where(text => !string.IsNullOrWhiteSpace(text))];
    }
}
