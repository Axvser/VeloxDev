using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The complete set of arrivals a node receives in one drive.
/// </summary>
/// <remarks>
/// <para>
/// This is the unified input shape: a node sees every arrival in <see cref="Arrivals"/>, while
/// <see cref="TryGetNode"/> and <see cref="TryGetEdge"/> are node-keyed and edge-keyed projections over the same
/// set. Neither projection hides another arrival, so a source that feeds the node twice is visible as an
/// ambiguity instead of a silently overwritten value.
/// </para>
/// <para>
/// A default-constructed value is <see cref="Empty"/>; its <see cref="Activation"/> is an empty mask, so the
/// struct is safe to consume without initialization.
/// </para>
/// <para>
/// <see cref="IsJoin"/> and <see cref="DeclaredCount"/> describe the node's declared input shape. They do not
/// follow <see cref="Count"/>: a join with one active arrival stays a join, so the node can still tell which
/// edge won.
/// </para>
/// </remarks>
public readonly struct NodeInput
{
    private readonly InputArrival _single;
    private readonly IReadOnlyList<InputArrival>? _arrivals;
    private readonly int _count;
    private readonly bool _isJoin;
    private readonly int _declaredCount;
    private readonly IActivationMask? _activation;

    private NodeInput(InputArrival single, IReadOnlyList<InputArrival>? arrivals, int count, bool isJoin, int declaredCount)
    {
        _single = single;
        _arrivals = arrivals;
        _count = count;
        _isJoin = isJoin;
        _declaredCount = declaredCount;
        _activation = null;
    }

    /// <summary>An input with no arrivals, shaped as a plain (non-join) input.</summary>
    public static NodeInput Empty => default;

    /// <summary>Creates a plain input holding exactly one arrival.</summary>
    /// <param name="arrival">The arrival to hold.</param>
    /// <returns>
    /// An input whose <see cref="Count"/> is one, <see cref="IsJoin"/> is <see langword="false"/>, and
    /// <see cref="DeclaredCount"/> is one.
    /// </returns>
    public static NodeInput Single(InputArrival arrival)
        => new(arrival, new SingleArrivalList(arrival), 1, isJoin: false, declaredCount: 1);

    /// <summary>Creates a join input from an arrival list.</summary>
    /// <param name="arrivals">The active arrivals; the input keeps its own copy.</param>
    /// <param name="declaredCount">
    /// The number of inputs the node declares. A negative value means the active arrival count.
    /// </param>
    /// <returns>
    /// A join input with the same arrivals in the same order. The shape never collapses: zero or one active
    /// arrival still yields <see cref="IsJoin"/> <see langword="true"/> and keeps the declared count.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="arrivals"/> is <see langword="null"/>.</exception>
    public static NodeInput Many(IReadOnlyList<InputArrival> arrivals, int declaredCount = -1)
    {
        if (arrivals is null)
            throw new ArgumentNullException(nameof(arrivals));

        var declared = declaredCount >= 0 ? declaredCount : arrivals.Count;

        if (arrivals.Count == 1)
            return new(arrivals[0], new SingleArrivalList(arrivals[0]), 1, isJoin: true, declared);

        if (arrivals.Count == 0)
            return new(default, null, 0, isJoin: true, declared);

        // 调用方的列表可能在构造后被修改，复制一份再交给只读包装。
        var copy = new InputArrival[arrivals.Count];
        for (var i = 0; i < copy.Length; i++)
            copy[i] = arrivals[i];

        return new(default, new ReadOnlyCollection<InputArrival>(copy), copy.Length, isJoin: true, declared);
    }

    /// <summary>The number of active arrivals.</summary>
    public int Count => _count;

    /// <summary>Whether the input is the join shape rather than a plain single-input shape.</summary>
    /// <remarks>
    /// A join stays a join even when only one arrival is active; use <see cref="Count"/> to read activity.
    /// </remarks>
    public bool IsJoin => _isJoin;

    /// <summary>The number of inputs the node declares for this drive.</summary>
    /// <remarks>
    /// For <see cref="Single"/> it is one and for <see cref="Empty"/> it is zero; for <see cref="Many"/> it is the
    /// caller's declared count, or the active arrival count when none was declared.
    /// </remarks>
    public int DeclaredCount => _declaredCount;

    /// <summary>Whether the input has no arrivals.</summary>
    public bool IsEmpty => _count == 0;

    /// <summary>Whether the input has exactly one arrival.</summary>
    public bool IsSingle => _count == 1;

    /// <summary>The value of the only arrival.</summary>
    /// <exception cref="InvalidOperationException">
    /// <see cref="Count"/> is not one. Ambiguous input has no single value to return.
    /// </exception>
    public object? Value
    {
        get
        {
            if (_count != 1)
                throw new InvalidOperationException(
                    $"NodeInput.Value requires exactly one arrival; this input has {_count}.");

            return _single.Value;
        }
    }

    /// <summary>The arrivals in delivery order.</summary>
    /// <remarks>
    /// The returned list is immutable and cached on the input; reading it does not allocate.
    /// </remarks>
    public IReadOnlyList<InputArrival> Arrivals => _count == 0 ? Array.Empty<InputArrival>() : _arrivals!;

    /// <summary>The activation mask that accompanies the drive.</summary>
    /// <remarks>An unset mask reads as <see cref="ActivationMask.Empty"/>.</remarks>
    public IActivationMask Activation
    {
        get => _activation ?? ActivationMask.Empty;
        init => _activation = value;
    }

    /// <summary>Reads the value delivered by <paramref name="source"/>.</summary>
    /// <param name="source">
    /// The producing node. <see langword="null"/> is not a node and never matches an entry seed.
    /// </param>
    /// <param name="value">The delivered value when the lookup succeeds.</param>
    /// <returns>
    /// <see langword="true"/> when exactly one arrival has <paramref name="source"/> as its
    /// <see cref="InputArrival.Source"/>; <see langword="false"/> for zero or several such arrivals.
    /// </returns>
    public bool TryGetNode(INodeComponent source, out object? value)
    {
        value = null;
        if (source is null)
            return false;

        var arrivals = Arrivals;
        var found = false;

        for (var i = 0; i < arrivals.Count; i++)
        {
            var arrival = arrivals[i];
            if (!ReferenceEquals(arrival.Source, source))
                continue;

            if (found)
            {
                // 同一来源投递多次时没有唯一值，宁可报告不确定也不覆盖。
                value = null;
                return false;
            }

            found = true;
            value = arrival.Value;
        }

        return found;
    }

    /// <summary>Reads the value delivered on <paramref name="edgeId"/>.</summary>
    /// <param name="edgeId">The plan edge id.</param>
    /// <param name="value">The delivered value when the lookup succeeds.</param>
    /// <returns>
    /// <see langword="true"/> when exactly one arrival has <paramref name="edgeId"/> as its
    /// <see cref="InputArrival.EdgeId"/>; <see langword="false"/> for zero or several such arrivals.
    /// </returns>
    public bool TryGetEdge(int edgeId, out object? value)
    {
        value = null;
        var arrivals = Arrivals;
        var found = false;

        for (var i = 0; i < arrivals.Count; i++)
        {
            var arrival = arrivals[i];
            if (arrival.EdgeId != edgeId)
                continue;

            if (found)
            {
                value = null;
                return false;
            }

            found = true;
            value = arrival.Value;
        }

        return found;
    }

    // 单元素只读列表：构造时分配一次，Arrivals 每次读取返回同一实例。
    private sealed class SingleArrivalList : IReadOnlyList<InputArrival>
    {
        private readonly InputArrival _arrival;

        public SingleArrivalList(InputArrival arrival) => _arrival = arrival;

        public int Count => 1;

        public InputArrival this[int index]
            => index == 0 ? _arrival : throw new ArgumentOutOfRangeException(nameof(index));

        public IEnumerator<InputArrival> GetEnumerator()
        {
            yield return _arrival;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
