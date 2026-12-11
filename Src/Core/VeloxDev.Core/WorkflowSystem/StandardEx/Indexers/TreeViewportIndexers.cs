using System;
using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>
/// Indexer sugar over <see cref="ITreeComponent"/>: reads the nodes intersecting a viewport.
/// </summary>
/// <remarks>
/// <para>
/// The indexer is a materialized, read-only projection of <see cref="WorkflowSpatialEx.QueryNodes(ITreeComponent, Viewport)"/>.
/// A zero-sized viewport yields an empty result. A tree whose spatial map was never enabled surfaces the same
/// <see cref="ArgumentNullException"/> the query itself throws rather than silently returning nothing.
/// </para>
/// </remarks>
public static class TreeViewportIndexers
{
    extension(ITreeComponent tree)
    {
        /// <summary>Reads the nodes intersecting <paramref name="viewport"/>.</summary>
        /// <param name="viewport">The rectangle to query, in the frame node anchors are read in.</param>
        /// <returns>A materialized, read-only list of intersecting nodes; empty for an empty viewport.</returns>
        /// <exception cref="ArgumentNullException">The spatial map has not been enabled for the tree.</exception>
        public IReadOnlyList<INodeComponent> this[Viewport viewport]
        {
            get
            {
                var nodes = new List<INodeComponent>(tree.QueryNodes(viewport));
                return nodes.AsReadOnly();
            }
        }
    }
}
