using System;
using Microsoft.Agents.AI;
using VeloxDev.AI.Workflow;

namespace VeloxDev.AI.SubAgents;

/// <summary>Builds the agent a sub-agent scope runs for one child.</summary>
/// <remarks>
/// <para>
/// Register one through the tree's graph scope and call <c>WorkflowAgentScope.WithSubAgents()</c> without an
/// argument; or pass one to <c>SubAgentScope.FromFactory</c>. The factory receives the child's own scope,
/// which already carries that child's narrowed tools, skills and MCP servers.
/// </para>
/// <para>
/// The library never holds a chat client of its own: mapping a requested model to a client stays here.
/// </para>
/// </remarks>
public interface ISubAgentAgentFactory
{
    /// <summary>Builds the agent for one child scope.</summary>
    /// <param name="scope">The child's scope.</param>
    /// <param name="model">The model the spawn requested, or <see langword="null"/> for the host's default.</param>
    /// <returns>A runnable agent over <paramref name="scope"/>.</returns>
    AIAgent Create(WorkflowAgentScope scope, string? model);
}

/// <summary>Wraps a delegate as an <see cref="ISubAgentAgentFactory"/>.</summary>
public sealed class DelegateSubAgentAgentFactory : ISubAgentAgentFactory
{
    private readonly Func<WorkflowAgentScope, string?, AIAgent> factory;

    /// <summary>Creates the adapter.</summary>
    /// <param name="factory">The delegate to run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
    public DelegateSubAgentAgentFactory(Func<WorkflowAgentScope, string?, AIAgent> factory)
        => this.factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <inheritdoc />
    public AIAgent Create(WorkflowAgentScope scope, string? model) => factory(scope, model);
}
