using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Server;

namespace VeloxDev.Cli;

/// <summary>One tool in the task surface, with its MCP annotations and native function.</summary>
internal sealed record TaskToolDescriptor(
    string Name,
    string Description,
    JsonElement InputSchema,
    bool ReadOnly,
    bool Destructive,
    bool OpenWorld,
    bool PolicyReadOnly,
    AIFunction Function);

/// <summary>The canonical task surface and the hash every worker must agree on.</summary>
internal sealed record TaskToolSurface(
    IReadOnlyList<TaskToolDescriptor> Tools,
    string Hash);

/// <summary>Builds the one static tool surface shared by the router and every task worker.</summary>
/// <remarks>
/// The surface is a function of host-level flags only. Task content contributes data through tool results, never
/// additional tools or parameters. The hash covers names, parameter schemas and MCP annotations, so a worker built
/// from a different surface is rejected before a call can be routed to it.
/// </remarks>
internal static class TaskToolCatalog
{
    /// <summary>Tools that would let a task change its document or assembly set at runtime.</summary>
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "LoadArchive",
        "LoadAssemblies",
        "LoadWorkflow",
        "LoadWorkflowFromFile",
        "SaveWorkflowToFile",
    };

    private static readonly JsonSerializerOptions HashOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Builds the surface for one session host.</summary>
    public static TaskToolSurface Build(WorkflowSessionHost host)
    {
        var tools = new Dictionary<string, TaskToolDescriptor>(StringComparer.OrdinalIgnoreCase);

        foreach (var tool in host.Current.CreateToolFunctions(host))
        {
            Add(tools, new TaskToolDescriptor(
                tool.Function.Name,
                tool.Function.Description ?? "",
                tool.Function.JsonSchema,
                tool.ReadOnly,
                tool.Destructive,
                tool.OpenWorld,
                tool.PolicyReadOnly,
                tool.Function));
        }

        AddAnnotated(tools, new ArchiveTools(host), host.Policy);
        if (host.Current.ExecutionEnabled)
            AddAnnotated(tools, new RedirectTools(host), host.Policy);
        if (host.MetricsEnabled)
            AddAnnotated(tools, new MetricsTools(host), host.Policy);

        var ordered = tools.Values.OrderBy(tool => tool.Name, StringComparer.Ordinal).ToArray();
        return new TaskToolSurface(ordered, ComputeHash(ordered));
    }

    /// <summary>Returns a schema that requires <c>taskId</c> in addition to the native parameters.</summary>
    public static JsonElement AddTaskId(JsonElement schema)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(schema.ValueKind is JsonValueKind.Undefined ? "{}" : schema.GetRawText())
                as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            root = new JsonObject();
        }

        root["type"] = "object";
        if (root["properties"] is not JsonObject properties)
        {
            properties = new JsonObject();
            root["properties"] = properties;
        }

        properties["taskId"] = new JsonObject
        {
            ["type"] = "string",
            ["description"] = "The task id returned by CreateTask or ListTasks. Required on every task-scoped call.",
        };

        if (root["required"] is not JsonArray required)
        {
            required = new JsonArray();
            root["required"] = required;
        }

        if (!required.Any(item => string.Equals(item?.GetValue<string>(), "taskId", StringComparison.Ordinal)))
            required.Add("taskId");

        return JsonSerializer.SerializeToElement(root);
    }

    private static void Add(
        Dictionary<string, TaskToolDescriptor> tools, TaskToolDescriptor descriptor)
    {
        if (Excluded.Contains(descriptor.Name)) return;
        tools.TryAdd(descriptor.Name, descriptor);
    }

    private static void AddAnnotated(
        Dictionary<string, TaskToolDescriptor> tools, object target, ToolPolicy policy)
    {
        foreach (var method in target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            var attribute = method.GetCustomAttribute<McpServerToolAttribute>();
            if (attribute?.Name is not { Length: > 0 } name) continue;
            if (Excluded.Contains(name)) continue;
            if (!policy.IsAllowed(name, attribute.ReadOnly)) continue;
            if (tools.ContainsKey(name)) continue;

            var function = AIFunctionFactory.Create(method, target, name);
            tools[name] = new TaskToolDescriptor(
                name,
                function.Description ?? "",
                function.JsonSchema,
                attribute.ReadOnly,
                attribute.Destructive,
                attribute.OpenWorld,
                attribute.ReadOnly,
                function);
        }
    }

    private static string ComputeHash(IReadOnlyList<TaskToolDescriptor> tools)
    {
        var canonical = tools.Select(tool => new
        {
            name = tool.Name,
            schema = JsonNode.Parse(
                tool.InputSchema.ValueKind is JsonValueKind.Undefined ? "{}" : tool.InputSchema.GetRawText()),
            readOnly = tool.ReadOnly,
            destructive = tool.Destructive,
            openWorld = tool.OpenWorld,
        });

        var json = JsonSerializer.Serialize(canonical, HashOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }
}
