using System;
using Microsoft.Agents.AI;

namespace VeloxDev.AI.Workflow;

/// <summary>
/// Contributes an <see cref="AIContextProvider"/> to every workflow agent scope over a bound tree.
/// </summary>
/// <remarks>
/// <para>
/// Register one through the tree's graph scope. The scope creates the provider from
/// <c>CreateContextProviders</c>, after its own providers and after any explicitly registered
/// <c>WithContextProvider</c> factories, in registration order.
/// </para>
/// <para>
/// Do not contribute tool names the scope already provides: the framework unions tool lists without
/// deduplicating them by name.
/// </para>
/// </remarks>
public interface IAgentContextProviderFactory
{
    /// <summary>Creates a provider for <paramref name="scope"/>.</summary>
    /// <param name="scope">The scope the provider serves.</param>
    /// <returns>The provider.</returns>
    AIContextProvider Create(WorkflowAgentScope scope);
}

/// <summary>Wraps a delegate as an <see cref="IAgentContextProviderFactory"/>.</summary>
public sealed class DelegateAgentContextProviderFactory : IAgentContextProviderFactory
{
    private readonly Func<WorkflowAgentScope, AIContextProvider> factory;

    /// <summary>Creates the adapter.</summary>
    /// <param name="factory">The delegate to run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
    public DelegateAgentContextProviderFactory(Func<WorkflowAgentScope, AIContextProvider> factory)
        => this.factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <inheritdoc />
    public AIContextProvider Create(WorkflowAgentScope scope) => factory(scope);
}
