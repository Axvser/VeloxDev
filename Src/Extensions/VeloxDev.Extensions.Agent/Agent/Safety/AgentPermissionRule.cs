using System;
using System.Collections.Generic;

namespace VeloxDev.AI.Safety;

/// <summary>
/// One host-authored rule: a decision, and a pattern saying which calls it is about.
/// </summary>
/// <remarks>
/// A pattern selects on one axis, and says which by its prefix:
/// <list type="table">
/// <item><term><c>DeleteNode</c>, <c>Get*</c></term><description>The tool's canonical name, with <c>*</c> matching any characters.</description></item>
/// <item><term><c>permission:Modify</c></term><description>Tools whose required permissions include <see cref="AgentPermissions.Modify"/>.</description></item>
/// <item><term><c>source:mcp:*</c>, <c>source:custom</c></term><description>Where the tool came from.</description></item>
/// </list>
/// Matching is case-insensitive.
/// </remarks>
/// <param name="Decision">What to do with a call this matches.</param>
/// <param name="Pattern">Which calls it is about, as described above.</param>
public sealed record AgentPermissionRule(PermissionDecision Decision, string Pattern)
{
    private const string PermissionPrefix = "permission:";
    private const string SourcePrefix = "source:";

    /// <summary>Whether this rule is about <paramref name="invocation"/>.</summary>
    public bool Matches(ToolInvocation invocation)
    {
        if (invocation is null) throw new ArgumentNullException(nameof(invocation));
        if (string.IsNullOrEmpty(Pattern)) return false;

        if (Pattern.StartsWith(PermissionPrefix, StringComparison.OrdinalIgnoreCase))
            return PermissionMatches(invocation.RequiredPermissions, Pattern.Substring(PermissionPrefix.Length));

        if (Pattern.StartsWith(SourcePrefix, StringComparison.OrdinalIgnoreCase))
            return Wildcard(invocation.Source ?? string.Empty, Pattern.Substring(SourcePrefix.Length));

        return Wildcard(invocation.Name, Pattern);
    }

    private static bool PermissionMatches(AgentPermissions required, string name)
    {
        var trimmed = name.Trim();
        return Enum.TryParse<AgentPermissions>(trimmed, ignoreCase: true, out var parsed)
            && parsed != AgentPermissions.None
            && (required & parsed) == parsed;
    }

    /// <summary>A <c>*</c> glob over the whole string, case-insensitively.</summary>
    internal static bool Wildcard(string value, string pattern)
    {
        var v = 0;
        var p = 0;
        var star = -1;
        var resume = 0;

        while (v < value.Length)
        {
            if (p < pattern.Length && (pattern[p] == '*' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(value[v])))
            {
                if (pattern[p] == '*')
                {
                    star = p++;
                    resume = v;
                    continue;
                }
                p++;
                v++;
                continue;
            }
            if (star < 0) return false;
            p = star + 1;
            v = ++resume;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}
