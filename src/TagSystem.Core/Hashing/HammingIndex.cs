using System.Numerics;

namespace TagSystem.Core.Hashing;

/// <summary>A pHash owner: a stored file, or a hash without a file (deleted, held, or not yet committed).</summary>
public readonly record struct PHashRef(long? FileId, Hash256? Sha256);

/// <summary>
/// Near-match scan over every known pHash (spec §5 step 6). 16 bytes per entry: the pHash and a key that is a
/// file id (&gt; 0) or the negated slot of a SHA-256 in a small side list (≤ 0). Thread-safe (reader/writer lock).
/// Promote, Demote and Remove are idempotent, so <c>NearMatchIndex</c> can replay them over a freshly loaded snapshot.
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
            try { return (_hashes.LongLength + _keys.LongLength) * 8 + _side.Capacity * 32L; }
            finally { _lock.ExitReadLock(); }
        }
    }

    public void Dispose() => _lock.Dispose();

    public void Add(ulong hash, PHashRef r)
    {
        if (r.FileId is null && r.Sha256 is null)
            throw new ArgumentException("PHashRef needs a file id or a SHA-256.", nameof(r));
        _lock.EnterWriteLock();
        try
        {
            long key;
            if (r.FileId is long id) key = id;
            else if (_slots.ContainsKey(r.Sha256!.Value)) return;         // already present
            else key = -NewSlot(r.Sha256.Value);
            if (_count == _hashes.Length)
            {
                Array.Resize(ref _hashes, _count * 2);
                Array.Resize(ref _keys, _count * 2);
            }

            _hashes[_count] = hash;
            _keys[_count] = key;
            _count++;
        }
        finally { _lock.ExitWriteLock(); }
    }

    public void Promote(Hash256 sha, long fileId)
    {
        _lock.EnterWriteLock();
        try
        {
            if (!_slots.TryGetValue(sha, out var slot)) return;
            var i = Array.IndexOf(_keys, -(long)slot, 0, _count);
            if (i >= 0) _keys[i] = fileId;
            FreeSlot(slot, sha);
        }
        finally { _lock.ExitWriteLock(); }
    }

    public void Demote(long fileId, Hash256 sha)
    {
        _lock.EnterWriteLock();
        try
        {
            var i = Array.IndexOf(_keys, fileId, 0, _count);
            if (i < 0) return;
            if (_slots.TryGetValue(sha, out _))
            {
                // The hash already has a hash-only entry: keep one entry per SHA-256.
                _count--;
                _hashes[i] = _hashes[_count];
                _keys[i] = _keys[_count];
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
            if (i >= 0)
            {
                _count--;
                _hashes[i] = _hashes[_count];
                _keys[i] = _keys[_count];
            }

            FreeSlot(slot, sha);
            return true;
        }
        finally { _lock.ExitWriteLock(); }
    }

    public (PHashRef Ref, int Distance)? FindNearest(ulong hash, int maxDistance)
    {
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
