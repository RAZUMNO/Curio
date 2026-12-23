using System.Collections;
using System.Collections.Specialized;

namespace Curio.App.ViewModels;

/// <summary>
/// The grid's items: the ids of the search result, in order, and a <see cref="FileTile"/> per id made only when something
/// asks for it (the grid asks for the visible ones). Appending a chunk and announcing it costs nothing per item. A tile is the
/// same instance for as long as anything holds it, until <see cref="Reset"/>; a tile nobody holds is let go (selecting
/// everything makes a tile per id, which must not stay). UI thread only.
/// </summary>
public sealed class ResultList : IReadOnlyList<FileTile>, IList, INotifyCollectionChanged
{
    private const int RemovalResetAbove = 1_000;

    private readonly Dictionary<long, WeakReference<FileTile>> _tiles = [];
    private int _pruneAt = 1_024;
    private long[] _ids = [];
    private int _count;
    private HashSet<long>? _present;   // the ids in the list, made when a chunk is appended

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    /// <summary>Raised before a change that keeps the place, while the old content is still there.</summary>
    public event Action? Replacing;

    public int Count => _count;

    /// <summary>Tiles alive now (tests).</summary>
    internal int MaterializedCount => _tiles.Values.Count(t => t.TryGetTarget(out _));

    /// <summary>
    /// True while a <c>Reset</c> is announced that is not a new result (many files removed, or the same search read
    /// again): the grid keeps its scroll position.
    /// </summary>
    public bool IsKeepingPlace { get; private set; }

    public FileTile this[int index] => Tile(IdAt(index));

    /// <summary>Empties the list (a new search): one <see cref="NotifyCollectionChangedAction.Reset"/>.</summary>
    public void Reset()
    {
        _ids = [];
        _count = 0;
        _present = null;
        _tiles.Clear();
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>
    /// Adds a chunk at the end: one <see cref="NotifyCollectionChangedAction.Add"/> with its start index. An id that is
    /// there already is left out: a row whose sort key changed while the chunks were read can come again. The opposite, a
    /// row that moved to before what was read and so comes in no chunk, is accepted: the next reading brings it.
    /// </summary>
    public void Append(long[] ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        _present ??= [.. _ids.AsSpan(0, _count)];
        ids = [.. ids.Where(_present.Add)];
        if (ids.Length == 0) return;
        var start = _count;
        if (_ids.Length < start + ids.Length) Array.Resize(ref _ids, Math.Max(start + ids.Length, _ids.Length * 2));
        ids.CopyTo(_ids, start);
        _count += ids.Length;
        CollectionChanged?.Invoke(this,
            new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, new Range(this, start, ids.Length), start));
    }

    /// <summary>
    /// Removes the given ids (others are ignored): a <c>Remove</c> per contiguous run, from the end, or one <c>Reset</c>
    /// above 1,000 removals (<see cref="IsKeepingPlace"/>).
    /// </summary>
    public void RemoveIds(IReadOnlyCollection<long> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var gone = ids as IReadOnlySet<long> ?? ids.ToHashSet();
        var runs = new List<(int Start, int Count)>();
        var total = 0;
        for (var i = 0; i < _count; i++)
        {
            if (!gone.Contains(_ids[i])) continue;
            if (runs.Count > 0 && runs[^1].Start + runs[^1].Count == i) runs[^1] = (runs[^1].Start, runs[^1].Count + 1);
            else runs.Add((i, 1));
            total++;
        }

        if (total == 0) return;
        _present = null;
        if (total > RemovalResetAbove)
        {
            Replacing?.Invoke();
            var kept = 0;
            for (var i = 0; i < _count; i++)
            {
                if (gone.Contains(_ids[i])) _tiles.Remove(_ids[i]);
                else _ids[kept++] = _ids[i];
            }

            _count = kept;
            KeepingPlaceReset();
            return;
        }

        for (var r = runs.Count - 1; r >= 0; r--)
        {
            var (start, count) = runs[r];
            var removed = new FileTile[count];
            for (var i = 0; i < count; i++) removed[i] = this[start + i];
            Array.Copy(_ids, start + count, _ids, start, _count - start - count);
            _count -= count;
            foreach (var tile in removed) _tiles.Remove(tile.Id);
            CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, start));
        }
    }

    /// <summary>The same search read again: the new ids, one <c>Reset</c> that keeps the place; tiles stay the same instances.</summary>
    public void Replace(long[] ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        Replacing?.Invoke();
        _ids = [.. ids.Distinct()];   // the chunks of a reading in place can repeat a row too
        _count = _ids.Length;
        _present = null;
        KeepingPlaceReset();
    }

    /// <summary>
    /// The tile of a file, also one a coming <see cref="Replace"/> will bring: the list hands out this instance for as long
    /// as the caller holds it.
    /// </summary>
    internal FileTile TileOf(long id) => Tile(id);

    public long IdAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _count);
        return _ids[index];
    }

    public IEnumerator<FileTile> GetEnumerator()
    {
        for (var i = 0; i < _count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private FileTile Tile(long id)
    {
        if (_tiles.TryGetValue(id, out var held) && held.TryGetTarget(out var tile)) return tile;
        tile = new FileTile(id);
        _tiles[id] = new WeakReference<FileTile>(tile);
        if (_tiles.Count >= _pruneAt) Prune();
        return tile;
    }

    private void Prune()
    {
        foreach (var (id, held) in _tiles)
        {
            if (!held.TryGetTarget(out _)) _tiles.Remove(id);
        }

        _pruneAt = Math.Max(1_024, _tiles.Count * 2);
    }

    private void KeepingPlaceReset()
    {
        IsKeepingPlace = true;
        try
        {
            CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
        finally
        {
            IsKeepingPlace = false;
        }
    }

    private int IndexOf(object? value) => value is FileTile tile ? Array.IndexOf(_ids, tile.Id, 0, _count) : -1;

    object? IList.this[int index]
    {
        get => this[index];
        set => throw new NotSupportedException();
    }

    bool IList.IsFixedSize => false;
    bool IList.IsReadOnly => true;
    bool ICollection.IsSynchronized => false;
    object ICollection.SyncRoot => this;
    bool IList.Contains(object? value) => IndexOf(value) >= 0;
    int IList.IndexOf(object? value) => IndexOf(value);

    void ICollection.CopyTo(Array array, int index)
    {
        for (var i = 0; i < _count; i++) array.SetValue(this[i], index + i);
    }

    int IList.Add(object? value) => throw new NotSupportedException();
    void IList.Clear() => throw new NotSupportedException();
    void IList.Insert(int index, object? value) => throw new NotSupportedException();
    void IList.Remove(object? value) => throw new NotSupportedException();
    void IList.RemoveAt(int index) => throw new NotSupportedException();

    /// <summary>The appended items of one <c>Add</c> event: a view over the list, so that the event itself makes no tiles.</summary>
    private sealed class Range(ResultList list, int start, int count) : IList
    {
        public int Count => count;

        public object? this[int index]
        {
            get => (uint)index < (uint)count ? list[start + index] : throw new ArgumentOutOfRangeException(nameof(index));
            set => throw new NotSupportedException();
        }

        public bool IsFixedSize => true;
        public bool IsReadOnly => true;
        public bool IsSynchronized => false;
        public object SyncRoot => list;

        public IEnumerator GetEnumerator()
        {
            for (var i = 0; i < count; i++) yield return this[i];
        }

        public bool Contains(object? value) => IndexOf(value) >= 0;

        public int IndexOf(object? value) => list.IndexOf(value) is var i && i >= start && i < start + count ? i - start : -1;

        public void CopyTo(Array array, int index)
        {
            for (var i = 0; i < count; i++) array.SetValue(this[i], index + i);
        }

        public int Add(object? value) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public void Insert(int index, object? value) => throw new NotSupportedException();
        public void Remove(object? value) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
    }
}
