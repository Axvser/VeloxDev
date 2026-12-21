using System;
using System.Collections.Generic;
using System.Linq;

namespace VeloxDev.AI.Safety;

/// <summary>
/// An immutable permission policy: the granted permission set, optional host rules, and an optional judge.
/// </summary>
/// <remarks>
/// <para>
/// Evaluation order: a tool whose requirement is <see cref="AgentPermissions.None"/> is hidden and always
/// denied; otherwise a matching rule decides directly (<see cref="PermissionDecision.Deny"/> then
/// <see cref="PermissionDecision.Ask"/> then <see cref="PermissionDecision.Allow"/>), overriding the policy
/// groups. Without a matching rule the required permission bits decide; a missing bit denies, and the optional
/// judge is consulted only after the bits pass.
/// </remarks>
public sealed class AgentPermissionPolicy
{
    private readonly AgentPermissionRule[] _rules;

    private AgentPermissionPolicy(
        AgentPermissions permissions,
        AgentPermissionRule[] rules,
        Func<ToolInvocation, PermissionDecision>? judge)
    {
        Permissions = permissions;
        _rules = rules;
        Judge = judge;
    }

    /// <summary>The permissions currently granted.</summary>
    public AgentPermissions Permissions { get; }

    /// <summary>The host's rules, in the order they were added.</summary>
    public IReadOnlyList<AgentPermissionRule> Rules => _rules;

    /// <summary>Optional judge consulted after the deterministic checks.</summary>
    public Func<ToolInvocation, PermissionDecision>? Judge { get; }

    /// <summary>The permissions a new session starts with.</summary>
    public static AgentPermissions DefaultPermissions => AgentPermissions.All;

    /// <summary>A policy with no rules and no judge, granting <paramref name="permissions"/>.</summary>
    public static AgentPermissionPolicy For(AgentPermissions permissions) => new(permissions, [], null);

    /// <summary>This policy with another permission set.</summary>
    public AgentPermissionPolicy SetPermissions(AgentPermissions permissions) => new(permissions, _rules, Judge);

    /// <summary>This policy with additional permission bits.</summary>
    public AgentPermissionPolicy Grant(AgentPermissions permissions) => SetPermissions(Permissions | permissions);

    /// <summary>This policy with permission bits removed.</summary>
    public AgentPermissionPolicy Revoke(AgentPermissions permissions) => SetPermissions(Permissions & ~permissions);

    /// <summary>This policy with one more rule. Rules are evaluated by decision, not by position.</summary>
    public AgentPermissionPolicy SetRule(AgentPermissionRule rule) => new(Permissions, [.. _rules, rule], Judge);

    /// <summary>This policy with more rules.</summary>
    public AgentPermissionPolicy SetRules(IEnumerable<AgentPermissionRule> rules)
        => new(Permissions, [.. _rules, .. rules], Judge);

    /// <summary>This policy with no rules. Permissions are untouched.</summary>
    public AgentPermissionPolicy WithoutRules() => new(Permissions, [], Judge);

    /// <summary>This policy with a judge, or <see langword="null"/> to remove it.</summary>
    public AgentPermissionPolicy SetJudge(Func<ToolInvocation, PermissionDecision>? judge)
        => new(Permissions, _rules, judge);

    /// <summary>Whether all bits of <paramref name="required"/> are granted.</summary>
    public bool HasPermission(AgentPermissions required)
        => required != AgentPermissions.None && (Permissions & required) == required;

    /// <summary>Decides one call.</summary>
    public PermissionDecision Evaluate(ToolInvocation invocation)
    {
        if (invocation is null) throw new ArgumentNullException(nameof(invocation));

        var required = invocation.RequiredPermissions;
        if (required == AgentPermissions.None) return PermissionDecision.Deny;

        // Rules are the highest-priority decision: a matching rule decides directly, even when the
        // required policy group is not enabled (Deny still beats Ask and Allow).
        if (Has(PermissionDecision.Deny, invocation)) return PermissionDecision.Deny;
        if (Has(PermissionDecision.Ask, invocation)) return PermissionDecision.Ask;
        if (Has(PermissionDecision.Allow, invocation)) return PermissionDecision.Allow;

        // Fallback: the enabled policy groups, then the optional DI judge.
        if (!HasPermission(required)) return PermissionDecision.Deny;
        if (Judge is { } judge)
        {
            try
            {
                var decision = judge(invocation);
                return decision is PermissionDecision.Allow or PermissionDecision.Ask or PermissionDecision.Deny
                    ? decision
                    : PermissionDecision.Deny;
            }
            catch (Exception)
            {
                return PermissionDecision.Deny;
            }
        }

        return PermissionDecision.Allow;
    }

    private bool Has(PermissionDecision decision, ToolInvocation invocation)
        => _rules.Any(rule => rule.Decision == decision && rule.Matches(invocation));
}
