using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.Core.Search;
using Curio.Data.Folders;

namespace Curio.App.ViewModels;

/// <summary>One saved search of the sidebar.</summary>
public sealed partial class SmartRowViewModel(long id) : SidebarRowViewModel(id)
{
    /// <summary>A dragged one would go before this row.</summary>
    [ObservableProperty]
    public partial bool DropBefore { get; set; }

    [ObservableProperty]
    public partial bool DropAfter { get; set; }
}

/// <summary>
/// The sidebar's smart folders and the search box's "Save this search", "Update" and "Save as new". It knows which one was
/// opened last and whether the search on screen is still as it is saved. Changes go through <see cref="FolderEdits"/>.
/// UI thread only.
/// </summary>
public sealed partial class SmartFoldersViewModel : ObservableObject
{
    private readonly Func<IReadOnlyList<SmartFolder>> _list;
    private readonly SearchBarViewModel _search;
    private readonly FolderEdits _edits;
    private readonly Func<long, IReadOnlyList<string>> _folderPath;
    // Texts an update replaced: when its undo brings one back, that is no rewrite and the box keeps what it has.
    // The value: the saved text has moved on from it, so that seeing it again is the undo.
    private readonly Dictionary<(long Id, string Text), bool> _replaced = [];
    private long? _open;
    private SmartSearch? _saved;   // the open one's search, as last read
    private bool _closed;

    /// <param name="folderPath">The names from the top to a folder, for the term a search saved inside it gets.</param>
    public SmartFoldersViewModel(Func<IReadOnlyList<SmartFolder>> list, SearchBarViewModel search, FolderEdits edits,
        Func<long, IReadOnlyList<string>> folderPath)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(edits);
        ArgumentNullException.ThrowIfNull(folderPath);
        (_list, _search, _edits, _folderPath) = (list, search, edits, folderPath);
        SaveCommand = new RelayCommand(Save);
        UpdateCommand = new RelayCommand(Update);
        RenameCommand = new RelayCommand(() => { if (Cursor is { } row) _ = edits.RenameSmartAsync(row.Id); });
        DeleteCommand = new RelayCommand(() => { if (Cursor is { } row) _ = edits.DeleteSmartAsync(row.Id); });
        search.PropertyChanged += OnSearchChanged;
        Refresh();
    }

    public ObservableCollection<SmartRowViewModel> Rows { get; } = [];

    private IReadOnlyDictionary<long, int> _counts = new Dictionary<long, int>();

    /// <summary>The rows on screen changed (the view says so).</summary>
    internal event Action<IReadOnlyList<SidebarRowViewModel>>? RowsShown;

    internal void ShowRows(IReadOnlyList<SidebarRowViewModel> rows) => RowsShown?.Invoke(rows);

    /// <summary>The number at each smart folder; one that is not in it has none yet.</summary>
    internal void ShowCounts(IReadOnlyDictionary<long, int> counts)
    {
        _counts = counts;
        foreach (var row in Rows) row.Count = CountOf(row.Id);
    }

    private int? CountOf(long id) => _counts.TryGetValue(id, out var count) ? count : null;

    /// <summary>The row the keys are on; opening is <see cref="Open"/>.</summary>
    [ObservableProperty]
    public partial SmartRowViewModel? Cursor { get; set; }

    /// <summary>"Save this search" shows: there is text or a folder, and no smart folder is open.</summary>
    [ObservableProperty]
    public partial bool CanSave { get; private set; }

    /// <summary>"Update" and "Save as new" show: the open one's search was changed.</summary>
    [ObservableProperty]
    public partial bool CanUpdate { get; private set; }

    /// <summary>"Update" and the name of the smart folder it overwrites.</summary>
    [ObservableProperty]
    public partial string UpdateText { get; private set; } = "";

    /// <summary>False while the text has an error: such a search is not saved.</summary>
    [ObservableProperty]
    public partial bool CanPress { get; private set; }

    /// <summary>The name of the one that was opened, also after its search was changed; null when none is.</summary>
    [ObservableProperty]
    public partial string? OpenName { get; private set; }

    /// <summary>Saves the search under a new name ("Save this search" and "Save as new").</summary>
    public ICommand SaveCommand { get; }

    public ICommand UpdateCommand { get; }

    public ICommand RenameCommand { get; }

    public ICommand DeleteCommand { get; }

    /// <summary>A saved search is to be put on screen.</summary>
    public event Action<SmartSearch>? OpenRequested;

    /// <summary>The open one's saved text was rewritten (a tag or folder was renamed) and the box still had the old one.</summary>
    public event Action<string>? Rewritten;

    public void Open(SmartRowViewModel? row)
    {
        if (_closed || row is null || Find(row.Id) is not { } smart) return;
        Cursor = row;
        (_open, _saved) = (smart.Id, smart.Search);
        OpenRequested?.Invoke(smart.Search);
        UpdateState();
    }

    /// <summary>Something else is shown now (a folder): no smart folder is open.</summary>
    public void Forget()
    {
        (_open, _saved) = (null, null);
        UpdateState();
    }

    /// <summary>Puts the dragged one before or after the target.</summary>
    public Task DropAsync(long dragged, long target, bool after)
    {
        if (_closed || dragged == target || Find(dragged) is null || Find(target) is null) return Task.CompletedTask;
        var others = _list().Select(s => s.Id).Where(id => id != dragged).ToList();
        return _edits.MoveSmartAsync(dragged, others.IndexOf(target) + (after ? 1 : 0));
    }

    /// <summary>Reads the list again, and follows a change of the open one.</summary>
    public void Refresh()
    {
        if (_closed) return;
        var list = _list();
        var cursor = Cursor?.Id;
        var rows = Rows.ToDictionary(r => r.Id);
        for (var i = 0; i < list.Count; i++)
        {
            if (!rows.TryGetValue(list[i].Id, out var row)) row = new SmartRowViewModel(list[i].Id);
            row.Name = list[i].Name;
            row.Count = CountOf(row.Id);
            if (i < Rows.Count && ReferenceEquals(Rows[i], row)) continue;
            var at = Rows.IndexOf(row);
            if (at >= 0) Rows.Move(at, i);
            else Rows.Insert(i, row);
        }

        while (Rows.Count > list.Count) Rows.RemoveAt(Rows.Count - 1);
        Cursor = Rows.FirstOrDefault(r => r.Id == cursor);
        Follow(Undone(list));
        UpdateState();
    }

    /// <summary>The library is closing: nothing changes on screen any more.</summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _search.PropertyChanged -= OnSearchChanged;
    }

    // The smart folders whose replaced text is back: it is forgotten, a later rename to it is one like any other.
    private HashSet<long> Undone(IReadOnlyList<SmartFolder> list)
    {
        var undone = new HashSet<long>();
        foreach (var (entry, left) in _replaced.ToList())
        {
            if (list.FirstOrDefault(s => s.Id == entry.Id) is not { } smart) continue;
            if (smart.Search.Text != entry.Text) _replaced[entry] = true;
            else if (left)
            {
                _replaced.Remove(entry);
                undone.Add(entry.Id);
            }
        }

        return undone;
    }

    private void Follow(HashSet<long> undone)
    {
        if (_open is not { } open) return;
        if (Find(open) is not { } now)
        {
            (_open, _saved) = (null, null);
            return;
        }

        var old = _saved!;
        if (now.Search == old) return;
        _saved = now.Search;
        if (now.Search.Text != old.Text && _search.Folder is null && _search.Text == old.Text && !undone.Contains(open))
            Rewritten?.Invoke(now.Search.Text);
    }

    private SmartFolder? Find(long id) => _list().FirstOrDefault(s => s.Id == id);

    // The search on screen as it is saved: inside a folder, the folder goes in front of the text.
    private SmartSearch Current()
    {
        var text = _search.Text ?? "";
        if (_search.Folder is { } folder && _folderPath(folder.Folder) is { Count: > 0 } path)
        {
            var term = SearchText.QuoteFolder(path);
            text = string.IsNullOrWhiteSpace(text) ? term : term + " " + text.TrimStart();
        }

        return new SmartSearch(text, _search.View, new SortOrder(_search.Sort, _search.Descending));
    }

    private bool AsSaved() => _search.Folder is null && _saved is { } saved && Current() == saved;

    /// <summary>The one opened last, while it is not left.</summary>
    internal long? OpenId => _open;

    /// <summary>The open one's search is on screen as it is saved, so its number is that of what shows.</summary>
    internal bool ShowsOpenAsSaved => AsSaved();

    private void Save()
    {
        if (_closed || !CanPress) return;
        // Inside a folder the saved search is not what is on screen: the folder stays open and no entry is marked.
        var scoped = _search.Folder is not null;
        // The saved "folder:X" takes its subfolders in, also while they are left out here.
        var subfoldersComeAlong = _search.Folder is { IncludeSubfolders: false, HasSubfolders: true };
        _ = _edits.SaveSmartAsync(Current(), subfoldersComeAlong, Replacing, id =>
        {
            if (!_closed && !scoped) Adopt(id);
        });
    }

    private void Update()
    {
        if (_closed || !CanPress || _open is not { } open || Find(open) is not { } smart) return;
        Replacing(smart);
        _ = _edits.UpdateSmartAsync(open, Current());
    }

    private void Replacing(SmartFolder smart) => _replaced.TryAdd((smart.Id, smart.Search.Text), false);

    private void Adopt(long id)
    {
        if (Find(id) is not { } smart) return;
        (_open, _saved) = (id, smart.Search);
        Refresh();
        Cursor = Rows.FirstOrDefault(r => r.Id == id);
    }

    private void OnSearchChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SearchBarViewModel.Text) or nameof(SearchBarViewModel.View) or nameof(SearchBarViewModel.SortIndex)
            or nameof(SearchBarViewModel.DirectionIndex) or nameof(SearchBarViewModel.Folder))
            UpdateState();
    }

    private void UpdateState()
    {
        if (_closed) return;
        var asSaved = AsSaved();
        foreach (var row in Rows)
        {
            var current = asSaved && row.Id == _open;
            // The list's highlight goes with the mark, or a changed search would still look like this one.
            if (row.IsCurrent && !current && ReferenceEquals(Cursor, row)) Cursor = null;
            row.IsCurrent = current;
        }

        CanSave = _open is null && (!string.IsNullOrWhiteSpace(_search.Text) || _search.Folder is not null);
        CanUpdate = _open is not null && !asSaved;
        UpdateText = _open is { } open && Find(open) is { } smart
            ? string.Format(CultureInfo.CurrentCulture, Strings.SmartFolderUpdateNamed, NameText.Of(smart.Name))
            : "";
        CanPress = !_search.HasError;
        OpenName = _open is { } shown && Find(shown) is { } entry ? NameText.Of(entry.Name) : null;
    }
}
