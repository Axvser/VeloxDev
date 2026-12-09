using System;
using System.Threading.Tasks;

namespace VeloxDev.AI;

/// <summary>Handles the <c>RequestConfirmation</c> interaction tool for every scope over a bound tree.</summary>
/// <remarks>
/// Register one through the tree's graph scope. An explicitly registered <c>WithConfirmationHandler</c>
/// delegate still wins; without either, the tool is not offered.
/// </remarks>
public interface IAgentConfirmationHandler
{
    /// <summary>Asks for approval and sets <see cref="AgentConfirmationEventArgs.Result"/> before completing.</summary>
    /// <param name="args">The operation to approve.</param>
    Task HandleAsync(AgentConfirmationEventArgs args);
}

/// <summary>Handles the <c>RequestSelection</c> interaction tool for every scope over a bound tree.</summary>
/// <remarks>
/// Register one through the tree's graph scope. An explicitly registered <c>WithSelectionHandler</c>
/// delegate still wins; without either, the tool is not offered.
/// </remarks>
public interface IAgentSelectionHandler
{
    /// <summary>Asks the user to choose and sets the selection fields before completing.</summary>
    /// <param name="args">The prompt and options.</param>
    Task HandleAsync(AgentSelectionEventArgs args);
}

/// <summary>Wraps a delegate as an <see cref="IAgentConfirmationHandler"/>.</summary>
public sealed class DelegateAgentConfirmationHandler : IAgentConfirmationHandler
{
    private readonly Func<AgentConfirmationEventArgs, Task> handler;

    /// <summary>Creates the adapter.</summary>
    /// <param name="handler">The delegate to run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <see langword="null"/>.</exception>
    public DelegateAgentConfirmationHandler(Func<AgentConfirmationEventArgs, Task> handler)
        => this.handler = handler ?? throw new ArgumentNullException(nameof(handler));

    /// <inheritdoc />
    public Task HandleAsync(AgentConfirmationEventArgs args) => handler(args);
}

/// <summary>Wraps a delegate as an <see cref="IAgentSelectionHandler"/>.</summary>
public sealed class DelegateAgentSelectionHandler : IAgentSelectionHandler
{
    private readonly Func<AgentSelectionEventArgs, Task> handler;

    /// <summary>Creates the adapter.</summary>
    /// <param name="handler">The delegate to run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <see langword="null"/>.</exception>
    public DelegateAgentSelectionHandler(Func<AgentSelectionEventArgs, Task> handler)
        => this.handler = handler ?? throw new ArgumentNullException(nameof(handler));

    /// <inheritdoc />
    public Task HandleAsync(AgentSelectionEventArgs args) => handler(args);
}
