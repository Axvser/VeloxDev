using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// One node of a two-terminal series-parallel reduction tree.
/// </summary>
/// <remarks>
/// The tree is produced by the built-in analyzer together with a <see cref="SeriesParallelReduction"/>; hosts that
/// only consume an analysis read it through <see cref="GraphAnalysis.SeriesParallelReduction"/>. The concrete
/// shapes are <see cref="SeriesParallelLeaf"/>, <see cref="SeriesParallelSeries"/> and
/// <see cref="SeriesParallelParallel"/>.
/// </remarks>
public abstract class SeriesParallelReductionNode
{
    // 只有本程序集内的归约器与三个封闭形状可以构造树；外部只读。
    internal SeriesParallelReductionNode()
    {
    }
}

/// <summary>One edge of the reduced multigraph.</summary>
/// <remarks>
/// A leaf whose <see cref="EdgeId"/> is non-negative names an original edge of the analyzed
/// <see cref="IGraphTopology"/> by its discovery index. A negative <see cref="EdgeId"/> is a synthetic edge of the
/// virtual source or sink added by the reduction; <see cref="SenderIndex"/> and <see cref="ReceiverIndex"/> index
/// the node array and may name the virtual vertices at positions <c>NodeCount</c> and <c>NodeCount + 1</c>.
/// </remarks>
public sealed class SeriesParallelLeaf : SeriesParallelReductionNode
{
    /// <summary>Creates a leaf.</summary>
    /// <param name="edgeId">The original edge index, or a negative value for a synthetic edge.</param>
    /// <param name="senderIndex">The sender's topology discovery index.</param>
    /// <param name="receiverIndex">The receiver's topology discovery index.</param>
    public SeriesParallelLeaf(int edgeId, int senderIndex, int receiverIndex)
    {
        EdgeId = edgeId;
        SenderIndex = senderIndex;
        ReceiverIndex = receiverIndex;
    }

    /// <summary>The original edge index; negative for a virtual source/sink edge.</summary>
    public int EdgeId { get; }

    /// <summary>The sender's topology discovery index.</summary>
    public int SenderIndex { get; }

    /// <summary>The receiver's topology discovery index.</summary>
    public int ReceiverIndex { get; }
}

/// <summary>A series composition: <see cref="Left"/> followed by <see cref="Right"/>.</summary>
public sealed class SeriesParallelSeries : SeriesParallelReductionNode
{
    /// <summary>Creates a series composition.</summary>
    /// <param name="left">The first part.</param>
    /// <param name="right">The part that follows <paramref name="left"/>.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public SeriesParallelSeries(SeriesParallelReductionNode left, SeriesParallelReductionNode right)
    {
        Left = left ?? throw new ArgumentNullException(nameof(left));
        Right = right ?? throw new ArgumentNullException(nameof(right));
    }

    /// <summary>The first part of the composition.</summary>
    public SeriesParallelReductionNode Left { get; }

    /// <summary>The part that follows <see cref="Left"/>.</summary>
    public SeriesParallelReductionNode Right { get; }
}

/// <summary>A parallel composition of two or more alternatives between the same pair of vertices.</summary>
public sealed class SeriesParallelParallel : SeriesParallelReductionNode
{
    /// <summary>Creates a parallel composition.</summary>
    /// <param name="alternatives">The alternatives, in edge discovery order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="alternatives"/> is <see langword="null"/>.</exception>
    public SeriesParallelParallel(IReadOnlyList<SeriesParallelReductionNode> alternatives)
    {
        if (alternatives is null) throw new ArgumentNullException(nameof(alternatives));

        var copy = new List<SeriesParallelReductionNode>(alternatives.Count);
        foreach (var alternative in alternatives)
            copy.Add(alternative ?? throw new ArgumentNullException(nameof(alternatives)));

        Alternatives = new ReadOnlyCollection<SeriesParallelReductionNode>(copy);
    }

    /// <summary>The alternatives, in edge discovery order.</summary>
    public IReadOnlyList<SeriesParallelReductionNode> Alternatives { get; }
}
