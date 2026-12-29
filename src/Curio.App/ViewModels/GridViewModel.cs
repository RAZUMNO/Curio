using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using Avalonia.Controls.Selection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Import;
using Curio.Core.Search;
using Curio.Data.Queries;

namespace Curio.App.ViewModels;

/// <summary>Why the grid's search shows nothing.</summary>
public enum EmptyReason
{
    /// <summary>The library has no file at all.</summary>
    NoFiles,

    /// <summary>"All files" is empty while the Trash is not.</summary>
    NoFilesHere,

    InboxEmpty,
    TrashEmpty,

    /// <summary>The open folder has no file (and the search has no terms).</summary>
    EmptyFolder,

    /// <summary>A search with terms found nothing.</summary>
    NoMatch,
}

/// <summary>
/// The grid of one library: runs a search and streams its ids into <see cref="Items"/>, holds the selection, loads what the
/// visible tiles show (<see cref="Tiles"/>) and trashes and restores (<see cref="Commands"/>). One search streams at a time:
/// a new one cancels the one before and waits for it. Everything a search posts to the UI carries its number and is dropped
/// there when a newer search (or <see cref="CloseAsync"/>) has taken over. A search can also be read again in place
/// (<see cref="RefreshAsync"/>): the result replaces the list in one step, keeping the scroll position and the selection.
/// Before that step the pictures of the first screenful are read, for a short while at most.
/// Public members are for the UI thread.
/// </summary>
public sealed partial class GridViewModel : ObservableObject
{
    // A reading in place waits this long at most for the pictures of its first screenful.
    private static readonly TimeSpan PrepareLimit = TimeSpan.FromMilliseconds(500);
    private const int PreparedIntoEmptyGrid = 48;   // no tile is realized to count
    private const int MaxPrepared = 200;

    private readonly LibraryHost _host;
    private readonly UiContext _ui;
    private readonly ISearchEngine _search;

    // Ids trashed or restored here that a stream which read the database before may still bring: left out of the views
    // they no longer belong to. Forgotten by the next search once no such work runs.
    private readonly HashSet<long> _trashed = [];
    private readonly HashSet<long> _restored = [];
    private readonly HashSet<long> _archived = [];   // left the Inbox view; a stream that read before may still bring them
    private readonly HashSet<long> _leftFolder = [];   // taken out of the open folder, the same way
    private CancellationTokenSource? _cts;
    private Task _run = Task.CompletedTask;
    private SearchRequest? _request;
    private PlayInGrid? _playSetting;   // as last saved: the settings file is read at the start and when it changes
    private int _current;   // the number of the latest search; written on the UI thread
    private bool _streaming;
    private Mode _mode;     // of the latest search
    private bool _refreshPending;
    private bool _skipped;   // a reading of what arrived was left out, the grid being disturbed
    private bool _catchUpPosted;
    private bool _atTop = true;
    private bool _painted;
    private bool _closed;
    private FileTile[] _prepared = [];   // held, so that they are the same tiles when the grid realizes them

    public GridViewModel(LibraryHost host, UiContext ui, UndoHistory? history = null)
        : this(host, ui, host.Search, history: history)
    {
    }

    internal GridViewModel(LibraryHost host, UiContext ui, ISearchEngine search, ITileSource? tiles = null, ILoopSource? loops = null,
        UndoHistory? history = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(search);
        _host = host;
        _ui = ui;
        _search = search;
        var cache = new ThumbnailMemoryCache(ThumbnailMemoryCache.DefaultCapBytes);
        Tiles = tiles is null ? new TileLoader(host, cache, ui.Dispatcher) : new TileLoader(tiles, cache, ui.Dispatcher);
        Player = new PreviewPlayer(loops ?? new LibraryLoopSource(host), ui.Dispatcher, ui.Playback)
        {
            // While playing through a scroll, the rows realized beyond the view load stills all the time: only those in view
            // come first then, or the loops would wait for the scroll to end.
            HoldRequests = () => Player!.PlayWhileScrolling ? Player.InView.Any(Tiles.IsLoadingThumbnail) : Tiles.IsLoadingThumbnails,
        };
        var settings = ui.AppSettings.Load();
        _playSetting = settings.PlayInGrid;
        Player.PlayWhileScrolling = settings.PlayWhileScrolling;
        ApplyPlayMode();
        host.SettingsChanged += OnSettingsChanged;
        Selection = new SelectionModel<FileTile> { SingleSelect = false };
        Commands = new TileCommands(this, host, ui, history ?? new UndoHistory());
        Selection.SelectionChanged += (_, _) =>
        {
            Commands.NotifyCanExecuteChanged();
            CatchUp();
        };
        MakeThumbnailCommand = new RelayCommand(MakeThumbnail);
        ShowCount(0);
    }

    public ResultList Items { get; } = new();

    /// <summary>
    /// The selected tiles, by index into <see cref="Items"/>. Read ids with <see cref="SelectedIds"/>: the model's selected
    /// items make a tile each. The view gives the model its source, on the UI thread (Avalonia subscribes to it there).
    /// </summary>
    public SelectionModel<FileTile> Selection { get; }

    public TileLoader Tiles { get; }

    /// <summary>Plays the preview loops of the tiles in view (the view says which those are).</summary>
    public PreviewPlayer Player { get; }

    public TileCommands Commands { get; }

    /// <summary>"Make a thumbnail…" of the one selected video or animation.</summary>
    public ICommand MakeThumbnailCommand { get; }

    /// <summary>"Archive" and "Return to Inbox" of the selection; the page sets them (null in tests of the grid alone).</summary>
    public ICommand? ArchiveCommand { get; set; }

    public ICommand? UnarchiveCommand { get; set; }

    /// <summary>"Add to folder…" (F) of the selection; the page sets these three.</summary>
    public ICommand? AddToFolderCommand { get; set; }

    /// <summary>"Remove from folder" (Shift+Del): the selection leaves the open folder.</summary>
    public ICommand? RemoveFromFolderCommand { get; set; }

    /// <summary>Tiles dropped between tiles in "My order": the folder, the files and the file they go before.</summary>
    internal Func<long, IReadOnlyList<long>, long?, Task>? MoveInFolder { get; set; }

    /// <summary>The open folder the search shown is in, or null.</summary>
    internal FolderScope? ShownFolder => _request?.Folder;

    /// <summary>A new list is coming in: its number is not there yet.</summary>
    internal bool IsStreaming => _streaming && _mode == Mode.New;

    /// <summary>The search shown is of a folder.</summary>
    [ObservableProperty]
    public partial bool IsFolderView { get; private set; }

    /// <summary>Tiles can be moved: the folder's own order is shown, all of it.</summary>
    // Not while a new result arrives: "the end" would not be the end. A reading in place still shows the whole list.
    public bool CanReorder => !_closed && !(_streaming && _mode == Mode.New) && _request is { Folder: not null, Sort.Key: Curio.Core.Search.SortKey.FolderOrder };

    /// <summary>Moves the files before the tile at <paramref name="index"/> (the count: to the end).</summary>
    public Task MoveToAsync(IReadOnlyList<long> files, int index)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (!CanReorder || MoveInFolder is not { } move) return Task.CompletedTask;
        return move(_request!.Folder!.Folder, files, index >= 0 && index < Items.Count ? Items.IdAt(index) : null);
    }

    /// <summary>The files left the folder: their tiles leave its view.</summary>
    internal void RemoveFromFolder(long folder, IReadOnlyCollection<long> ids)
    {
        if (_closed || ShownFolder?.Folder != folder) return;
        var gone = ids.ToHashSet();
        _leftFolder.UnionWith(gone);
        RemoveAndRefocus(gone, Remove, someStayed: Selection.Count > 0);
    }

    /// <summary>"Export…" of the selection; the page sets it.</summary>
    public ICommand? ExportCommand { get; set; }

    /// <summary>The search shown is of the Inbox.</summary>
    internal bool IsInboxView => _request?.View == LibraryView.Inbox;

    /// <summary>"Make a thumbnail…" was asked for this file, and the library's files are free.</summary>
    public event Action<long>? MakeThumbnailRequested;

    /// <summary>One file is selected, it is a video or a GIF or WebP animation and its thumbnails are made.</summary>
    public bool CanMakeThumbnail =>
        Selection.Count == 1 && Selection.SelectedItem?.Info is { State: DecodeState.Ok } info
        && TileBadges.KindOf(info.Mime, info.FrameCount) is TilePlaceholder.Video or TilePlaceholder.Animation
        && info.Mime != "image/png";   // an APNG: only its default picture can be read, so there is nothing to choose

    /// <summary>"1,234 files…" while ids stream in, "1,234 files" when they are all there.</summary>
    [ObservableProperty]
    public partial string CountText { get; private set; }

    /// <summary>The number <see cref="CountText"/> says.</summary>
    public int Counted { get; private set; }

    /// <summary>True when the last search finished without finding anything.</summary>
    [ObservableProperty]
    public partial bool FoundNothing { get; private set; }

    /// <summary>Why, when <see cref="FoundNothing"/>: about the search that ran, not what the box holds now.</summary>
    [ObservableProperty]
    public partial EmptyReason EmptyReason { get; private set; }

    /// <summary>True while the grid shows the Trash.</summary>
    [ObservableProperty]
    public partial bool IsTrashView { get; private set; }

    /// <summary>Set by the view: the grid is scrolled to its top.</summary>
    public bool AtTop
    {
        get => _atTop;
        set
        {
            _atTop = value;
            CatchUp();
        }
    }

    /// <summary>Raised once, after the grid was first laid out.</summary>
    public event Action? FirstPaint;

    /// <summary>The search failed, with the message; the grid is empty.</summary>
    public event Action<string>? Failed;

    public event Action<IReadOnlyList<DeletedHashNotice>>? DeletedFound;

    /// <summary>The tile at this index should get the keyboard focus (not the selection).</summary>
    public event Action<int>? FocusRequested;

    /// <summary>The ids of the selected tiles, in the grid's order. Makes no tiles.</summary>
    public IReadOnlyList<long> SelectedIds()
    {
        var ids = new List<long>(Selection.Count);
        foreach (var index in Selection.SelectedIndexes)
        {
            if (index >= 0 && index < Items.Count) ids.Add(Items.IdAt(index));
        }

        return ids;
    }

    /// <summary>Replaces the grid's content with the result of <paramref name="request"/>; completes when the stream ended.</summary>
    public Task RunAsync(SearchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Start(request, Mode.New);
    }

    /// <summary>The same search written another way: read in place, keeping the scroll position and the selection.</summary>
    public Task ReplaceAsync(SearchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Start(request, Mode.InPlace);
    }

    /// <summary>Reads the current search again, in place.</summary>
    public Task RefreshAsync() => _request is null ? Task.CompletedTask : Start(_request, Mode.InPlace);

    /// <summary>
    /// New files arrived: reads the search again in place, but only when nothing of the user's would be lost, that is the
    /// grid is empty, or at its top with nothing selected. While a search still streams, decided once it ended. A reading
    /// left out runs once the grid is that way again, unless another search or reading started meanwhile.
    /// </summary>
    public void RefreshIfUndisturbed()
    {
        if (_closed || _request is null) return;
        if (_streaming) _refreshPending = true;
        else if (Undisturbed) _ = Start(_request, Mode.InPlaceIfUndisturbed);
        else _skipped = true;
    }

    /// <summary>Applies "Play in grid" again, asking Windows anew when it is not set.</summary>
    public void ApplyPlayMode()
    {
        if (!_closed) Player.Mode = AnimationSettings.Effective(_playSetting, SystemAnimations);
    }

    /// <summary>Waits for the limit of a reading's preparation (tests replace it).</summary>
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    /// <summary>Whether Windows has animation effects on (tests replace it).</summary>
    internal Func<bool> SystemAnimations { get; set; } = AnimationSettings.AnimationsEnabled;

    private void OnSettingsChanged()
    {
        var settings = _ui.AppSettings.Load();
        _ui.Dispatcher.Post(() =>
        {
            _playSetting = settings.PlayInGrid;
            Player.PlayWhileScrolling = settings.PlayWhileScrolling;
            ApplyPlayMode();
        });
    }

    public void Painted()
    {
        if (_painted || _closed) return;
        _painted = true;
        FirstPaint?.Invoke();
    }

    /// <summary>
    /// The library is closing: cancels the running search, the tile loads and the trash work, and completes when all of them
    /// let go of the library.
    /// </summary>
    public Task CloseAsync()
    {
        _closed = true;
        _skipped = false;
        _current++;
        _prepared = [];
        _cts?.Cancel();
        _host.SettingsChanged -= OnSettingsChanged;
        return Task.WhenAll(_run, Tiles.CloseAsync(), Player.CloseAsync(), Commands.CloseAsync());
    }

    /// <summary>The files are in the Trash now: their tiles leave this view, which is not the Trash.</summary>
    internal void RemoveTrashed(IReadOnlyCollection<long> ids) => Remove(ids);

    /// <summary>The files are restored: their tiles leave the Trash view.</summary>
    internal void RemoveRestored(IReadOnlyCollection<long> ids) => Remove(ids);

    /// <summary>The files were archived: in the Inbox view their tiles leave, as trashed ones do.</summary>
    public void RemoveArchived(IReadOnlyCollection<long> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (_closed || !IsInboxView) return;
        var gone = ids.ToHashSet();
        _archived.UnionWith(gone);
        RemoveAndRefocus(gone, Remove, someStayed: false);
    }

    /// <summary>
    /// Takes the tiles of <paramref name="gone"/> out with <paramref name="remove"/> and focuses the file that follows.
    /// </summary>
    internal void RemoveAndRefocus(HashSet<long> gone, Action<IReadOnlyCollection<long>> remove, bool someStayed)
    {
        var first = 0;
        while (first < Items.Count && !gone.Contains(Items.IdAt(first))) first++;
        if (first == Items.Count) return;   // none of them is shown here
        remove(gone);
        // Focus only, never the selection: a second key press must not take the next file.
        // What could not be moved stays selected, and the focused tile may be among those gone: focus the first that stayed.
        if (Items.Count == 0) return;
        if (Selection.Count == 0) RequestFocus(Math.Min(first, Items.Count - 1));
        else if (someStayed) RequestFocus(Selection.SelectedIndex);
    }

    /// <summary>Remembers which way the files went, for the streams that may still bring them.</summary>
    internal void Moved(IReadOnlyCollection<long> ids, bool toTrash)
    {
        var (add, remove) = toTrash ? (_trashed, _restored) : (_restored, _trashed);
        foreach (var id in ids)
        {
            add.Add(id);
            remove.Remove(id);
        }
    }

    /// <summary>The files are deleted for good: no stream that still runs brings them back.</summary>
    internal void Deleted(IReadOnlyCollection<long> ids)
    {
        _trashed.UnionWith(ids);
        _restored.UnionWith(ids);
    }

    /// <summary>The search that ran has terms: it may hide files of the view.</summary>
    internal bool IsFiltered => _request is { Query: not (null or AndNode { Terms.Count: 0 }) };

    internal void RequestFocus(int index) => FocusRequested?.Invoke(index);

    // Without the files folder, or while a move has the files, it says so instead.
    private void MakeThumbnail()
    {
        if (_closed || !CanMakeThumbnail) return;
        string? refusal = null;
        if (!_host.Session.FilesRootAvailable) refusal = Strings.ToastFilesUnavailable;
        else
        {
            using var gate = _host.Session.Maintenance.TryEnterShared();
            if (gate is null) refusal = Strings.ToastLibraryBusy;
        }

        if (refusal is not null) _ui.Toasts.Show(new ToastMessage(refusal, []));
        else MakeThumbnailRequested?.Invoke(Items.IdAt(Selection.SelectedIndex));
    }

    private bool Undisturbed => Items.Count == 0 || (AtTop && Selection.Count == 0);

    // Posted: a step that empties the selection to fill it again is over by then, and no reading starts inside a
    // selection or scroll event.
    private void CatchUp()
    {
        if (!_skipped || _catchUpPosted || !Undisturbed) return;
        _catchUpPosted = true;
        _ui.Dispatcher.Post(() =>
        {
            _catchUpPosted = false;
            if (!_skipped || !Undisturbed) return;
            _skipped = false;
            RefreshIfUndisturbed();
        });
    }

    private void Remove(IReadOnlyCollection<long> ids)
    {
        // Above a thousand the list announces one Reset, which empties the selection: it is put back.
        if (ids.Count > 1_000) KeepingSelection(() => Items.RemoveIds(ids));
        else Items.RemoveIds(ids);
        ShowCount(Items.Count, _streaming);
        // Files that left a view are still in the library.
        if (!_streaming) SetFoundNothing(anyFile: true);
        Commands.NotifyCanExecuteChanged();
        CatchUp();   // the last tiles may be gone
    }

    private void KeepingSelection(Action change)
    {
        var selected = SelectedIds().ToHashSet();
        Selection.Clear();
        change();
        if (selected.Count == 0) return;
        Selection.BeginBatchUpdate();
        for (var i = 0; i < Items.Count; i++)
        {
            if (selected.Contains(Items.IdAt(i))) Selection.Select(i);
        }

        Selection.EndBatchUpdate();
    }

    private long[] Belonging(long[] ids)
    {
        var gone = IsTrashView ? _restored : _trashed;
        var archived = IsInboxView && _archived.Count > 0;
        return gone.Count == 0 && !archived && _leftFolder.Count == 0
            ? ids
            : [.. ids.Where(id => !gone.Contains(id) && !_leftFolder.Contains(id) && !(archived && _archived.Contains(id)))];
    }

    private Task Start(SearchRequest request, Mode mode)
    {
        if (_closed) return Task.CompletedTask;
        // A new search that is still streaming has shown only part of its result: reading it again is that search anew.
        if (_streaming && _mode == Mode.New) mode = Mode.New;
        _mode = mode;
        var previous = (Task: _run, Cts: _cts);
        previous.Cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var number = ++_current;
        _request = request;
        _streaming = true;
        _refreshPending = false;
        _skipped = false;    // and what a skipped reading would have brought
        _archived.Clear();   // this stream reads what was committed
        _leftFolder.Clear();
        IsFolderView = request.Folder is not null;
        if (!Commands.IsWorking)
        {
            _trashed.Clear();
            _restored.Clear();
        }

        if (mode == Mode.New)
        {
            _prepared = [];
            Selection.Clear();
            Items.Reset();
            IsTrashView = request.View == LibraryView.Trash;
            FoundNothing = false;
            ShowCount(0, streaming: true);
            Commands.NotifyCanExecuteChanged();
        }

        return _run = RunCoreAsync(request, mode, number, previous.Task, previous.Cts, cts.Token);
    }

    // Never throws: a failure is posted to the UI, a cancellation ends quietly.
    private async Task RunCoreAsync(SearchRequest request, Mode mode, int number, Task previous, CancellationTokenSource? previousCts,
        CancellationToken ct)
    {
        await previous.ConfigureAwait(false);
        previousCts?.Dispose();
        if (ct.IsCancellationRequested) return;
        _host.Maintenance.SearchStarted();
        try
        {
            var notices = mode == Mode.New ? NotifyDeletedAsync(request, number, ct) : Task.CompletedTask;
            try
            {
                var all = new List<long>();
                var found = 0;
                await Task.Run(async () =>
                {
                    await foreach (var chunk in _search.StreamIdsAsync(request, ct).WithCancellation(ct).ConfigureAwait(false))
                    {
                        found += chunk.Length;
                        if (mode != Mode.New)
                        {
                            all.AddRange(chunk);
                            continue;
                        }

                        Post(number, () =>
                        {
                            Items.Append(Belonging(chunk));
                            ShowCount(Items.Count, streaming: true);
                        });
                    }
                }, ct).ConfigureAwait(false);
                // Only an empty result needs to know whether there is anything to show at all.
                var anyFile = found > 0 || await AnyFileAsync(ct).ConfigureAwait(false);
                if (mode != Mode.New) await PrepareAsync(mode, all, number, ct).ConfigureAwait(false);
                Post(number, () => Finished(mode, all, anyFile));
            }
            finally
            {
                await notices.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // A newer search, or the library closing.
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Search failed: {e}");
            Post(number, () =>
            {
                _streaming = false;
                if (mode == Mode.New) Items.Reset();   // a failed reading in place leaves what is shown
                ShowCount(Items.Count);
                Failed?.Invoke(e.Message);
            });
        }
        finally
        {
            _host.Maintenance.SearchEnded();
        }
    }

    // New files would come in as blank tiles that fill some frames later, a flicker at every reading during an import: what
    // the first screenful of the new list needs is read first. After the limit the list is replaced with what is there.
    private async Task PrepareAsync(Mode mode, List<long> all, int number, CancellationToken ct)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = wait.Token;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var limit = Delay(PrepareLimit, token);
        _ui.Dispatcher.Post(() => _ = PrepareOnUiAsync());
        await Task.WhenAny(done.Task, limit).ConfigureAwait(false);
        await wait.CancelAsync().ConfigureAwait(false);

        async Task PrepareOnUiAsync()
        {
            try
            {
                if (token.IsCancellationRequested || number != _current || !Replaces(mode) || !AtTop) return;   // scrolled down, the first tiles are not in view
                var screenful = Tiles.LoadedCount is > 0 and var realized ? Math.Min(realized, MaxPrepared) : PreparedIntoEmptyGrid;
                _prepared = [.. Belonging([.. all.Take(screenful)]).Distinct().Select(Items.TileOf)];
                await Tiles.PrepareAsync(_prepared, token).ConfigureAwait(false);
            }
            finally
            {
                done.TrySetResult();
            }
        }
    }

    // Whether a reading in this mode replaces the list now; what the user does meanwhile counts, so ask on the UI thread.
    private bool Replaces(Mode mode) => mode == Mode.InPlace || (mode == Mode.InPlaceIfUndisturbed && Undisturbed);

    // A failure to look says nothing about the search: assume there are files, which claims less.
    private async Task<bool> AnyFileAsync(CancellationToken ct)
    {
        try
        {
            return await FileQueries.AnyAsync(_host.Session.Db, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            Trace.TraceWarning($"The library's files could not be looked for: {e.Message}");
            return true;
        }
    }

    private void SetFoundNothing(bool anyFile)
    {
        if (Items.Count == 0 && _request is { } request)
        {
            EmptyReason = IsFiltered ? EmptyReason.NoMatch
                : request.Folder is not null ? EmptyReason.EmptyFolder
                : request.View == LibraryView.Trash ? EmptyReason.TrashEmpty
                : !anyFile ? EmptyReason.NoFiles
                : request.View == LibraryView.Inbox ? EmptyReason.InboxEmpty
                : EmptyReason.NoFilesHere;
        }

        FoundNothing = Items.Count == 0;
    }

    private void Finished(Mode mode, List<long> all, bool anyFile)
    {
        _streaming = false;
        if (Replaces(mode))
        {
            long[] ids = Belonging([.. all]);
            KeepingSelection(() => Items.Replace(ids));
        }
        else if (mode == Mode.InPlaceIfUndisturbed)
        {
            _skipped = true;
        }

        ShowCount(Items.Count);
        SetFoundNothing(anyFile);
        Commands.NotifyCanExecuteChanged();
        if (!_refreshPending) return;
        _refreshPending = false;
        RefreshIfUndisturbed();
    }

    // The "you deleted this file" lines are extra: their failure does not fail the search.
    private async Task NotifyDeletedAsync(SearchRequest request, int number, CancellationToken ct)
    {
        try
        {
            var found = await _search.DeletedHashesAsync(request.Query, ct).ConfigureAwait(false);
            if (found.Count > 0) Post(number, () => DeletedFound?.Invoke(found));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The deleted hashes could not be looked up: {e.Message}");
        }
    }

    private void Post(int number, Action action) => _ui.Dispatcher.Post(() =>
    {
        if (number == Volatile.Read(ref _current)) action();
    });

    /// <summary>"1 file", "1,234 files", and with an ellipsis while ids still stream in.</summary>
    private void ShowCount(int count, bool streaming = false)
    {
        Counted = count;   // first: who hears of the text reads the number
        CountText = Count(count, streaming);
    }

    internal static string Count(int count, bool streaming = false) =>
        count == 1
            ? streaming ? Strings.StatusItemCountStreamingOne : Strings.StatusItemCountOne
            : string.Format(CultureInfo.CurrentCulture, streaming ? Strings.StatusItemCountStreaming : Strings.StatusItemCount, count);

    private enum Mode { New, InPlace, InPlaceIfUndisturbed }
}
