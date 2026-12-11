using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>
/// Indexer sugar over <see cref="NodeInput"/> for callers that need a value rather than a
/// <see langword="bool"/> + <c>out</c> pair.
/// </summary>
/// <remarks>
/// <para>
/// Both indexers delegate to <see cref="NodeInput.TryGetNode"/> and <see cref="NodeInput.TryGetEdge"/>; the no-throw
/// contract stays canonical. The indexers exist only to turn a failed projection into an exception, so
/// an ambiguous source or edge is reported the same way as an absent one — there is no unique value to return.
/// </para>
/// </remarks>
public static class NodeInputIndexerExtensions
{
    extension(NodeInput input)
    {
        /// <summary>Reads the value delivered by <paramref name="source"/>.</summary>
        /// <param name="source">The producing node, matched by reference.</param>
        /// <returns>The single arrival's value; <see langword="null"/> is a valid value.</returns>
        /// <exception cref="KeyNotFoundException">
        /// No arrival or more than one arrival has <paramref name="source"/> as its source.
        /// </exception>
        public object? this[INodeComponent source]
        {
            get
            {
                if (!input.TryGetNode(source, out var value))
                    throw new KeyNotFoundException(
                        $"The input holds no unique arrival from the given source; TryGetNode returned false.");

                return value;
            }
        }

        /// <summary>Reads the value delivered on <paramref name="edgeId"/>.</summary>
        /// <param name="edgeId">The plan edge id.</param>
        /// <returns>The single arrival's value; <see langword="null"/> is a valid value.</returns>
        /// <exception cref="KeyNotFoundException">
        /// No arrival or more than one arrival carries <paramref name="edgeId"/>.
        /// </exception>
        public object? this[int edgeId]
        {
            get
            {
                if (!input.TryGetEdge(edgeId, out var value))
                    throw new KeyNotFoundException(
                        $"The input holds no unique arrival on edge id {edgeId}; TryGetEdge returned false.");

                return value;
            }
        }
    }
}
