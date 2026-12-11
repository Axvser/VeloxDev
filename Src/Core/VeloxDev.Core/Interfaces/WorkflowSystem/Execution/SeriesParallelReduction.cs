using System.Collections.Generic;
using System.Collections.ObjectModel;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The result of a two-terminal series-parallel reduction of an <see cref="IGraphTopology"/>.
/// </summary>
/// <remarks>
/// <para>
/// The reduction adds a virtual source before every entry and a virtual sink after every sink, then repeatedly folds
/// parallel edges and contracts internal vertices whose in-degree and out-degree are both one. The topology is
/// series-parallel exactly when every original vertex is contracted and a single source-to-sink edge remains; that
/// edge's tree is <see cref="Root"/>.
/// </para>
/// <para>
/// A failed reduction is not an error: it reports the vertices that could not be contracted through
/// <see cref="UnreducedNodeIndices"/>, which the analyzer uses for diagnostics. A graph over
/// <see cref="WorkflowCompileOptions.MaxAnalyzedNodes"/> is also refused, with <see cref="LimitExceeded"/> set instead of
/// attempting an unbounded reduction.
/// </para>
/// </remarks>
public sealed class SeriesParallelReduction
{
    internal SeriesParallelReduction(
        bool isSeriesParallel,
        SeriesParallelReductionNode? root,
        int nodeCount,
        int edgeCount,
        IReadOnlyList<int> unreducedNodeIndices,
        bool limitExceeded = false)
    {
        IsSeriesParallel = isSeriesParallel;
        Root = root;
        NodeCount = nodeCount;
        EdgeCount = edgeCount;
        UnreducedNodeIndices = new ReadOnlyCollection<int>(new List<int>(unreducedNodeIndices));
        LimitExceeded = limitExceeded;
    }

    /// <summary>Whether the analyzed topology reduces to a single two-terminal series-parallel composition.</summary>
    public bool IsSeriesParallel { get; }

    /// <summary>The reduction tree of the surviving source-to-sink edge; <see langword="null"/> when the reduction failed.</summary>
    public SeriesParallelReductionNode? Root { get; }

    /// <summary>The number of original topology nodes.</summary>
    public int NodeCount { get; }

    /// <summary>The number of original topology edges.</summary>
    public int EdgeCount { get; }

    /// <summary>The vertices that did not contract, as topology discovery indices; empty on success.</summary>
    public IReadOnlyList<int> UnreducedNodeIndices { get; }

    /// <summary>
    /// Whether the reduction was refused because the topology exceeds
    /// <see cref="WorkflowCompileOptions.MaxAnalyzedNodes"/> rather than because it is not series-parallel.
    /// </summary>
    public bool LimitExceeded { get; }
}
