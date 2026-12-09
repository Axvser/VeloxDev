using System;

namespace VeloxDev.AI.Safety;

/// <summary>
/// Decides calls the permission rules and mode do not settle, in <see cref="AgentPermissionMode.Auto"/>.
/// </summary>
/// <remarks>
/// Register one through the tree's graph scope to supply the default judge for every scope over that tree.
/// An explicit <c>WithPermissionJudge</c> call still wins, and a judge is never consulted in a mode other
/// than <see cref="AgentPermissionMode.Auto"/>. A judge that throws is treated as a denial.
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
