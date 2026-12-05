using System.Reflection;
using ModelContextProtocol.Server;

namespace VeloxDev.Cli;

/// <summary>
/// Registers the hand-written <c>[McpServerTool]</c> classes through the policy, so a denied tool never reaches the
/// client. The native toolkit is filtered separately in <see cref="WorkflowSession.CreateMcpTools"/>.
/// </summary>
internal static class ToolRegistrar
{
    /// <summary>
    /// Creates one <see cref="McpServerTool"/> per annotated public method that the policy allows.
    /// <paramref name="readOnlyOverride"/> lets a surface that is categorically execution (the isolated worker
    /// handles) refuse the read-only profile even where a single method is otherwise read-only.
    /// </summary>
    public static IReadOnlyList<McpServerTool> Create(
        object target, ToolPolicy policy, Func<string, bool>? readOnlyOverride = null)
    {
        var tools = new List<McpServerTool>();
        foreach (var (method, name, readOnly) in Methods(target, readOnlyOverride))
        {
            if (!policy.IsAllowed(name, readOnly)) continue;
            var attribute = method.GetCustomAttribute<McpServerToolAttribute>()!;
            tools.Add(McpServerTool.Create(method, target, new McpServerToolCreateOptions
            {
                ReadOnly = attribute.ReadOnly,
                Destructive = attribute.Destructive,
                OpenWorld = attribute.OpenWorld,
                Idempotent = attribute.Idempotent,
            }));
        }

        return tools;
    }

    /// <summary>The annotated tool names and their read-only classification, before any policy is applied.</summary>
    public static IReadOnlyList<(string Name, bool ReadOnly)> Describe(
        object target, Func<string, bool>? readOnlyOverride = null)
        => Describe(target.GetType(), readOnlyOverride);

    /// <summary>The same inventory for a tool class, without constructing it — used by <c>GetCapabilities</c>.</summary>
    public static IReadOnlyList<(string Name, bool ReadOnly)> Describe(
        Type type, Func<string, bool>? readOnlyOverride = null)
        => [.. Methods(type, readOnlyOverride).Select(item => (item.Name, item.ReadOnly))];

    private static IEnumerable<(MethodInfo Method, string Name, bool ReadOnly)> Methods(
        object target, Func<string, bool>? readOnlyOverride)
        => Methods(target.GetType(), readOnlyOverride);

    private static IEnumerable<(MethodInfo Method, string Name, bool ReadOnly)> Methods(
        Type type, Func<string, bool>? readOnlyOverride)
    {
        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            var attribute = method.GetCustomAttribute<McpServerToolAttribute>();
            if (attribute?.Name is not { Length: > 0 } name) continue;
            var readOnly = readOnlyOverride?.Invoke(name) ?? attribute.ReadOnly;
            yield return (method, name, readOnly);
        }
    }
}
