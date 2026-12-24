using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Folders;

namespace Curio.App.ViewModels;

/// <summary>One visible folder of the tree.</summary>
public sealed partial class FolderRowViewModel(long id) : SidebarRowViewModel(id)
{
    [ObservableProperty]
    public partial int Depth { get; set; }

    [ObservableProperty]
    public partial bool HasChildren { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArrowAngle), nameof(ArrowName))]
    public partial bool IsOpen { get; set; }

    /// <summary>What a drag over this row would do, for the line or frame it gets.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DropBefore), nameof(DropInto), nameof(DropAfter))]
    public partial FolderDropZone? Drop { get; set; }

    public bool DropBefore => Drop == FolderDropZone.Before;

    public bool DropInto => Drop == FolderDropZone.Into;

    public bool DropAfter => Drop == FolderDropZone.After;

    /// <summary>The theme's arrow points down; a closed folder's points right.</summary>
    public double ArrowAngle => IsOpen ? 0 : -90;

    public string ArrowName => IsOpen ? Strings.FoldersCollapse : Strings.FoldersExpand;
}

/// <summary>Where a dragged folder is let go.</summary>
public enum FolderDropZone
{
    /// <summary>Before the folder, among its siblings.</summary>
    Before,

    /// <summary>Into the folder.</summary>
    Into,

    /// <summary>After the folder, among its siblings.</summary>
    After,

    /// <summary>The heading: to the top, last.</summary>
    Top,
}

/// <summary>
/// The rows on screen: one flat list, changed in as few ranges as it takes, so that a row that stays is the same object and
/// the list keeps its place.
/// </summary>
public sealed class FolderRowList : ObservableCollection<FolderRowViewModel>
{
    public void Apply(List<FolderRowViewModel> target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var stays = Stays(target);
        var items = (List<FolderRowViewModel>)Items;
        for (var end = items.Count; end > 0; end--)
        {
            if (stays.Contains(items[end - 1])) continue;
            var start = end - 1;
            while (start > 0 && !stays.Contains(items[start - 1])) start--;
            var gone = items.GetRange(start, end - start);
            items.RemoveRange(start, gone.Count);
            Changed(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, gone, start));
            end = start + 1;
        }

        for (var i = 0; i < target.Count; i++)
        {
            if (i < items.Count && ReferenceEquals(items[i], target[i])) continue;
            var count = 1;
            while (i + count < target.Count && !stays.Contains(target[i + count])) count++;
            var added = target.GetRange(i, count);
            items.InsertRange(i, added);
            Changed(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, added, i));
            i += count - 1;
        }
    }

    // The longest run of rows that are in both in the same order: only the others are taken out.
    private HashSet<FolderRowViewModel> Stays(List<FolderRowViewModel> target)
    {
        var place = new Dictionary<FolderRowViewModel, int>(target.Count);
        for (var i = 0; i < target.Count; i++) place[target[i]] = i;
        var tails = new List<int>();             // places of the last row of the best run of each length
        var ends = new List<int>();              // and its index here
        var before = new int[Items.Count];
        for (var i = 0; i < Items.Count; i++)
        {
            if (!place.TryGetValue(Items[i], out var at)) continue;
            var length = tails.BinarySearch(at);
            if (length < 0) length = ~length;
            before[i] = length > 0 ? ends[length - 1] : -1;
            if (length == tails.Count)
            {
                tails.Add(at);
                ends.Add(i);
            }
            else
            {
                tails[length] = at;
                ends[length] = i;
            }
        }

        var stays = new HashSet<FolderRowViewModel>();
        for (var i = ends.Count > 0 ? ends[^1] : -1; i >= 0; i = before[i]) stays.Add(Items[i]);
        return stays;
    }

    private void Changed(NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(e);
    }
}

/// <summary>
/// The sidebar's folder tree: the visible folders as one list, what is open in it, which row the keys are on, and the
/// "Include subfolders" setting. It asks for changes through <see cref="FolderEdits"/>. UI thread only.
/// </summary>
public sealed partial class FolderTreeViewModel : ObservableObject
{
    private readonly Func<FolderTree> _tree;
    private readonly AppSettingsStore _settings;
    private readonly FolderEdits _edits;
    private readonly Dictionary<long, FolderRowViewModel> _rows = [];
    private readonly HashSet<long> _open = [];
    private long? _current;
    private bool _closed;

    public FolderTreeViewModel(Func<FolderTree> tree, AppSettingsStore settings, FolderEdits edits)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(edits);
        (_tree, _settings, _edits) = (tree, settings, edits);
        _includeSubfolders = settings.Load().IncludeSubfolders;
        NewCommand = new RelayCommand(() => _ = edits.NewAsync(null));
        NewSubfolderCommand = new RelayCommand(() => { if (Cursor is { } row) _ = edits.NewAsync(row.Id); });
        RenameCommand = new RelayCommand(() => { if (Cursor is { } row) _ = edits.RenameAsync(row.Id); });
        DeleteCommand = new RelayCommand(() => { if (Cursor is { } row) _ = edits.DeleteAsync(row.Id); });
        ExportCommand = new RelayCommand(() => { if (Cursor is { } row) ExportRequested?.Invoke(row.Id); });
        edits.Created += OnCreated;
        Refresh();
    }

    private static readonly TimeSpan OpenAfter = TimeSpan.FromMilliseconds(700);

    private long? _hover;
    private CancellationTokenSource? _hovering;

    /// <summary>The wait before a folder that files are held over opens (tests replace it).</summary>
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    /// <summary>Files are held over this folder (null: over none): a closed one opens after a moment.</summary>
    public void Hover(long? folder)
    {
        if (folder == _hover) return;
        _hovering?.Cancel();
        _hovering = null;
        _hover = folder;
        if (_closed || folder is not { } id || !_rows.TryGetValue(id, out var row) || row is not { HasChildren: true, IsOpen: false })
            return;
        var cancel = _hovering = new CancellationTokenSource();
        _ = OpenLaterAsync(row, cancel.Token);
    }

    public Task DropFilesAsync(long folder, IReadOnlyList<long> files) =>
        _closed ? Task.CompletedTask : _edits.AddFilesAsync(folder, files);

    private async Task OpenLaterAsync(FolderRowViewModel row, CancellationToken ct)
    {
        try
        {
            await Delay(OpenAfter, ct);
            if (!ct.IsCancellationRequested && !_closed && !row.IsOpen) Toggle(row);
        }
        catch (OperationCanceledException)
        {
            // held over another folder, or let go
        }
    }

    public FolderRowList Rows { get; } = [];

    private IReadOnlyDictionary<long, int> _counts = new Dictionary<long, int>();

    /// <summary>The rows on screen changed (the view says so).</summary>
    internal event Action<IReadOnlyList<SidebarRowViewModel>>? RowsShown;

    internal void ShowRows(IReadOnlyList<SidebarRowViewModel> rows) => RowsShown?.Invoke(rows);

    /// <summary>The number at each folder; a folder that is not in it has none yet.</summary>
    internal void ShowCounts(IReadOnlyDictionary<long, int> counts)
    {
        _counts = counts;
        foreach (var row in _rows.Values) row.Count = CountOf(row.Id);
    }

    private int? CountOf(long folder) => _counts.TryGetValue(folder, out var count) ? count : null;

    /// <summary>The row the keys are on (the list's selection); opening a folder is <see cref="Open"/>.</summary>
    [ObservableProperty]
    public partial FolderRowViewModel? Cursor { get; set; }

    public ICommand NewCommand { get; }

    public ICommand NewSubfolderCommand { get; }

    public ICommand RenameCommand { get; }

    public ICommand DeleteCommand { get; }

    public ICommand ExportCommand { get; }

    /// <summary>"Export…" of a folder was chosen.</summary>
    public event Action<long>? ExportRequested;

    /// <summary>The user opened a folder.</summary>
    public event Action<long>? OpenRequested;

    /// <summary>The row with the cursor is to be brought into view.</summary>
    public event Action<FolderRowViewModel>? ScrollRequested;

    private bool _includeSubfolders;

    /// <summary>"Include subfolders", remembered.</summary>
    public bool IncludeSubfolders
    {
        get => _includeSubfolders;
        set
        {
            if (!SetProperty(ref _includeSubfolders, value)) return;
            try
            {
                _settings.Save(_settings.Load() with { IncludeSubfolders = value });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"The setting could not be saved: {e.Message}");
            }
        }
    }

    /// <summary>Marks the folder the page shows (null: none) and brings it into sight.</summary>
    public void SetCurrent(long? folder)
    {
        if (_current is { } old && _rows.TryGetValue(old, out var row)) row.IsCurrent = false;
        _current = folder;
        if (folder is not { } id)
        {
            Cursor = null;
            return;
        }

        Reveal(id);
    }

    /// <summary>Opens the folders above <paramref name="folder"/> and puts the cursor on it.</summary>
    public void Reveal(long folder)
    {
        var tree = _tree();
        for (var node = tree.Get(folder); node?.Parent is { } parent; node = tree.Get(parent)) _open.Add(parent);
        Refresh();
        if (!_rows.TryGetValue(folder, out var row)) return;
        Cursor = row;
        ScrollRequested?.Invoke(row);
    }

    /// <summary>Enter or a click: the page shows the folder.</summary>
    public void Open(FolderRowViewModel? row)
    {
        if (_closed || row is null) return;
        Cursor = row;
        OpenRequested?.Invoke(row.Id);
    }

    public void Toggle(FolderRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!row.HasChildren) return;
        if (!_open.Remove(row.Id)) _open.Add(row.Id);
        Refresh();
    }

    /// <summary>Right: opens a closed folder, else goes to its first subfolder.</summary>
    public void Right()
    {
        if (Cursor is not { HasChildren: true } row) return;
        if (!row.IsOpen) Toggle(row);
        else if (Rows.IndexOf(row) is var i && i + 1 < Rows.Count) MoveCursor(Rows[i + 1]);
    }

    /// <summary>Left: closes an open folder, else goes to its parent.</summary>
    public void Left()
    {
        if (Cursor is not { } row) return;
        if (row is { HasChildren: true, IsOpen: true }) Toggle(row);
        else if (_tree().Get(row.Id)?.Parent is { } parent && _rows.TryGetValue(parent, out var above)) MoveCursor(above);
    }

    /// <summary>Whether the folder can be let go here: never at itself or inside itself.</summary>
    public bool CanDrop(long dragged, long? target, FolderDropZone zone)
    {
        var tree = _tree();
        if (_closed || tree.Get(dragged) is null) return false;
        if (zone == FolderDropZone.Top) return true;
        if (target is not { } id || tree.Get(id) is not { } node) return false;
        return !tree.IsInside(id, dragged) && (zone == FolderDropZone.Into || node.Parent is not { } parent || !tree.IsInside(parent, dragged));
    }

    public Task DropAsync(long dragged, long? target, FolderDropZone zone)
    {
        if (!CanDrop(dragged, target, zone)) return Task.CompletedTask;
        var tree = _tree();
        if (zone == FolderDropZone.Top) return _edits.MoveAsync(dragged, null, int.MaxValue);
        if (zone == FolderDropZone.Into) return _edits.MoveAsync(dragged, target, int.MaxValue);
        var node = tree.Get(target!.Value)!;
        var index = 0;
        foreach (var sibling in tree.Children(node.Parent))
        {
            if (sibling.Id == node.Id) break;
            if (sibling.Id != dragged) index++;
        }

        return _edits.MoveAsync(dragged, node.Parent, zone == FolderDropZone.After ? index + 1 : index);
    }

    /// <summary>Reads the tree again: rows that stay are the same objects, and what is open stays open.</summary>
    public void Refresh()
    {
        if (_closed) return;
        var tree = _tree();
        var cursor = Cursor?.Id;
        var target = new List<FolderRowViewModel>();
        var seen = new HashSet<long>();
        var open = new Stack<(FolderNode Node, int Depth)>();
        Push(tree.Children(null), 0);
        while (open.TryPop(out var next))
        {
            var (node, depth) = next;
            if (!_rows.TryGetValue(node.Id, out var row)) _rows.Add(node.Id, row = new FolderRowViewModel(node.Id));
            var children = tree.Children(node.Id);
            (row.Name, row.Depth, row.HasChildren) = (node.Name, depth, children.Count > 0);
            row.IsOpen = children.Count > 0 && _open.Contains(node.Id);
            row.IsCurrent = node.Id == _current;
            row.Count = CountOf(node.Id);
            target.Add(row);
            seen.Add(node.Id);
            if (row.IsOpen) Push(children, depth + 1);
        }

        Rows.Apply(target);
        // What the list lost, it has again: a moved row is taken out and put back.
        Cursor = cursor is { } id && seen.Contains(id) ? _rows[id] : null;
        _open.RemoveWhere(f => tree.Get(f) is null);
        foreach (var gone in _rows.Keys.Where(f => tree.Get(f) is null).ToList()) _rows.Remove(gone);

        void Push(IReadOnlyList<FolderNode> nodes, int depth)
        {
            for (var i = nodes.Count - 1; i >= 0; i--) open.Push((nodes[i], depth));
        }
    }

    /// <summary>The library is closing: nothing changes on screen any more.</summary>
    public void Close()
    {
        Hover(null);
        _closed = true;
        _edits.Created -= OnCreated;
    }

    private void MoveCursor(FolderRowViewModel row)
    {
        Cursor = row;
        ScrollRequested?.Invoke(row);
    }

    private void OnCreated(long folder)
    {
        if (!_closed) Reveal(folder);
    }
}
