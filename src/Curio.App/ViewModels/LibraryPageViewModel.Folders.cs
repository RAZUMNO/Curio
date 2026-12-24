using CommunityToolkit.Mvvm.Input;
using Curio.App.Services;
using Curio.Core.Search;
using Curio.Data.Folders;
using SortKey = Curio.Core.Search.SortKey;

namespace Curio.App.ViewModels;

/// <summary>The folder tree and the open folder, which is a scope of the search bar.</summary>
public sealed partial class LibraryPageViewModel
{
    /// <summary>The sidebar's folder tree; null in demo mode.</summary>
    public FolderTreeViewModel? Folders { get; private set; }

    /// <summary>The changes of the folders; null in demo mode.</summary>
    public FolderEdits? FolderChanges { get; private set; }

    /// <summary>The sidebar's saved searches; null in demo mode.</summary>
    public SmartFoldersViewModel? SmartFolders { get; private set; }

    /// <summary>The numbers and covers of the sidebar and the header; null in demo mode.</summary>
    public SidebarCounts? Counts { get; private set; }

    internal SidebarCovers? Covers { get; private set; }

    private IReadOnlyList<FolderRowViewModel> _folderRows = [];   // the rows on screen
    private IReadOnlyList<SmartRowViewModel> _smartRows = [];

    private bool _rewriting;   // the search being asked for is the one on screen, written another way

    private HashSet<long> _scoped = [];   // the folders whose files the open folder shows

    // Waiting for the next reading while an import runs.
    private long? _orderArrived;   // files arrived in this folder's own order
    private bool _placesChanged;   // the tree changed: the review list names where held files go

    private void StartFolders(LibraryHost host, UiContext ui, GridViewModel grid, SearchBarViewModel search)
    {
        var edits = FolderChanges = new FolderEdits(host, ui, Undo) { UndoStep = step => grid.Commands.UndoAsync(step) };
        var tree = Folders = new FolderTreeViewModel(() => host.Folders.Tree, ui.AppSettings, edits);
        search.FolderTree = () => host.Folders.Tree;
        // Raised on a worker thread; a closed page ignores it. Posted, so it runs once all of this is wired.
        host.Folders.Changed += change => ui.Dispatcher.Post(() => OnFoldersChanged(change));
        if (Import is { } import) import.OpenFolder = () => search.Folder is { } open ? host.Folders.Tree.Get(open.Folder) : null;
        tree.OpenRequested += OpenFolder;
        edits.Ended += OnTagChangeEnded;
        var smart = SmartFolders = new SmartFoldersViewModel(() => host.Folders.Smart, search, edits,
            folder => host.Folders.Tree.PathOf(folder));
        search.SmartFolders = smart;
        smart.OpenRequested += OpenSmart;
        smart.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SmartFoldersViewModel.OpenName)) MarkLastPlace();
        };
        smart.Rewritten += text =>
        {
            _rewriting = true;
            try
            {
                search.ShowRewritten(text);
            }
            finally
            {
                _rewriting = false;
            }
        };
        tree.Refresh();   // what changed while it was made
        StartFolderFiles(grid, edits);
    }

    // F, Shift+Del and dropping between tiles (spec §7.1). The ids are those selected at the key press.
    private void StartFolderFiles(GridViewModel grid, FolderEdits edits)
    {
        var add = new RelayCommand(() => _ = edits.PickAndAddAsync(grid.SelectedIds()),
            () => !_closing.IsCancellationRequested && !grid.IsTrashView && grid.Selection.Count > 0);
        var remove = new RelayCommand(
            () =>
            {
                if (grid.ShownFolder is { } shown) _ = edits.RemoveFilesAsync(shown, grid.SelectedIds());
            },
            () => !_closing.IsCancellationRequested && grid.ShownFolder is not null && grid.Selection.Count > 0);
        grid.AddToFolderCommand = add;
        grid.RemoveFromFolderCommand = remove;
        // The Trash command's state changes exactly when these do: with the selection, the view and the list.
        grid.Commands.TrashCommand.CanExecuteChanged += (_, _) =>
        {
            add.NotifyCanExecuteChanged();
            remove.NotifyCanExecuteChanged();
        };
        grid.MoveInFolder = edits.MoveFilesAsync;
        edits.FilesLeft += grid.RemoveFromFolder;
    }

    private static SidebarCounts StartCounts(LibraryHost host, UiContext ui, FolderTreeViewModel folders)
    {
        var counts = new SidebarCounts(host, ui.Delay) { WithSubfolders = folders.IncludeSubfolders };
        folders.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FolderTreeViewModel.IncludeSubfolders)) counts.WithSubfolders = folders.IncludeSubfolders;
        };
        counts.Start();
        return counts;
    }

    // The covers go to the rows the sidebar says are on screen.
    private void StartCovers(LibraryHost host, UiContext ui, SidebarCounts counts)
    {
        Covers = new SidebarCovers(counts, new CoverLoader(host), ui.Dispatcher);
        Folders!.RowsShown += rows =>
        {
            _folderRows = [.. rows.OfType<FolderRowViewModel>()];
            Covers.Show(_folderRows, _smartRows);
        };
        SmartFolders!.RowsShown += rows =>
        {
            _smartRows = [.. rows.OfType<SmartRowViewModel>()];
            Covers.Show(_folderRows, _smartRows);
        };
    }

    /// <summary>The library is closing: stops the counts and the covers and waits for their readings.</summary>
    internal Task CloseCountsAsync()
    {
        if (Counts is not { } counts) return Task.CompletedTask;
        counts.Changed -= OnCountsChanged;
        return Task.WhenAll(Covers?.CloseAsync() ?? Task.CompletedTask, counts.DisposeAsync().AsTask());
    }

    private void OpenFolder(long folder)
    {
        if (_closing.IsCancellationRequested || Search is not { } search || Host?.Folders.Tree.Get(folder) is not { } node) return;
        if (search.Folder is { } open && open.Folder == folder && SelectedView is null) return;
        using var held = Title.Hold();
        var scope = new FolderScopeViewModel(folder, Folders!, CloseFolder) { Name = node.Name };
        scope.HasSubfolders = Host.Folders.Tree.Children(folder).Count > 0;
        _lastFiles = NavItems.First(n => n.Key == "all");
        SelectedView = null;
        IsTagsView = false;
        TagsPage?.Hide();
        search.Folder?.Detach();
        _scoped = ScopedFolders(scope);
        search.SetScope(scope, LibraryView.All);
        Folders!.SetCurrent(folder);
        SmartFolders?.Forget();
    }

    // The saved search takes the place of what is shown; no place is marked while it is open, as with a folder.
    private void OpenSmart(SmartSearch saved)
    {
        if (_closing.IsCancellationRequested || Search is not { } search) return;
        using var held = Title.Hold();
        // Before the bar changes: on the Tags page its search would be taken for one typed there.
        IsTagsView = false;
        TagsPage?.Hide();
        if (search.Folder is { } scope)
        {
            scope.Detach();
            _scoped = [];
            Folders?.SetCurrent(null);
        }

        search.Restore(saved.Text, saved.View, saved.Sort);
        // The bar has that view already, and the Tags page goes back to it.
        _lastFiles = NavItems.First(n => ViewOf(n) == saved.View);
        SelectedView = null;
    }

    // The open smart folder was deleted: its list stays, and it is the last place's again.
    private void MarkLastPlace()
    {
        if (SelectedView is not null || IsTagsView || Search?.Folder is not null || SmartFolders?.OpenName is not null) return;
        using var held = Title.Hold();
        SelectedView = _lastFiles;
    }

    private void CloseFolder() => SelectedView = NavItems.First(n => n.Key == "all");

    // A view of the list above was chosen: the folder closes, and the view is searched without it.
    private void LeaveFolder(LibraryView? view)
    {
        if (Search?.Folder is not { } scope) return;
        scope.Detach();
        _scoped = [];
        Folders?.SetCurrent(null);
        Search.SetScope(null, view);
    }

    private HashSet<long> ScopedFolders(FolderScopeViewModel scope) =>
        scope.IncludeSubfolders ? [.. Host!.Folders.Tree.WithDescendants(scope.Folder)] : [scope.Folder];

    private void OnFoldersChanged(FoldersChanged change)
    {
        if (_closing.IsCancellationRequested) return;
        Folders?.Refresh();
        if (change.Smart) SmartFolders?.Refresh();
        // An import tells of its folders many times a second: what has to be read for that waits for the import's next reading.
        if (change.Tree && !change.Elsewhere) RefreshPlaces();
        if (change.Tree && change.Elsewhere)
        {
            _placesChanged = true;
            ReadSoon();
        }

        if (Search is not { } search) return;
        if (change.Tree) search.FoldersChanged();
        if (search.Folder is not { } scope) return;
        if (Host!.Folders.Tree.Get(scope.Folder) is not { } node)
        {
            CloseFolder();
            return;
        }

        scope.Name = node.Name;
        scope.HasSubfolders = Host.Folders.Tree.Children(scope.Folder).Count > 0;
        Title.Refresh();   // a parent may have been renamed or moved
        var now = ScopedFolders(scope);
        var changed = !now.SetEquals(_scoped) || change.Files.Any(now.Contains);
        _scoped = now;
        // The own order is what the user arranges: it shows at once, with the selection and the place kept.
        var ordered = search.Sort == SortKey.FolderOrder && change.Files.Contains(scope.Folder);
        if (change.Elsewhere)
        {
            if (ordered) _orderArrived = scope.Folder;
            if (ordered || changed) ReadSoon();
        }
        else if (ordered) _ = Grid?.RefreshAsync();
        else if (changed) Grid?.RefreshIfUndisturbed();
    }

    private void RefreshPlaces()
    {
        if (Review is { Count: > 0 } review) _ = review.RefreshAsync();   // it names where held files go
    }

    // One reading during an import: the grid, in its own order with the selection and the place kept, and the review list.
    private void ReadArrived()
    {
        var order = _orderArrived is { } folder && Search is { Sort: SortKey.FolderOrder, Folder: { } open } && open.Folder == folder;
        _orderArrived = null;
        if (order) _ = Grid?.RefreshAsync();
        else Grid?.RefreshIfUndisturbed();
        if (!_placesChanged) return;
        _placesChanged = false;
        RefreshPlaces();
    }

    /// <summary>The library is closing: closes an open folder dialog and waits for the folder change in hand.</summary>
    internal Task CloseFoldersAsync()
    {
        Folders?.Close();
        SmartFolders?.Close();
        return FolderChanges?.CloseAsync() ?? Task.CompletedTask;
    }
}
