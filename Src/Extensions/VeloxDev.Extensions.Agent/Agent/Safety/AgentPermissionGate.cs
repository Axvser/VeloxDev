using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Configuration;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Tools;

namespace VeloxDev.AI.Safety;

/// <summary>
/// Runtime permission state for a standalone VeloxDev AI surface: a composable permission configuration,
/// and the ToolPipeline gates that enforce it. <see cref="AgentPermissions.Observe"/> is an ordinary optional
/// bit; <see cref="AgentPermissions.None"/> marks hidden policy only.
/// </summary>
public sealed class AgentPermissionGate
{
    private readonly AgentConfigViewModel _config = new();
    private readonly ConditionalWeakTable<ToolInvocation, StrongBox<PermissionDecision>> _decisions = new();
    private volatile AgentPermissionPolicy _policy;

    /// <summary>Raised when the permission policy changes.</summary>
    public event EventHandler? Changed;

    public AgentPermissionGate()
    {
        _policy = BuildPolicy();
        _config.Changed += OnConfigChanged;
    }

    /// <summary>The durable permission configuration; mutate it to change permissions or rules.</summary>
    public AgentConfigViewModel Config => _config;

    /// <summary>The policy in force.</summary>
    public AgentPermissionPolicy Policy => _policy;

    /// <summary>The currently granted permission bits.</summary>
    public AgentPermissions Permissions => _policy.Permissions;

    /// <summary>Whether all bits of <paramref name="required"/> are granted.</summary>
    public bool HasPermission(AgentPermissions required) => _policy.HasPermission(required);

    /// <summary>Evaluates one invocation.</summary>
    public PermissionDecision Evaluate(ToolInvocation invocation) => _policy.Evaluate(invocation);

    /// <summary>Evaluates one invocation once per wrapper call.</summary>
    public PermissionDecision EvaluateOnce(ToolInvocation invocation)
    {
        if (_decisions.TryGetValue(invocation, out var cached)) return cached.Value;

        var decision = _policy.Evaluate(invocation);
        var box = new StrongBox<PermissionDecision>(decision);
        try
        {
            _decisions.Add(invocation, box);
        }
        catch (ArgumentException)
        {
            if (_decisions.TryGetValue(invocation, out var existing)) return existing.Value;
        }
        return decision;
    }

    /// <summary>Forgets a cached decision after the call reached the confirmation hook.</summary>
    public void ClearDecision(ToolInvocation invocation) => _decisions.Remove(invocation);

    /// <summary>Gates a ToolPipeline with this permission policy and an optional confirmation resolver.</summary>
    public void AttachTo(ToolPipeline pipeline, Func<string, string, Task<bool>>? confirmation = null)
    {
        if (pipeline is null) throw new ArgumentNullException(nameof(pipeline));
        pipeline.Refuse = invocation =>
        {
            var decision = EvaluateOnce(invocation);
            if (decision == PermissionDecision.Deny)
                return new AgentToolError(AgentToolErrorCodes.NotAllowed, DescribeRefusal(invocation));
            return null;
        };
        pipeline.Confirm = async (invocation, cancellationToken) =>
        {
            var decision = EvaluateOnce(invocation);
            ClearDecision(invocation);
            if (decision == PermissionDecision.Deny)
                return new AgentToolError(AgentToolErrorCodes.NotAllowed, DescribeRefusal(invocation));
            if (decision == PermissionDecision.Allow) return null;

            var allowed = confirmation is null
                ? false
                : await confirmation(invocation.Name, $"The Agent wants to call the tool '{invocation.Name}'. Required permission: {invocation.RequiredPermissions}.");
            return allowed
                ? null
                : new AgentToolError(
                    AgentToolErrorCodes.NotApproved,
                    $"'{invocation.Name}' was not approved by the user. The call did not run.");
        };
    }

    private AgentPermissionPolicy BuildPolicy()
        => AgentPermissionPolicy.For(_config.Permissions).SetRules(_config.PermissionRules);

    private void OnConfigChanged(object? sender, EventArgs e)
    {
        _policy = BuildPolicy();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private string DescribeRefusal(ToolInvocation invocation)
    {
        var rule = _policy.Rules.FirstOrDefault(r => r.Decision == PermissionDecision.Deny && r.Matches(invocation));
        if (rule is not null)
            return $"'{invocation.Name}' was refused by a host deny rule ('{rule.Pattern}'). The call did not run.";
        return $"'{invocation.Name}' requires permission '{invocation.RequiredPermissions}', which the current permission set ('{_policy.Permissions}') does not grant. The call did not run.";
    }
}
