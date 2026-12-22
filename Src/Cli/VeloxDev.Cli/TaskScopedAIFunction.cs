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
    private readonly string _requiredScope;
    private readonly CliMetrics? _metrics;
    private readonly CliAudit? _audit;

    public TaskScopedAIFunction(
        AIFunction template,
        TaskRegistry registry,
        JsonElement schema,
        string requiredScope,
        CliMetrics? metrics = null,
        CliAudit? audit = null)
        : base(template)
    {
        _registry = registry;
        _schema = schema;
        _requiredScope = requiredScope;
        _metrics = metrics;
        _audit = audit;
    }

    public override JsonElement JsonSchema => _schema;

    protected override async ValueTask<object?> InvokeCoreAsync(
        AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var principal = CliPrincipalContext.Effective;
        var ok = false;
        string? taskId = null;
        string? forwardedSummary = null;
        string? error = null;
        string response;

        try
        {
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

            forwardedSummary = Summarize(forwarded);
            if (string.IsNullOrWhiteSpace(taskId))
                throw new ArgumentException("taskId is required on every task-scoped call.");

            var scopeError = TaskAccess.CheckScope(principal, _requiredScope, Name);
            if (scopeError is not null)
            {
                error = scopeError;
                response = TaskAccess.Denied(scopeError);
            }
            else
            {
                var ownerError = TaskAccess.CheckTaskOwner(_registry.Store, principal, taskId);
                if (ownerError is not null)
                {
                    error = ownerError;
                    response = TaskAccess.Denied(ownerError);
                }
                else
                {
                    response = await _registry.InvokeAsync(taskId, Name, forwarded, cancellationToken)
                        .ConfigureAwait(false);
                    ok = true;
                }
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            var failure = Complete(ok: false, resultChars: 0, error, taskId, forwardedSummary, principal, started);
            if (failure is not null) throw new AuditWriteException(failure, ex);
            throw;
        }

        var auditFailure = Complete(ok, response.Length, error, taskId, forwardedSummary, principal, started);
        return auditFailure is null
            ? response
            : TaskAccess.Denied("Audit log write failed: " + auditFailure);
    }

    private string? Complete(
        bool ok, int resultChars, string? error, string? taskId, string? forwardedSummary,
        CliPrincipal principal, long started)
    {
        var elapsed = Stopwatch.GetElapsedTime(started);
        _metrics?.ToolCalled(Name, elapsed.TotalMilliseconds, ok);
        if (_audit is null) return null;
        try
        {
            _audit.ToolCall(
                principal, Name, taskId, _requiredScope, ok, elapsed.TotalMilliseconds,
                resultChars, forwardedSummary, error);
            return null;
        }
        catch (Exception ex)
        {
            CliLog.Error("audit.write-failed", ex.Message);
            return ex.Message;
        }
    }

    private static string? Summarize(AIFunctionArguments arguments)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var pair in arguments)
            values[pair.Key] = ExtractString(pair.Value);
        return JsonSerializer.Serialize(values);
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

// 审计写入失败时的显式异常；工具调用不能静默绕过审计。
internal sealed class AuditWriteException(string message, Exception inner) : Exception(message, inner);
