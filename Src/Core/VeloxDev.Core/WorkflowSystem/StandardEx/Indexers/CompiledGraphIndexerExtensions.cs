using System.Collections.Generic;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>
/// Indexer sugar over <see cref="CompiledGraph"/> for callers that need an entry rather than a
/// <see langword="bool"/> + <c>out</c> pair.
/// </summary>
/// <remarks>
/// The indexer delegates to <see cref="CompiledGraph.TryGetNodePlan"/>; a graph restored from a document carries
/// no plan, so every node lookup on it throws instead of returning an empty entry.
/// </remarks>
public static class CompiledGraphIndexerExtensions
{
    extension(CompiledGraph graph)
    {
        /// <summary>Reads the plan entry the compiler assigned to <paramref name="node"/>.</summary>
        /// <param name="node">A node of this compiled graph.</param>
        /// <returns>The node's plan entry.</returns>
        /// <exception cref="KeyNotFoundException">
        /// The graph carries no plan, or the node has no plan entry.
        /// </exception>
        public NodePlan this[INodeComponent node]
        {
            get
            {
                if (!graph.TryGetNodePlan(node, out var nodePlan) || nodePlan is null)
                    throw new KeyNotFoundException(
                        "The compiled graph holds no plan entry for the given node; TryGetNodePlan returned false.");

                return nodePlan;
            }
        }
    }
}
