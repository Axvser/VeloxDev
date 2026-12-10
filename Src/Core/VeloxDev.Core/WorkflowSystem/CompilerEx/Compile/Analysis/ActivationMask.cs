using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// A compact bitset over a node's incoming edge indices, built at compile time and read by the executor.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Set"/> exists for the compile-time builder; the executor treats an instance as immutable. A graph
/// with at most 64 incoming edges uses one word.
/// </para>
/// <para>
/// The mask is not thread-safe while it is being built. Once compilation finishes it is only read, so concurrent
/// branch execution may share it.
/// </para>
/// </remarks>
public sealed class ActivationMask : IActivationMask
{
    private ulong[] _words;
    private int _capacity;

    /// <summary>An empty mask.</summary>
    public static ActivationMask Empty { get; } = new(Array.Empty<ulong>(), 0);

    /// <summary>Creates an empty mask for the archive reader.</summary>
    public ActivationMask()
    {
        _words = Array.Empty<ulong>();
    }

    /// <summary>Creates an empty mask sized for <paramref name="capacity"/> incoming edges.</summary>
    /// <param name="capacity">The number of edge indices the mask covers.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative.</exception>
    public ActivationMask(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));

        _capacity = capacity;
        _words = capacity == 0 ? Array.Empty<ulong>() : new ulong[(capacity + 63) / 64];
    }

    /// <summary>Creates a mask from existing words.</summary>
    /// <param name="words">The backing words, least-significant bit first. The array is copied.</param>
    /// <param name="capacity">The number of bits the words represent.</param>
    /// <exception cref="ArgumentNullException"><paramref name="words"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative.</exception>
    public ActivationMask(ulong[] words, int capacity)
    {
        if (words is null)
            throw new ArgumentNullException(nameof(words));
        if (capacity < 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));

        _capacity = capacity;
        var required = capacity == 0 ? 0 : (capacity + 63) / 64;

        // 容量与字数不一致时按容量截断或补零，读取端只信 Capacity。
        _words = new ulong[required];
        Array.Copy(words, _words, Math.Min(words.Length, required));
    }

    /// <summary>The backing words, least-significant bit first.</summary>
    /// <remarks>The returned array is the live backing store; callers must not mutate it after compilation.</remarks>
    public ulong[] Words => _words;

    /// <summary>
    /// The archive form of <see cref="Words"/>: the same bit patterns as signed 64-bit values, since the archive
    /// format has no unsigned scalar. Assigning rebuilds the backing words.
    /// </summary>
    public long[] SerializedWords
    {
        get
        {
            var copy = new long[_words.Length];
            for (var i = 0; i < _words.Length; i++)
                copy[i] = unchecked((long)_words[i]);
            return copy;
        }
        set
        {
            if (value is null)
            {
                _words = Array.Empty<ulong>();
                return;
            }

            _words = new ulong[value.Length];
            for (var i = 0; i < value.Length; i++)
                _words[i] = unchecked((ulong)value[i]);
        }
    }

    /// <summary>The number of edge indices the mask covers.</summary>
    public int Capacity { get => _capacity; set => _capacity = value; }

    /// <summary>The number of bits that are set.</summary>
    public int Count
    {
        get
        {
            // 只数容量内的位：末字超出容量的高位置可能被外部构造器写入。
            var fullWords = _capacity / 64;
            var remaining = _capacity % 64;
            var count = 0;

            for (var i = 0; i < fullWords; i++)
                count += PopCount(_words[i]);
            if (remaining > 0)
                count += PopCount(_words[fullWords] & ((1UL << remaining) - 1));

            return count;
        }
    }

    /// <summary>Whether at least one bit is set.</summary>
    public bool Any => Count > 0;

    /// <summary>Whether every bit in the mask's capacity is set.</summary>
    public bool All => _capacity > 0 && Count == _capacity;

    /// <summary>Sets the bit at <paramref name="index"/>.</summary>
    /// <param name="index">The zero-based edge index.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the mask.</exception>
    public void Set(int index)
    {
        if ((uint)index >= (uint)_capacity)
            throw new ArgumentOutOfRangeException(nameof(index));

        _words[index >> 6] |= 1UL << (index & 63);
    }

    /// <summary>Whether the bit at <paramref name="index"/> is set.</summary>
    /// <param name="index">The zero-based edge index.</param>
    /// <returns><see langword="true"/> when the bit is set; <see langword="false"/> for an out-of-range index.</returns>
    public bool IsSet(int index)
    {
        if ((uint)index >= (uint)_capacity)
            return false;

        return (_words[index >> 6] & (1UL << (index & 63))) != 0;
    }

    IReadOnlyList<ulong> IActivationMask.Words => _words;

    // 手写 popcount：netstandard2.0 没有 BitOperations。
    private static int PopCount(ulong value)
    {
        var count = 0;
        while (value != 0)
        {
            value &= value - 1;
            count++;
        }

        return count;
    }
}
