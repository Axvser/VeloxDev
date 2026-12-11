using System;
using System.Collections.Generic;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>
/// Indexer sugar over <see cref="GraphPlan"/> for callers that need an entry rather than a
/// <see langword="bool"/> + <c>out</c> pair.
/// </summary>
/// <remarks>
/// <para>
/// The node indexer delegates to <see cref="GraphPlan.TryGetNodePlan"/>. The edge indexer is a keyed projection
/// over <see cref="GraphPlan.Edges"/>: <see cref="PlanEdge.Key"/> is the stable structural identity, so a missing
/// key and a duplicated key both throw rather than returning an arbitrary edge.
/// </para>
/// </remarks>
public static class GraphPlanIndexerExtensions
{
    extension(GraphPlan plan)
    {
        /// <summary>Reads the plan entry for <paramref name="node"/>.</summary>
        /// <param name="node">A node of the plan.</param>
        /// <returns>The node's plan entry.</returns>
        /// <exception cref="KeyNotFoundException">The node has no plan entry.</exception>
        public NodePlan this[INodeComponent node]
        {
            get
            {
                if (!plan.TryGetNodePlan(node, out var nodePlan) || nodePlan is null)
                    throw new KeyNotFoundException(
                        "The plan holds no entry for the given node; TryGetNodePlan returned false.");

                return nodePlan;
            }
        }

        /// <summary>Reads the edge whose stable key is <paramref name="edgeKey"/>.</summary>
        /// <param name="edgeKey">The edge key, matched ordinally.</param>
        /// <returns>The edge carrying that key.</returns>
        /// <exception cref="KeyNotFoundException">
        /// No edge or more than one edge carries <paramref name="edgeKey"/>.
        /// </exception>
        public PlanEdge this[string edgeKey]
        {
            get
            {
                PlanEdge? match = null;

                foreach (var edge in plan.Edges)
                {
                    if (edge is null || !string.Equals(edge.Key, edgeKey, StringComparison.Ordinal))
                        continue;

                    if (match is not null)
                        throw new KeyNotFoundException(
                            $"The plan holds more than one edge with key '{edgeKey}'.");

                    match = edge;
                }

                return match ?? throw new KeyNotFoundException(
                    $"The plan holds no edge with key '{edgeKey}'.");
            }
        }
    }
}
