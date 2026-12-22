using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;
using VeloxDev.Cli.Tasks;

namespace VeloxDev.Cli;

// 管理工具的鉴权、属主与审计包装：与任务工具走同一套主体和作用域规则。
internal sealed class AuthorizedAIFunction : DelegatingAIFunction
{
    private readonly string _toolName;
    private readonly string _requiredScope;
    private readonly TaskStore _store;
    private readonly CliMetrics? _metrics;
    private readonly CliAudit? _audit;

    public AuthorizedAIFunction(
        AIFunction inner,
        string toolName,
        string requiredScope,
        TaskStore store,
        CliMetrics? metrics = null,
        CliAudit? audit = null)
        : base(inner)
    {
        _toolName = toolName;
        _requiredScope = requiredScope;
        _store = store;
        _metrics = metrics;
        _audit = audit;
    }

    protected override async ValueTask<object?> InvokeCoreAsync(
        AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var principal = CliPrincipalContext.Effective;
        string? taskId = null;
        string? forwardedSummary = null;
        foreach (var pair in arguments)
        {
            if (string.Equals(pair.Key, "taskId", StringComparison.OrdinalIgnoreCase))
                taskId = ExtractString(pair.Value);
        }

        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var pair in arguments)
            values[pair.Key] = ExtractString(pair.Value);
        forwardedSummary = JsonSerializer.Serialize(values);

        var ok = false;
        string? error = null;
        string response;
        try
        {
            var scopeError = TaskAccess.CheckScope(principal, _requiredScope, _toolName);
            if (scopeError is not null)
            {
                error = scopeError;
                response = TaskAccess.Denied(scopeError);
            }
            else
            {
                var ownerError = TaskAccess.CheckTaskOwner(_store, principal, taskId);
                if (ownerError is not null)
                {
                    error = ownerError;
                    response = TaskAccess.Denied(ownerError);
                }
                else
                {
                    var value = await base.InvokeCoreAsync(arguments, cancellationToken).ConfigureAwait(false);
                    response = value?.ToString() ?? "";
                    // 管理方法自己把业务错误序列化成 status=error 的 JSON，审计里保留错误摘要。
                    if (response.Contains("\"status\": \"error\"", StringComparison.Ordinal)
                        || response.Contains("\"status\":\"error\"", StringComparison.Ordinal))
                        error = Truncate(response, 400);
                    else
                        ok = true;
                }
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Complete(ok: false, 0, error, taskId, forwardedSummary, principal, started);
            throw;
        }

        var auditFailure = Complete(ok, response.Length, error, taskId, forwardedSummary, principal, started);
        return auditFailure is null
            ? response
            : TaskAccess.Denied("Audit log write failed: " + auditFailure);
    }

    private string? Complete(
        bool ok, int resultChars, string? error, string? taskId, string? arguments,
        CliPrincipal principal, long started)
    {
        var elapsed = Stopwatch.GetElapsedTime(started);
        _metrics?.ToolCalled(_toolName, elapsed.TotalMilliseconds, ok);
        if (_audit is null) return null;
        try
        {
            _audit.ToolCall(
                principal, _toolName, taskId, _requiredScope, ok, elapsed.TotalMilliseconds,
                resultChars, arguments, error);
            return null;
        }
        catch (Exception ex)
        {
            CliLog.Error("audit.write-failed", ex.Message);
            return ex.Message;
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

    private static string? Truncate(string? value, int max)
        => value is null || value.Length <= max ? value : value[..max];
}
