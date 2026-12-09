using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;

namespace VeloxDev.AI;

/// <summary>
/// Contributes <see cref="AITool"/> instances to every workflow agent scope over a bound tree.
/// </summary>
/// <remarks>
/// <para>
/// Register one through the tree's graph scope (<c>GraphServices.AddSingleton&lt;IAgentToolProvider, ...&gt;</c>)
/// and it is materialized into the scope's ordinary custom-tool groups the first time the scope needs a tool
/// list or prompt. That keeps the contributed tools on the same path as <see cref="Workflow.WorkflowAgentScope.WithTools"/>:
/// tracked wrapping, call accounting, UI-thread marshalling, dirty marking, sub-agent grants and prompt text
/// all apply without a second mechanism.
/// </para>
/// <para>
/// A provider is resolved once per scope. The tools it returns should be stable for the life of that scope;
/// returning fresh instances on every call is supported but they are registered only once.
/// </para>
/// </remarks>
public interface IAgentToolProvider
{
    /// <summary>Creates the tools this provider contributes.</summary>
    /// <returns>The tools; an empty list contributes nothing.</returns>
    IReadOnlyList<AITool> CreateTools();

    /// <summary>Guidance placed in the system prompt beside these tools, or <see langword="null"/>.</summary>
    string? PromptContext { get; }

    /// <summary>
    /// Whether the tools are read-only. Query-only tools are not charged against the write budget and do not
    /// mark the tree dirty.
    /// </summary>
    bool QueryOnly { get; }
}

/// <summary>Wraps delegates as an <see cref="IAgentToolProvider"/>.</summary>
public sealed class DelegateAgentToolProvider : IAgentToolProvider
{
    private readonly Func<IReadOnlyList<AITool>> createTools;

    /// <summary>Creates a provider over the given delegates.</summary>
    /// <param name="createTools">Creates the contributed tools.</param>
    /// <param name="promptContext">Optional prompt guidance for the tools.</param>
    /// <param name="queryOnly">Whether the tools are read-only.</param>
    /// <exception cref="ArgumentNullException"><paramref name="createTools"/> is <see langword="null"/>.</exception>
    public DelegateAgentToolProvider(
        Func<IReadOnlyList<AITool>> createTools,
        string? promptContext = null,
        bool queryOnly = false)
    {
        this.createTools = createTools ?? throw new ArgumentNullException(nameof(createTools));
        PromptContext = promptContext;
        QueryOnly = queryOnly;
    }

    /// <inheritdoc />
    public IReadOnlyList<AITool> CreateTools() => createTools();

    /// <inheritdoc />
    public string? PromptContext { get; }

    /// <inheritdoc />
    public bool QueryOnly { get; }
}
