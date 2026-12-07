using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace VeloxDev.Cli;

/// <summary>One native tool with a required <c>taskId</c> that routes the call to the named task worker.</summary>
/// <remarks>
/// The schema comes from the canonical template session, not from the task. That is what keeps <c>tools/list</c>
/// identical for every task and lets clients cache it for the life of the MCP connection.
/// </remarks>
internal sealed class TaskScopedAIFunction : DelegatingAIFunction
{
    private readonly TaskRegistry _registry;
    private readonly JsonElement _schema;
    private readonly CliMetrics? _metrics;

    public TaskScopedAIFunction(
        AIFunction template, TaskRegistry registry, JsonElement schema, CliMetrics? metrics = null)
        : base(template)
    {
        _registry = registry;
        _schema = schema;
        _metrics = metrics;
    }

    public override JsonElement JsonSchema => _schema;

    protected override async ValueTask<object?> InvokeCoreAsync(
        AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var ok = false;
        try
        {
            string? taskId = null;
            var forwarded = new AIFunctionArguments();
            foreach (var pair in arguments)
            {
                if (string.Equals(pair.Key, "taskId", StringComparison.OrdinalIgnoreCase))
                {
                    taskId = ExtractString(pair.Value);
                    continue;
                }

                forwarded[pair.Key] = pair.Value;
            }

            if (string.IsNullOrWhiteSpace(taskId))
                throw new ArgumentException("taskId is required on every task-scoped call.");

            var result = await _registry.InvokeAsync(taskId, Name, forwarded, cancellationToken)
                .ConfigureAwait(false);
            ok = true;
            return result;
        }
        finally
        {
            _metrics?.ToolCalled(Name, Stopwatch.GetElapsedTime(started).TotalMilliseconds, ok);
        }
    }

    private static string? ExtractString(object? value)
        => value switch
        {
            null => null,
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            JsonElement element => element.ToString(),
            _ => value.ToString(),
        };
}
