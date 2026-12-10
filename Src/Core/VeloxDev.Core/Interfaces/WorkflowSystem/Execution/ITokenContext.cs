namespace VeloxDev.WorkflowSystem;

/// <summary>
/// An optional node-facing view of the token that is driving the current node.
/// </summary>
/// <remarks>
/// <para>
/// It is deliberately not a member of <see cref="ITaskContext"/> or <see cref="IRuntimeContext"/>: adding one would
/// break every external implementation. A node opts in with <c>context is ITokenContext</c>.
/// </para>
/// <para>
/// A general executor supplies this view while it drives a node sequentially. A parallel branch may not expose it,
/// because the token is per-drive state.
/// </para>
/// </remarks>
public interface ITokenContext
{
    /// <summary>The current token id, or <c>-1</c> when the drive is not token-scoped.</summary>
    long TokenId { get; }

    /// <summary>The token that entered the graph, or <c>-1</c>.</summary>
    long RootTokenId { get; }

    /// <summary>The loop iteration this token belongs to; zero outside loops.</summary>
    int Iteration { get; }

    /// <summary>The redirect pass this token belongs to.</summary>
    int PassEpoch { get; }

    /// <summary>Reads the value delivered on <paramref name="edgeId"/> for the current drive.</summary>
    /// <param name="edgeId">The plan edge id.</param>
    /// <param name="value">The value, when the edge fed this drive.</param>
    /// <returns><see langword="true"/> when the edge fed this drive.</returns>
    bool TryGetEdgeValue(int edgeId, out object? value);
}
