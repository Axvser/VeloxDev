using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Safety;
using VeloxDev.Serialization;

namespace VeloxDev.AI.Workflow.Functions;

public sealed partial class WorkflowAgentToolkit
{
    [Description("Gets the session's host-granted permissions, current effective permissions and whether the session is restricted.")]
    private string GetPermissions()
    {
        var snapshot = _scope.PermissionSnapshot;
        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["granted"] = snapshot.Granted.ToString(),
            ["effective"] = snapshot.Effective.ToString(),
            ["restricted"] = snapshot.Restricted,
        }.ToJson();
    }

    [Description("Temporarily restricts this session to a subset of its current permissions. Cannot widen permissions; the target must keep Configure so the Agent can restore itself. Requires confirmation.")]
    private async Task<string> RestrictPermissions(
        [Description("Permissions to keep: comma/pipe-separated names or a JSON string array, e.g. \"Observe, Configure\".")] string permissions,
        CancellationToken cancellationToken = default)
    {
        if (!TryParsePermissions(permissions, out var requested, out var parseError))
            return Error(parseError);

        if (!await _scope.ResolveConfirmationAsync(
                "permissions:restrict",
                $"The Agent wants to restrict its own permissions to {requested}.").ConfigureAwait(false))
        {
            return new VeloxJsonObject
            {
                ["status"] = "denied",
                ["message"] = "The user declined to restrict permissions.",
            }.ToJson();
        }

        if (!_scope.TryRestrictPermissions(requested, out var error))
            return Error(error);

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["effective"] = _scope.Permissions.ToString(),
            ["message"] = "Permissions restricted.",
        }.ToJson();
    }

    [Description("Restores the host-granted permission set after RestrictPermissions. Requires confirmation.")]
    private async Task<string> RestorePermissions(CancellationToken cancellationToken = default)
    {
        if (!await _scope.ResolveConfirmationAsync(
                "permissions:restore",
                "The Agent wants to restore its host-granted permissions.").ConfigureAwait(false))
        {
            return new VeloxJsonObject
            {
                ["status"] = "denied",
                ["message"] = "The user declined to restore permissions.",
            }.ToJson();
        }

        if (!_scope.TryRestorePermissions(out var error))
            return Error(error);

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["effective"] = _scope.Permissions.ToString(),
            ["message"] = "Permissions restored.",
        }.ToJson();
    }

    private static bool TryParsePermissions(string text, out AgentPermissions permissions, out string error)
    {
        permissions = AgentPermissions.None;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Permissions are required; list one or more permission names.";
            return false;
        }

        var values = new List<string>();
        var trimmed = text.Trim();
        if (trimmed.StartsWith("[", StringComparison.Ordinal))
        {
            try
            {
                if (VeloxJsonValue.Parse(trimmed) is not VeloxJsonArray array)
                    throw new FormatException("Expected a JSON array.");
                foreach (var item in array)
                {
                    var name = (item as VeloxJsonScalar)?.AsString();
                    if (string.IsNullOrWhiteSpace(name)) throw new FormatException("Every entry must be a permission name string.");
                    values.Add(name!);
                }
            }
            catch (Exception ex)
            {
                error = $"Invalid permissions JSON: {ex.Message}";
                return false;
            }
        }
        else
        {
            values.AddRange(trimmed.Split([',', '|', ';', ' '], StringSplitOptions.RemoveEmptyEntries));
        }

        foreach (var value in values)
        {
            if (string.Equals(value, "None", StringComparison.OrdinalIgnoreCase))
            {
                error = "None is reserved for hidden policy and cannot be granted or requested as a permission.";
                return false;
            }
            if (!Enum.TryParse<AgentPermissions>(value, ignoreCase: true, out var bit) || bit == AgentPermissions.None)
            {
                error = $"Unknown permission '{value}'. Valid: Observe, Modify, Execute, Configure, Interact, All.";
                return false;
            }
            permissions |= bit;
        }

        if (permissions == AgentPermissions.None)
        {
            error = "At least one permission bit is required.";
            return false;
        }
        return true;
    }
}
