using System.Numerics;

namespace Curio.Core.Search;

/// <summary>An immutable set of file ids: a sorted array when sparse, a bitset when that is smaller. Safe to read from any thread.</summary>
public sealed class FileSet
{
    public static FileSet Empty { get; } = new([], null, 0);

    private readonly int[] _ids;       // sorted; used when _bits is null
    private readonly ulong[]? _bits;   // no zero word at the end

    private FileSet(int[] ids, ulong[]? bits, int count) => (_ids, _bits, Count) = (ids, bits, count);

    public int Count { get; }

    public long Bytes => 64 + (_bits is null ? _ids.Length * 4L : _bits.Length * 8L);

    /// <param name="ids">Ascending, without repeats.</param>
    /// <exception cref="OverflowException">An id is negative or above <see cref="int.MaxValue"/>: never cut short.</exception>
    public static FileSet FromSorted(IReadOnlyList<long> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var sorted = new int[ids.Count];
        for (var i = 0; i < sorted.Length; i++)
        {
            sorted[i] = checked((int)ids[i]);
            if (sorted[i] < 0) throw new OverflowException("A file id is negative.");
            if (i > 0 && sorted[i] <= sorted[i - 1]) throw new ArgumentException("The ids must ascend.", nameof(ids));
        }

        return Of(sorted);
    }

    public bool Contains(long id)
    {
        if (_bits is null) return id is >= 0 and <= int.MaxValue && Array.BinarySearch(_ids, (int)id) >= 0;
        var word = id >> 6;
        return id >= 0 && word < _bits.Length && (_bits[word] & (1UL << (int)(id & 63))) != 0;
    }

    public FileSet And(FileSet other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (_bits is not null && other._bits is not null)
        {
            var words = new ulong[Math.Min(_bits.Length, other._bits.Length)];
            for (var i = 0; i < words.Length; i++) words[i] = _bits[i] & other._bits[i];
            return Of(words);
        }

        var (few, many) = _bits is null && (other._bits is not null || Count <= other.Count) ? (this, other) : (other, this);
        return Of(Array.FindAll(few._ids, id => many.Contains(id)));
    }

    public FileSet AndNot(FileSet other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (_bits is null) return Of(Array.FindAll(_ids, id => !other.Contains(id)));
        var words = (ulong[])_bits.Clone();
        if (other._bits is null)
        {
            foreach (var id in other._ids)
                if (id >> 6 < words.Length) words[id >> 6] &= ~(1UL << (id & 63));
        }
        else
        {
            for (var i = 0; i < Math.Min(words.Length, other._bits.Length); i++) words[i] &= ~other._bits[i];
        }

        return Of(words);
    }

    public FileSet Or(FileSet other) => Union([this, other]);

    public static FileSet Union(IReadOnlyCollection<FileSet> sets)
    {
        ArgumentNullException.ThrowIfNull(sets);
        var some = sets.Where(s => s.Count > 0).ToList();
        if (some.Count == 0) return Empty;
        if (some.Count == 1) return some[0];
        var words = new ulong[some.Max(s => s._bits?.Length ?? (s._ids[^1] >> 6) + 1)];
        foreach (var set in some)
        {
            if (set._bits is null) foreach (var id in set._ids) words[id >> 6] |= 1UL << (id & 63);
            else for (var i = 0; i < set._bits.Length; i++) words[i] |= set._bits[i];
        }

        return Of(words);
    }

    public int[] ToArray()
    {
        if (_bits is null) return [.. _ids];
        var ids = new int[Count];
        var n = 0;
        for (var i = 0; i < _bits.Length; i++)
            for (var word = _bits[i]; word != 0; word &= word - 1) ids[n++] = (i << 6) + BitOperations.TrailingZeroCount(word);
        return ids;
    }

    private static FileSet Of(int[] sorted)
    {
        if (sorted.Length == 0) return Empty;
        var length = (sorted[^1] >> 6) + 1;
        if (sorted.Length * 4L <= length * 8L) return new FileSet(sorted, null, sorted.Length);
        var words = new ulong[length];
        foreach (var id in sorted) words[id >> 6] |= 1UL << (id & 63);
        return new FileSet([], words, sorted.Length);
    }

    private static FileSet Of(ulong[] words)
    {
        var length = words.Length;
        while (length > 0 && words[length - 1] == 0) length--;
        var count = 0;
        foreach (var word in words.AsSpan(0, length)) count += BitOperations.PopCount(word);
        if (count == 0) return Empty;
        var set = new FileSet([], length == words.Length ? words : words[..length], count);
        return count * 4L <= length * 8L ? new FileSet(set.ToArray(), null, count) : set;
    }
}
