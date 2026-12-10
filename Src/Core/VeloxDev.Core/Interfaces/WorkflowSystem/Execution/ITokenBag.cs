using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// A collection of tokens waiting to be consumed by a node or loop region.
/// </summary>
/// <remarks>
/// The bag is execution state, not a plan value. Implementations need not be thread-safe; a general executor
/// accesses it from its own scheduling loop.
/// </remarks>
public interface ITokenBag
{
    /// <summary>The tokens currently held, in arrival order.</summary>
    IReadOnlyList<WorkflowToken> Tokens { get; }

    /// <summary>The number of tokens currently held.</summary>
    int Count { get; }

    /// <summary>Adds a token to the bag.</summary>
    /// <param name="token">The token to add.</param>
    void Add(WorkflowToken token);

    /// <summary>Removes the next token.</summary>
    /// <param name="token">The removed token, when one was available.</param>
    /// <returns><see langword="true"/> when a token was removed.</returns>
    bool TryTake(out WorkflowToken token);

    /// <summary>Removes every token.</summary>
    void Clear();
}
