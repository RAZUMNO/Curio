using System.Numerics;

namespace TagSystem.Core.Hashing;

/// <summary>A pHash owner: a stored file, or a hash without a file (deleted, held, or not yet committed).</summary>
public readonly record struct PHashRef(long? FileId, Hash256? Sha256);

/// <summary>
/// Near-match scan over every known pHash (spec §5 step 6). 16 bytes per entry: the pHash and a key that is a
/// file id (&gt; 0) or the negated slot of a SHA-256 in a small side list (≤ 0). Thread-safe (reader/writer lock).
/// Add, Promote, Demote and Remove are idempotent, so <c>NearMatchIndex</c> can replay them over a freshly loaded
/// snapshot: adding a file id (or a SHA-256) that is present does nothing, and promoting a hash to a file id that
/// is already present just drops the hash-only entry. File ids must be positive; a ref holds exactly one of the two fields.
/// <para>Memory: 16 bytes per stored-file entry. A remembered hash without a file also needs a side-list slot and a
/// dictionary entry, about 100-120 bytes in all; <see cref="ApproxBytes"/> counts both.</para>
/// <para>
/// <see cref="FindNearest"/> tie rule (independent of insertion order): smallest distance; among equal distances
/// a stored file beats a hash-only entry, then the lowest file id, then the lowest SHA-256 (big-endian order).
/// </para>
/// </summary>
public sealed class HammingIndex(int capacity = 1024) : IDisposable
{
    private readonly ReaderWriterLockSlim _lock = new();
    private ulong[] _hashes = new ulong[Math.Max(16, capacity)];
    private long[] _keys = new long[Math.Max(16, capacity)];
    private int _count;
    private readonly List<Hash256> _side = [];
    private readonly Dictionary<Hash256, int> _slots = [];
    private readonly Stack<int> _freeSide = new();

    public int Count { get { _lock.EnterReadLock(); try { return _count; } finally { _lock.ExitReadLock(); } } }

    public long ApproxBytes
    {
        get
        {
            _lock.EnterReadLock();
            try
            {
                // Arrays 16 B per slot; side list 32 B per slot; dictionary entry 48 B (32 B key, 4 B value, 4 B hash,
                // 4 B next, padded) plus a 4 B bucket per slot; free-slot stack 4 B per slot.
                var dict = _slots.EnsureCapacity(0);
                return (_hashes.LongLength + _keys.LongLength) * 8 + _side.Capacity * 32L + dict * 52L + _freeSide.EnsureCapacity(0) * 4L;
            }
            finally { _lock.ExitReadLock(); }
        }
    }

    public void Dispose() => _lock.Dispose();

    /// <summary>
    /// Bulk-loads an empty index (no duplicate scans: duplicate file ids and SHA-256 entries in the input are dropped
    /// with a transient set). Throws when the index already holds entries.
    /// </summary>
    public void Load(IEnumerable<(ulong Hash, PHashRef Ref)> entries)
    {
        _lock.EnterWriteLock();
        try
        {
            if (_count != 0) throw new InvalidOperationException("Load needs an empty index.");
            HashSet<long> seen = [];
            foreach (var (hash, r) in entries)
            {
                Validate(r);
                if (r.FileId is long id)
                {
                    if (!seen.Add(id)) continue;
                    Append(hash, id);
                }
                else if (!_slots.ContainsKey(r.Sha256!.Value)) Append(hash, -NewSlot(r.Sha256.Value));
            }
        }
        finally { _lock.ExitWriteLock(); }
    }

    private static void Validate(PHashRef r)
    {
        if (r.FileId is null == r.Sha256 is null)
            throw new ArgumentException("PHashRef needs exactly one of a file id or a SHA-256.", nameof(r));
        if (r.FileId is <= 0)
            throw new ArgumentException("A file id must be positive.", nameof(r));
    }

    private void Append(ulong hash, long key)
    {
        if (_count == _hashes.Length)
        {
            Array.Resize(ref _hashes, _count * 2);
            Array.Resize(ref _keys, _count * 2);
        }

        _hashes[_count] = hash;
        _keys[_count] = key;
        _count++;
    }

    private int IndexOfFile(long fileId) => Array.IndexOf(_keys, fileId, 0, _count);

    private void RemoveAt(int i)
    {
        _count--;
        _hashes[i] = _hashes[_count];
        _keys[i] = _keys[_count];
    }

    /// <summary>Adds an entry; a file id or SHA-256 that is already present is left as it is (the first hash wins).</summary>
    public void Add(ulong hash, PHashRef r)
    {
        Validate(r);
        _lock.EnterWriteLock();
        try
        {
            if (r.FileId is long id)
            {
                if (IndexOfFile(id) >= 0) return;
                Append(hash, id);
            }
            else if (!_slots.ContainsKey(r.Sha256!.Value)) Append(hash, -NewSlot(r.Sha256.Value));
        }
        finally { _lock.ExitWriteLock(); }
    }

    public void Promote(Hash256 sha, long fileId)
    {
        if (fileId <= 0) throw new ArgumentException("A file id must be positive.", nameof(fileId));
        _lock.EnterWriteLock();
        try
        {
            if (!_slots.TryGetValue(sha, out var slot)) return;
            var i = Array.IndexOf(_keys, -(long)slot, 0, _count);
            if (i >= 0)
            {
                if (IndexOfFile(fileId) >= 0) RemoveAt(i);   // replay: the file entry is already there
                else _keys[i] = fileId;
            }

            FreeSlot(slot, sha);
        }
        finally { _lock.ExitWriteLock(); }
    }

    public void Demote(long fileId, Hash256 sha)
    {
        if (fileId <= 0) throw new ArgumentException("A file id must be positive.", nameof(fileId));
        _lock.EnterWriteLock();
        try
        {
            var i = IndexOfFile(fileId);
            if (i < 0) return;
            if (_slots.ContainsKey(sha))
            {
                RemoveAt(i);   // the hash already has a hash-only entry: keep one entry per SHA-256
                return;
            }

            _keys[i] = -NewSlot(sha);
        }
        finally { _lock.ExitWriteLock(); }
    }

    public bool Remove(Hash256 sha)
    {
        _lock.EnterWriteLock();
        try
        {
            if (!_slots.TryGetValue(sha, out var slot)) return false;
            var i = Array.IndexOf(_keys, -(long)slot, 0, _count);
            if (i >= 0) RemoveAt(i);
            FreeSlot(slot, sha);
            return true;
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>The nearest entry within <paramref name="maxDistance"/> (clamped to 64), or null. Negative limits throw.</summary>
    public (PHashRef Ref, int Distance)? FindNearest(ulong hash, int maxDistance)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxDistance);
        maxDistance = Math.Min(maxDistance, 64);
        _lock.EnterReadLock();
        try
        {
            var best = -1;
            var bestD = maxDistance + 1;
            var hashes = _hashes.AsSpan(0, _count);
            for (var i = 0; i < hashes.Length; i++)
            {
                var d = BitOperations.PopCount(hashes[i] ^ hash);
                if (d < bestD || (d == bestD && best >= 0 && Precedes(_keys[i], _keys[best])))
                {
                    bestD = d;
                    best = i;
                }
            }

            if (best < 0) return null;
            var key = _keys[best];
            return (key > 0 ? new PHashRef(key, null) : new PHashRef(null, _side[(int)-key]), bestD);
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>The tie rule: files first (lower id first), then hash-only entries by SHA-256.</summary>
    private bool Precedes(long a, long b)
    {
        if (a > 0 || b > 0) return b <= 0 || (a > 0 && a < b);
        var x = _side[(int)-a];
        var y = _side[(int)-b];
        return (x.A, x.B, x.C, x.D).CompareTo((y.A, y.B, y.C, y.D)) < 0;
    }

    private int NewSlot(Hash256 sha)
    {
        int slot;
        if (_freeSide.TryPop(out slot)) _side[slot] = sha;
        else
        {
            _side.Add(sha);
            slot = _side.Count - 1;
        }

        _slots[sha] = slot;
        return slot;
    }

    private void FreeSlot(int slot, Hash256 sha)
    {
        _slots.Remove(sha);
        _side[slot] = default;
        _freeSide.Push(slot);
    }
}
