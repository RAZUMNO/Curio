using System.Collections;
using System.Collections.Specialized;

namespace Curio.App.ViewModels;

/// <summary>
/// The grid's items: the ids of the search result, in order, and a <see cref="FileTile"/> per id made only when something
/// asks for it (the grid asks for the visible ones). Appending a chunk and announcing it costs nothing per item. A tile is the
/// same instance until <see cref="Reset"/>. UI thread only.
/// </summary>
public sealed class ResultList : IReadOnlyList<FileTile>, IList, INotifyCollectionChanged
{
    private readonly Dictionary<long, FileTile> _tiles = [];
    private long[] _ids = [];
    private int _count;

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public int Count => _count;

    /// <summary>Tiles made so far (tests).</summary>
    internal int MaterializedCount => _tiles.Count;

    public FileTile this[int index] => Tile(IdAt(index));

    /// <summary>Empties the list (a new search): one <see cref="NotifyCollectionChangedAction.Reset"/>.</summary>
    public void Reset()
    {
        _ids = [];
        _count = 0;
        _tiles.Clear();
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>Adds a chunk at the end: one <see cref="NotifyCollectionChangedAction.Add"/> with its start index.</summary>
    public void Append(long[] ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Length == 0) return;
        var start = _count;
        if (_ids.Length < start + ids.Length) Array.Resize(ref _ids, Math.Max(start + ids.Length, _ids.Length * 2));
        ids.CopyTo(_ids, start);
        _count += ids.Length;
        CollectionChanged?.Invoke(this,
            new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, new Range(this, start, ids.Length), start));
    }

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
        if (!_tiles.TryGetValue(id, out var tile)) _tiles[id] = tile = new FileTile(id);
        return tile;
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
