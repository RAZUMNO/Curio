using System.Collections;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Resources;

namespace Curio.App.ViewModels;

/// <summary>One row of the Tags page; blank until it was read.</summary>
public sealed partial class TagRowViewModel(long id) : ObservableObject
{
    public long Id { get; } = id;

    public bool IsLoaded { get; private set; }

    public string Name { get; private set; } = "";

    public string GroupText { get; private set; } = "";

    /// <summary>A <see cref="Curio.Core.Tags.TagPalette"/> name.</summary>
    public string? ColorKey { get; private set; }

    public string FilesText { get; private set; } = "";

    public string SynonymsText { get; private set; } = "";

    public string ParentsText { get; private set; } = "";

    /// <summary>"synonym of …", or null.</summary>
    public string? SynonymOfText { get; private set; }

    public string AccessibleName { get; private set; } = Strings.TagsPageRowLoading;

    internal void Set(string name, string groupText, string? colorKey, string filesText, string synonymsText, string parentsText,
        string? synonymOfText, string accessibleName)
    {
        IsLoaded = true;
        (Name, GroupText, ColorKey, FilesText, SynonymsText, ParentsText, SynonymOfText, AccessibleName) =
            (name, groupText, colorKey, filesText, synonymsText, parentsText, synonymOfText, accessibleName);
        OnPropertyChanged(string.Empty);   // every property
    }
}

/// <summary>
/// The Tags page's items: the ids of the whole list and a row per id made only when something asks for it (the list asks
/// for those on screen). The last <see cref="CacheSize"/> rows made are kept, so a row on screen stays the same instance
/// while the list is read again. UI thread only.
/// </summary>
public sealed class TagRowList : IReadOnlyList<TagRowViewModel>, IList, INotifyCollectionChanged
{
    public const int CacheSize = 500;

    private readonly Dictionary<long, TagRowViewModel> _rows = [];
    private readonly Queue<long> _made = new();
    private long[] _ids = [];

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    /// <summary>A row was made and has to be read.</summary>
    internal event Action<long>? Made;

    /// <summary>Before and after the ids change; true when the view is to stay where it is.</summary>
    public event Action<bool>? Replacing;

    public event Action<bool>? Replaced;

    public int Count => _ids.Length;

    /// <summary>Rows held now.</summary>
    internal int CachedCount => _rows.Count;

    public TagRowViewModel this[int index]
    {
        get
        {
            var id = _ids[index];
            if (_rows.TryGetValue(id, out var row)) return row;
            row = new TagRowViewModel(id);
            _rows.Add(id, row);
            _made.Enqueue(id);
            if (_made.Count > CacheSize) _rows.Remove(_made.Dequeue());
            Made?.Invoke(id);
            return row;
        }
    }

    public long IdAt(int index) => _ids[index];

    public int IndexOfId(long id) => Array.IndexOf(_ids, id);

    internal bool Holds(long[] ids) => _ids.AsSpan().SequenceEqual(ids);

    internal long[] CachedIds() => [.. _rows.Keys];

    internal TagRowViewModel? Cached(long id) => _rows.GetValueOrDefault(id);

    /// <param name="reselect">Run before <see cref="Replaced"/>, which sees the list with its selection.</param>
    internal void Replace(long[] ids, bool keepPlace, Action reselect)
    {
        Replacing?.Invoke(keepPlace);
        _ids = ids;
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        reselect();
        Replaced?.Invoke(keepPlace);
    }

    public IEnumerator<TagRowViewModel> GetEnumerator()
    {
        for (var i = 0; i < _ids.Length; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private int IndexOf(object? value) => value is TagRowViewModel row ? IndexOfId(row.Id) : -1;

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
        for (var i = 0; i < _ids.Length; i++) array.SetValue(this[i], index + i);
    }

    int IList.Add(object? value) => throw new NotSupportedException();
    void IList.Clear() => throw new NotSupportedException();
    void IList.Insert(int index, object? value) => throw new NotSupportedException();
    void IList.Remove(object? value) => throw new NotSupportedException();
    void IList.RemoveAt(int index) => throw new NotSupportedException();
}
