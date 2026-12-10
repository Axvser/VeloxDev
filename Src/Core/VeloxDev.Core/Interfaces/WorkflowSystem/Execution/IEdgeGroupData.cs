using System.Collections.Generic;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// A group-data view that can also be read by edge identity, for plans where one source node feeds a join through
/// more than one edge or where a node is revisited by a loop.
/// </summary>
/// <remarks>
/// It extends <see cref="IGroupData"/>, so a node that only understands the node-keyed view keeps working. The
/// executor injects this shape only on the general/cyclic path; a PNFJ join still receives the plain node-keyed
/// <see cref="IGroupData"/>.
/// </remarks>
public interface IEdgeGroupData : IGroupData
{
    /// <summary>The edge ids carried by this group, in plan order.</summary>
    IReadOnlyList<int> EdgeIds { get; }

    /// <summary>The tokens that fed this group, in arrival order.</summary>
    IReadOnlyList<WorkflowToken> Tokens { get; }

    /// <summary>Reads the value delivered on <paramref name="edgeId"/>.</summary>
    /// <param name="edgeId">The plan edge id.</param>
    /// <param name="value">The value, when the edge is present.</param>
    /// <returns><see langword="true"/> when the edge fed this group.</returns>
    bool TryGetEdgeValue(int edgeId, out object? value);
}
