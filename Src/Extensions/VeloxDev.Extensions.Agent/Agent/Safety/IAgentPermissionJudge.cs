using System;

namespace VeloxDev.AI.Safety;

/// <summary>
/// Decides calls the permission rules do not settle, after the permission-set check.
/// </summary>
/// <remarks>
/// Register one through the tree's graph scope. It is consulted only after a matching permission rule and
/// the policy groups, and a judge that throws is treated as a denial.
/// </remarks>
public interface IAgentPermissionJudge
{
    /// <summary>Decides one call.</summary>
    /// <param name="invocation">The call about to run.</param>
    /// <returns>What to do with it.</returns>
    PermissionDecision Judge(ToolInvocation invocation);
}

/// <summary>Wraps a delegate as an <see cref="IAgentPermissionJudge"/>.</summary>
public sealed class DelegateAgentPermissionJudge : IAgentPermissionJudge
{
    private readonly Func<ToolInvocation, PermissionDecision> judge;

    /// <summary>Creates the adapter.</summary>
    /// <param name="judge">The delegate to run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="judge"/> is <see langword="null"/>.</exception>
    public DelegateAgentPermissionJudge(Func<ToolInvocation, PermissionDecision> judge)
        => this.judge = judge ?? throw new ArgumentNullException(nameof(judge));

    /// <inheritdoc />
    public PermissionDecision Judge(ToolInvocation invocation) => judge(invocation);
}
