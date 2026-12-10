using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// A compact, immutable-at-runtime bitset over a node's incoming edge indices.
/// </summary>
/// <remarks>
/// The compiler builds the mask after it knows which edges exist; the executor only reads it. Graphs with at most
/// 64 incoming edges use one word.
/// </remarks>
public interface IActivationMask
{
    /// <summary>The backing words, least-significant bit first.</summary>
    IReadOnlyList<ulong> Words { get; }

    /// <summary>The number of bits that are set.</summary>
    int Count { get; }

    /// <summary>Whether at least one bit is set.</summary>
    bool Any { get; }

    /// <summary>Whether every bit in the mask's capacity is set.</summary>
    bool All { get; }

    /// <summary>Whether the bit at <paramref name="index"/> is set.</summary>
    /// <param name="index">The zero-based edge index.</param>
    /// <returns><see langword="true"/> when the bit is set.</returns>
    bool IsSet(int index);
}
