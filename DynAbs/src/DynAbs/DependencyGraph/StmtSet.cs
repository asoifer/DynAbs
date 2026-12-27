using System;
using System.Collections.Generic;
using System.Numerics;

namespace DynAbs;

/// <summary>
/// Immutable set of statement indexes, stored as a bitmap without trailing zeros
/// </summary>
sealed class StmtSet : IEquatable<StmtSet>
{
    public static readonly StmtSet Empty = new StmtSet(Array.Empty<ulong>());

    readonly ulong[] words;
    readonly int hash;
    public int Count { get; }

    StmtSet(ulong[] words)
    {
        this.words = words;
        var hashCode = new HashCode();
        foreach (var word in words)
        {
            hashCode.Add(word);
            Count += BitOperations.PopCount(word);
        }
        hash = hashCode.ToHashCode();
    }

    /// <summary>
    /// Returns the union of the sets plus one more index
    /// </summary>
    public static StmtSet Union(int index, IEnumerable<StmtSet> sets)
    {
        var union = new ulong[index / 64 + 1];
        union[index / 64] = 1UL << (index % 64);
        foreach (var set in sets)
        {
            if (set.words.Length > union.Length)
                Array.Resize(ref union, set.words.Length);
            for (var i = 0; i < set.words.Length; i++)
                union[i] |= set.words[i];
        }
        return new StmtSet(union);
    }

    public static StmtSet Union(IEnumerable<StmtSet> sets)
    {
        var union = Array.Empty<ulong>();
        foreach (var set in sets)
        {
            if (set.words.Length > union.Length)
                Array.Resize(ref union, set.words.Length);
            for (var i = 0; i < set.words.Length; i++)
                union[i] |= set.words[i];
        }
        return new StmtSet(union);
    }

    public bool IsSubsetOf(StmtSet other)
    {
        if (Count > other.Count || words.Length > other.words.Length)
            return false;
        for (var i = 0; i < words.Length; i++)
            if ((words[i] & ~other.words[i]) != 0)
                return false;
        return true;
    }

    public IEnumerable<int> Indexes()
    {
        for (var i = 0; i < words.Length; i++)
            for (var word = words[i]; word != 0; word &= word - 1)
                yield return i * 64 + BitOperations.TrailingZeroCount(word);
    }

    public bool Equals(StmtSet other) =>
        other != null && hash == other.hash && words.AsSpan().SequenceEqual(other.words);

    public override bool Equals(object obj) => Equals(obj as StmtSet);

    public override int GetHashCode() => hash;
}
