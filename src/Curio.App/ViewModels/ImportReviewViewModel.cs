using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls.Selection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;

namespace Curio.App.ViewModels;

/// <summary>A choice of the kind filter; a null <see cref="Kind"/> shows everything.</summary>
public sealed record ReviewFilter(string? Kind, string Title);

/// <summary>
/// The Review tab: the newcomers waiting for a decision, newest first. Each action takes the selected items at the moment
/// of the press, only those of the kinds the button is for, and leaves out the ones already being worked on; the items are
/// handled one at a time on a worker, and one whose action failed stays with the reason. Lists are read off the UI thread.
/// <see cref="CloseAsync"/> (the library is closing) finishes the item in hand and stops. Public members are for the UI thread.
/// </summary>
public sealed partial class ImportReviewViewModel : ObservableObject
{
    private static readonly TimeSpan InHandGrace = TimeSpan.FromSeconds(5);

    private readonly LibraryHost _host;
    private readonly UiContext _ui;
    private readonly CancellationTokenSource _closing = new();
    private readonly HashSet<long> _busy = [];
    private readonly List<Task> _reads = [];
    private readonly Dictionary<long, ReviewItemViewModel> _byId = [];
    private List<ReviewItemViewModel> _all = [];   // newest first
    private Task _work = Task.CompletedTask;
    private Task _reading = Task.CompletedTask;   // the latest run of readings
    private bool _isReading;
    private int _asked;
    private bool _closed;
    private ReviewPeekViewModel? _peek;
    private readonly List<Task> _pictures = [];   // the comparisons' and peeks' pictures still being made; locked
    private ReviewItemViewModel? _compared;
    private bool _comparing;
    private bool _onScreen = true;
    private readonly List<(ToastMessage Toast, long[] Ids)> _offers = [];

    public ImportReviewViewModel(LibraryHost host, UiContext ui)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        _host = host;
        _ui = ui;
        RenderStaged = (path, type, side, ct) => host.Thumbs.RenderStagedAsync(path, type, side, ct);
        MatchThumb = (id, ct) => host.Thumbs.GetAsync(id, ThumbKind.T768, ct);
        Filters =
        [
            new ReviewFilter(null, Strings.ReviewFilterAll),
            new ReviewFilter(ImportReasons.NearMatch, Strings.ReviewFilterNear),
            new ReviewFilter(ImportReasons.PreviouslyDeleted, Strings.ReviewFilterDeleted),
            new ReviewFilter(ImportReasons.InTrash, Strings.ReviewFilterTrash),
        ];
        SelectedFilter = Filters[0];
        Selection = new SelectionModel<ReviewItemViewModel> { SingleSelect = false };
        Selection.SelectionChanged += (_, _) => UpdateActions();
        SkipCommand = Command(SkipAsync, () => ShowImportActions);
        ImportAnywayCommand = Command(ImportAnywayAsync, () => ShowImportActions);
        RestoreCommand = Command(RestoreAsync, () => ShowTrashActions);
        DiscardCommand = Command(DiscardAsync, () => ShowTrashActions);
        LaterCommand = new RelayCommand(Later, () => ShowTrashActions);
        PeekCommand = new RelayCommand(Peek, () => CanPeek);
        _ = RefreshAsync();
    }

    public ObservableCollection<ReviewItemViewModel> Items { get; } = [];

    /// <summary>The list is on a view: one selected item alone gets its <see cref="ReviewItemViewModel.Comparison"/>.</summary>
    internal bool Comparing
    {
        set
        {
            _comparing = value;
            ShowComparison();
        }
    }

    /// <summary>
    /// The right side shows this tab; the page sets it. A list on a view that is out of sight compares nothing.
    /// </summary>
    internal bool IsOnScreen
    {
        set
        {
            _onScreen = value;
            ShowComparison();
        }
    }

    public SelectionModel<ReviewItemViewModel> Selection { get; }

    public IReadOnlyList<ReviewFilter> Filters { get; }

    [ObservableProperty]
    public partial ReviewFilter SelectedFilter { get; set; }

    public string? KindFilter
    {
        get => SelectedFilter.Kind;
        set => SelectedFilter = Filters.First(f => f.Kind == value);
    }

    /// <summary>How many items wait, whatever the filter shows: the tab header.</summary>
    [ObservableProperty]
    public partial int Count { get; private set; }

    public bool IsEmpty => Items.Count == 0;

    public string EmptyText => Count == 0 ? Strings.ReviewEmpty : Strings.ReviewEmptyKind;

    public bool ShowImportActions => !_closed && Selected().Any(i => i.Kind != ImportReasons.InTrash);

    public bool ShowTrashActions => !_closed && Selected().Any(i => i.Kind == ImportReasons.InTrash);

    public bool CanPeek => !_closed && Selection.Count == 1 && Selected().FirstOrDefault() is { } item && MayRead(item);

    public IAsyncRelayCommand SkipCommand { get; }

    public IAsyncRelayCommand ImportAnywayCommand { get; }

    public IAsyncRelayCommand RestoreCommand { get; }

    public IAsyncRelayCommand DiscardCommand { get; }

    public IRelayCommand LaterCommand { get; }

    public IRelayCommand PeekCommand { get; }

    /// <summary>Asks to show the Review tab (the in-Trash prompt).</summary>
    public event Action? OpenRequested;

    /// <summary>Files entered the library or came back from the Trash.</summary>
    public event Action? LibraryChanged;

    public event Action<ReviewPeekViewModel>? PeekRequested;

    /// <summary>Test seam: the peek's render of a held copy.</summary>
    internal Func<string, FileType, int, CancellationToken, Task<EncodedThumb?>> RenderStaged { get; set; }

    /// <summary>Test seam: the peek's thumbnail of a library file.</summary>
    internal Func<long, CancellationToken, Task<EncodedThumb?>> MatchThumb { get; set; }

    /// <summary>Test seam: called as a reading is taken note of, on the thread that does so.</summary>
    internal Action? Starting { get; set; }

    /// <summary>Test seam: called on the worker as a reading of the list starts.</summary>
    internal Action? Reading { get; set; }

    /// <summary>Test seam: called on the worker as an item's action starts.</summary>
    internal Action<long>? Acting { get; set; }

    /// <summary>
    /// Reads the list again; completes once a reading that began after this call is shown. One reading runs at a time and
    /// one waits, however often it is asked for.
    /// </summary>
    public Task RefreshAsync()
    {
        if (_closed) return Task.CompletedTask;
        _asked++;
        if (_isReading) return _reading;
        _isReading = true;
        return _reading = ReadAsync();
    }

    /// <summary>The held in-Trash items that <paramref name="report"/>'s batch made.</summary>
    internal long[] HeldInTrash(ImportReport report)
    {
        var sources = report.Problems
            .Where(p => p.Kind == nameof(ImportOutcomeKind.HeldForReview) && ImportReasons.Code(p.Reason) == ImportReasons.InTrash)
            .Select(p => p.SourcePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // An older hold may name the same trashed file: the source tells this batch's apart.
        return [.. _all.Where(i => i.Kind == ImportReasons.InTrash && i.Entry.Item.MatchFileId is long id && report.InTrashFileIds.Contains(id)
                                   && i.SourcePath is { } s && sources.Contains(s)).Select(i => i.Id)];
    }

    internal ReviewItemViewModel? Find(long id) => _byId.GetValueOrDefault(id);

    /// <summary>Shows the in-Trash items only, those of <paramref name="ids"/> selected, and asks for the tab.</summary>
    internal void ShowInTrash(IReadOnlyCollection<long> ids)
    {
        if (_closed) return;
        KindFilter = ImportReasons.InTrash;
        Selection.Clear();
        for (var i = 0; i < Items.Count; i++)
        {
            if (ids.Contains(Items[i].Id)) Selection.Select(i);
        }

        OpenRequested?.Invoke();
    }

    /// <summary>A toast that offers actions on <paramref name="ids"/>: withdrawn once none of them waits any more.</summary>
    internal void Offer(ToastMessage toast, long[] ids) => _offers.Add((toast, ids));

    /// <param name="tellByToast">The action comes from a toast, maybe with the tab unopened: a failure is said on a toast too.</param>
    internal Task RestoreAsync(IReadOnlyList<long> ids, bool tellByToast = false) => Enqueue(ids, inTrash: true, ReviewAction.Restore, tellByToast);

    /// <inheritdoc cref="RestoreAsync(IReadOnlyList{long}, bool)"/>
    internal Task DiscardAsync(IReadOnlyList<long> ids, bool tellByToast = false) => Enqueue(ids, inTrash: true, ReviewAction.Discard, tellByToast);

    /// <summary>Finishes the item in hand, stops, closes the peek and completes when the library is let go.</summary>
    internal Task CloseAsync()
    {
        if (!_closed)
        {
            _closed = true;
            _closing.Cancel();
            _peek?.Close();
            UpdateActions();
        }

        return Task.WhenAll(_reads.Append(_work))
            .ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    partial void OnSelectedFilterChanged(ReviewFilter value)
    {
        if (Selection is null) return;   // set in the constructor, before the list exists
        Selection.Clear();
        Items.Clear();
        foreach (var item in _all.Where(Shown)) Items.Add(item);
        ListChanged();
    }

    private IAsyncRelayCommand Command(Func<Task> run, Func<bool> can) =>
        new AsyncRelayCommand(run, can, AsyncRelayCommandOptions.AllowConcurrentExecutions);

    private IEnumerable<ReviewItemViewModel> Selected() => Selection.SelectedItems.OfType<ReviewItemViewModel>();

    private bool Shown(ReviewItemViewModel item) => KindFilter is null || item.Kind == KindFilter;

    // Called on the UI thread, and never suspends off it with anything it shares: the next reading starts inside the
    // posted action, only the waiting is outside.
    private async Task ReadAsync()
    {
        var next = StartRead();
        var done = false;
        while (!done)
        {
            var (read, asked) = next;
            List<ReviewEntry>? entries;
            try
            {
                entries = await read.ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Review: the list could not be read: {e}");
                entries = null;
            }

            // Decided on the UI thread, where it is asked for: one overtaken (also while this was posted) is not shown.
            await PostAsync(() =>
            {
                if (!_closed && asked != _asked)
                {
                    next = StartRead();
                    return;
                }

                done = true;
                _isReading = false;
                if (!_closed && entries is not null) Apply(entries);
            }).ConfigureAwait(false);
        }
    }

    private (Task<List<ReviewEntry>> Read, int Asked) StartRead()
    {
        var read = Task.Run(() =>
        {
            Reading?.Invoke();
            using var c = _host.Session.Db.OpenReader();
            return ReviewItemViewModel.Read(c, _host.Session.Layout, _host.Folders.Tree);
        });
        Starting?.Invoke();
        _reads.RemoveAll(t => t.IsCompleted);
        _reads.Add(read);
        return (read, _asked);
    }

    private Task PostAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Dispatcher.Post(() =>
        {
            try
            {
                action();
            }
            finally
            {
                done.SetResult();
            }
        });
        return done.Task;
    }

    // Keeps the rows that stay (their selection and their problem with them).
    private void Apply(List<ReviewEntry> entries)
    {
        var all = new List<ReviewItemViewModel>(entries.Count);
        foreach (var entry in entries)
        {
            if (_byId.TryGetValue(entry.Item.Id, out var item)) item.Update(entry);
            else _byId[entry.Item.Id] = item = new ReviewItemViewModel(entry);
            all.Add(item);
        }

        var kept = all.Select(i => i.Id).ToHashSet();
        foreach (var gone in _byId.Keys.Where(id => !kept.Contains(id)).ToList()) _byId.Remove(gone);
        _all = all;
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (!kept.Contains(Items[i].Id)) Items.RemoveAt(i);
        }

        // Not in the constructor: a source subscribes on the UI thread only, and the page is also built off it in tests. Set
        // before the list view exists too, so that the in-Trash prompt can select.
        if (Selection.Source is null && _all.Count > 0) Selection.Source = Items;
        var at = 0;
        foreach (var item in _all.Where(Shown))
        {
            if (at >= Items.Count || !ReferenceEquals(Items[at], item)) Items.Insert(at, item);
            at++;
        }

        ListChanged();
    }

    private void Remove(long id)
    {
        if (!_byId.Remove(id, out var item)) return;
        _all.Remove(item);
        Items.Remove(item);
        ListChanged();
    }

    private void ListChanged()
    {
        Count = _all.Count;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        for (var i = _offers.Count - 1; i >= 0; i--)
        {
            if (_offers[i].Ids.Any(_byId.ContainsKey)) continue;
            (_ui.Toasts as IToastTracker)?.Withdraw(_offers[i].Toast);
            _offers.RemoveAt(i);
        }

        UpdateActions();
    }

    // A held copy an action has in hand, or waits for, must be free to move or delete: neither the item's own nor the one
    // it looks like is read. A match that left the list is not read either: its copy is gone, and the next reading of
    // the list says what is there now.
    private bool MayRead(ReviewItemViewModel item) =>
        !_busy.Contains(item.Id)
        && (item.Entry.Match.Staged?.Id is not { } match || (!_busy.Contains(match) && _byId.ContainsKey(match)));

    private void ShowComparison()
    {
        var item = _comparing && _onScreen && !_closed && Selection.Count == 1 ? Selected().FirstOrDefault() : null;
        if (item is not null && !MayRead(item)) item = null;
        if (ReferenceEquals(item, _compared) && (item is null || Same(item.Comparison!, item.Entry))) return;
        if (_compared?.Comparison is { } old)
        {
            _compared.Comparison = null;   // the view lets go of the pictures first
            old.Peek.Close();
        }

        _compared = item;
        if (item is null) return;
        var comparison = new ReviewComparisonViewModel(item.Entry, Load(item));
        item.Comparison = comparison;
        Track(comparison.Peek);
    }

    // Closing and the next action wait for a picture still being made, also of one that was replaced or closed.
    private void Track(ReviewPeekViewModel peek)
    {
        lock (_pictures)
        {
            _pictures.RemoveAll(t => t.IsCompleted);
            _pictures.Add(peek.Loaded);
        }

        _reads.RemoveAll(t => t.IsCompleted);
        _reads.Add(peek.Loaded);
    }

    // Whether a later reading of the row still matches the same thing.
    private static bool Same(ReviewComparisonViewModel shown, ReviewEntry entry) =>
        shown.Match == (entry.Match.Kind, entry.Match.FileId, entry.Match.Staged?.Id, entry.Match.Hash);

    private void UpdateActions()
    {
        ShowComparison();
        OnPropertyChanged(nameof(ShowImportActions));
        OnPropertyChanged(nameof(ShowTrashActions));
        OnPropertyChanged(nameof(CanPeek));
        SkipCommand?.NotifyCanExecuteChanged();
        ImportAnywayCommand?.NotifyCanExecuteChanged();
        RestoreCommand?.NotifyCanExecuteChanged();
        DiscardCommand?.NotifyCanExecuteChanged();
        LaterCommand?.NotifyCanExecuteChanged();
        PeekCommand?.NotifyCanExecuteChanged();
    }

    private long[] SelectedIds() => [.. Selected().Select(i => i.Id)];

    private Task SkipAsync() => Enqueue(SelectedIds(), inTrash: false, ReviewAction.Skip);

    private Task ImportAnywayAsync() => Enqueue(SelectedIds(), inTrash: false, ReviewAction.ImportAnyway);

    private Task RestoreAsync() => RestoreAsync(SelectedIds());

    private Task DiscardAsync() => DiscardAsync(SelectedIds());

    private void Later()
    {
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i].Kind == ImportReasons.InTrash) Selection.Deselect(i);
        }
    }

    private Task Enqueue(IReadOnlyList<long> ids, bool inTrash, ReviewAction action, bool tellByToast = false)
    {
        if (_closed) return Task.CompletedTask;
        long[] taken = [.. ids.Where(id => !_busy.Contains(id) && Find(id) is { } item && item.Kind == ImportReasons.InTrash == inTrash)];
        if (taken.Length == 0) return Task.CompletedTask;
        // Every action moves or deletes the held copy: without the files folder the item is left as it is.
        if (!_host.Session.FilesRootAvailable)
        {
            _ui.Toasts.Show(new ToastMessage(Strings.ToastFilesUnavailable, []));
            return Task.CompletedTask;
        }

        _busy.UnionWith(taken);
        UpdateActions();
        var names = taken.ToDictionary(id => id, id => Find(id)!.Name);
        foreach (var id in taken) Find(id)!.Problem = null;
        var previous = _work;
        var ct = _closing.Token;
        var held = action is ReviewAction.Skip or ReviewAction.Discard ? taken.Select(id => Find(id)!.Entry).ToArray() : [];
        // Waits for nothing that needs the UI thread, or gives it up when closing: closing awaits it from there.
        var work = Task.Run(async () =>
        {
            // The action before first: what it did is what this one has to judge.
            await previous.ConfigureAwait(false);
            // A picture still being made may hold a held copy open. Taken now that the action starts: from the press on,
            // none of these items' copies is opened. Closing does not wait for them.
            Task pictures;
            lock (_pictures) pictures = Task.WhenAll(_pictures);
            try
            {
                await pictures.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new Result();
            }

            IReadOnlyDictionary<long, ReviewEntry>? entries = null;
            var agreed = new HashSet<long>();
            if (held.Length > 0)
            {
                if (!await MayDeleteAsync(held, agreed, ct).ConfigureAwait(false)) return new Result();
                entries = held.ToDictionary(e => e.Item.Id);
            }

            return await ActAsync(taken, names, action, entries, agreed, ct).ConfigureAwait(false);
        }, CancellationToken.None);
        _work = work;
        return CompleteAsync(work, taken, names, action, tellByToast);
    }

    /// <summary>
    /// True when the held copies of <paramref name="entries"/> may be deleted: none may be the only copy left, or the user
    /// said to delete them anyway (their ids go into <paramref name="agreed"/>). Never throws; false once the library closes.
    /// </summary>
    private async Task<bool> MayDeleteAsync(ReviewEntry[] entries, HashSet<long> agreed, CancellationToken ct)
    {
        try
        {
            var last = new List<long>();
            foreach (var entry in entries)
            {
                if (await IsLastCopyAsync(entry, ct).ConfigureAwait(false)) last.Add(entry.Item.Id);
            }

            if (last.Count == 0) return !ct.IsCancellationRequested;
            Task<bool>? answer = null;
            await PostAsync(() =>
            {
                if (_closed) return;
                answer = _ui.Dialogs.ConfirmAsync(Strings.ReviewConfirmDeleteTitle,
                    last.Count == 1 ? Strings.ReviewConfirmDeleteOne : Format(Strings.ReviewConfirmDeleteMany, last.Count),
                    Strings.ReviewConfirmDeleteButton, cancelByDefault: true, danger: true);
            }).WaitAsync(ct).ConfigureAwait(false);
            if (answer is null || !await answer.WaitAsync(ct).ConfigureAwait(false) || ct.IsCancellationRequested) return false;
            agreed.UnionWith(last);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (FilesRootUnavailableException)
        {
            _ui.Toasts.Show(new ToastMessage(Strings.ToastFilesUnavailable, []));
            return false;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Nothing is deleted when it cannot be told whether that is safe.
            Trace.TraceWarning($"Review: could not ask before deleting: {e}");
            _ui.Toasts.Show(new ToastMessage(Strings.ReviewConfirmCheckFailed, []));
            return false;
        }
    }

    // The library first (closing waits for it), then the original, which may be on a drive that does not answer.
    private async Task<bool> IsLastCopyAsync(ReviewEntry entry, CancellationToken ct) =>
        HeldIsTheOnlyCopyHere(entry)
        && !await Task.Run(() => OriginalInPlaceAsync(entry, ct), CancellationToken.None).WaitAsync(ct).ConfigureAwait(false);

    // A library file with the same bytes keeps them (the actions put the held copy in its place when it is missing), and a
    // held copy that is gone is nothing to delete; gone only when the folder is the library's.
    private bool HeldIsTheOnlyCopyHere(ReviewEntry entry)
    {
        if (!_host.Session.Files.Exists(Path.Combine(_host.Session.Layout.StagingDir, entry.Item.StagedName)))
            return _host.Session.ProveFilesRoot() ? false : throw new FilesRootUnavailableException();
        using var c = _host.Session.Db.OpenReader();
        return FilesRepository.GetBySha(c, null, entry.Item.File.Sha256) is null;
    }

    // In place: the file at the original's path holds the held bytes (size first, then SHA-256). A file the library check
    // held never had an original.
    private async Task<bool> OriginalInPlaceAsync(ReviewEntry entry, CancellationToken ct)
    {
        if (entry.FromLibraryCheck || entry.Item.SourcePath is not { } source) return false;
        var files = _host.Session.Files;
        try
        {
            return files.Stat(source) is { } stat && stat.Size == entry.Item.File.Size
                && await LibraryCheck.Sha256Async(files, source, ct).ConfigureAwait(false) == entry.Item.File.Sha256;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    // Never throws.
    private async Task<Result> ActAsync(long[] ids, Dictionary<long, string> names, ReviewAction action,
        IReadOnlyDictionary<long, ReviewEntry>? held, HashSet<long> agreed, CancellationToken ct)
    {
        var result = new Result();
        // Closing lets the item in hand finish, but not wait for ever on an original whose drive does not answer.
        using var inHand = new CancellationTokenSource();
        using var closed = ct.Register(() => inHand.CancelAfter(InHandGrace));
        foreach (var id in ids)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                Acting?.Invoke(id);
                // Right before a delete the user did not agree to: the original must still be there.
                if (held is not null && !agreed.Contains(id) && await IsLastCopyAsync(held[id], inHand.Token).ConfigureAwait(false))
                {
                    result.Failed[id] = new Failure(Strings.ReviewOriginalChanged, Strings.ReviewOriginalChanged);
                    continue;
                }

                var outcome = action switch
                {
                    ReviewAction.ImportAnyway => await _host.Review.ImportAnywayAsync(id).ConfigureAwait(false),
                    ReviewAction.Restore => await _host.Review.RestoreFromTrashAsync(id).ConfigureAwait(false),
                    _ => null,
                };
                var repaired = outcome?.Reason == ImportReviewActions.LibraryCopyRepaired;
                if (action == ReviewAction.Skip) repaired = await _host.Review.SkipAsync(id).ConfigureAwait(false);
                else if (action == ReviewAction.Discard) repaired = await _host.Review.DiscardAsync(id).ConfigureAwait(false);
                if (repaired) result.Repaired.Add(names[id]);
                if (outcome?.Reason == ImportReviewActions.MatchFileMissing) result.StoredInstead.Add(names[id]);
                if (outcome is { Kind: ImportOutcomeKind.Failed })
                {
                    var reason = outcome.Reason == ImportReviewActions.StagedFileMissing
                        ? Strings.ReviewStagedMissing
                        : ReasonText.For(nameof(ImportOutcomeKind.Failed), outcome.Reason);
                    result.Failed[id] = new Failure(reason, Format(Strings.ReviewToastFailed, names[id], reason));
                }
                else
                {
                    _ui.Dispatcher.Post(() =>
                    {
                        if (!_closed) Remove(id);
                    });
                }
            }
            catch (OperationCanceledException) when (inHand.IsCancellationRequested)
            {
                break;
            }
            catch (LibraryBusyException)
            {
                result.Busy = true;
                break;
            }
            catch (FilesRootUnavailableException)
            {
                result.Unavailable = true;
                break;
            }
            catch (HeldCopyKeptException e)
            {
                Trace.TraceWarning($"Review: {action} of item {id} kept the held copy: {e.Message}");
                result.Failed[id] = new Failure(Strings.ReviewLibraryCopyKept, Format(Strings.ReviewToastFailed, names[id], Strings.ReviewLibraryCopyKept));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Review: {action} of item {id} failed: {e}");
                var text = Format(action switch
                {
                    ReviewAction.Skip => Strings.ReviewSkipFailed,
                    ReviewAction.ImportAnyway => Strings.ReviewImportFailed,
                    ReviewAction.Restore => Strings.ReviewRestoreFailed,
                    _ => Strings.ReviewDiscardFailed,
                }, names[id]);
                // A row that is gone had its change committed: only putting the file in place can have failed.
                var gone = action is ReviewAction.Restore or ReviewAction.ImportAnyway ? Format(Strings.ReviewRestoreUnplaced, names[id]) : text;
                result.Failed[id] = new Failure(text, text, gone);
            }
        }

        return result;
    }

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    private async Task CompleteAsync(Task<Result> work, long[] ids, Dictionary<long, string> names, ReviewAction action, bool tellByToast)
    {
        var result = await work.ConfigureAwait(false);
        Task refresh = Task.CompletedTask;
        await PostAsync(() =>
        {
            _busy.ExceptWith(ids);
            if (_closed) return;
            refresh = RefreshAsync();
        }).ConfigureAwait(false);
        await refresh.ConfigureAwait(false);
        await PostAsync(() =>
        {
            if (_closed) return;
            UpdateActions();
            foreach (var (id, failure) in result.Failed)
            {
                // An item still there says why itself (and on a toast when the press was on one); a row that is gone
                // (stored, but not moved yet) is told in a toast.
                var item = Find(id);
                if (item is not null) item.Problem = failure.OnItem;
                if (item is null || tellByToast) _ui.Toasts.Show(new ToastMessage(item is null ? failure.Gone ?? failure.OnToast : failure.OnToast, []));
            }

            foreach (var name in result.Repaired) _ui.Toasts.Show(new ToastMessage(Format(Strings.ReviewLibraryCopyRepaired, name), []));
            foreach (var name in result.StoredInstead) _ui.Toasts.Show(new ToastMessage(Format(Strings.ReviewStoredInstead, name), []));
            if (result.Unavailable) _ui.Toasts.Show(new ToastMessage(Strings.ToastFilesUnavailable, []));
            if (result.Busy) _ui.Toasts.Show(new ToastMessage(Strings.ToastLibraryBusy, []));
            if (action is ReviewAction.ImportAnyway or ReviewAction.Restore) LibraryChanged?.Invoke();
        }).ConfigureAwait(false);
    }

    private void Peek()
    {
        if (!CanPeek || Selected().FirstOrDefault() is not { } item) return;
        _peek?.Close();
        _peek = Load(item);
        Track(_peek);
        PeekRequested?.Invoke(_peek);
    }

    // The newcomer and what it matches, their pictures made off the UI thread.
    private ReviewPeekViewModel Load(ReviewItemViewModel item)
    {
        var entry = item.Entry;
        var layout = _host.Session.Layout;
        Func<CancellationToken, Task<EncodedThumb?>> Staged(Curio.Data.Repositories.ReviewItem held)
        {
            // A quarantined copy stopped the app once: it is never decoded again.
            if (held.File.DecodeState != DecodeState.Ok) return static _ => Task.FromResult<EncodedThumb?>(null);
            var path = Path.Combine(layout.StagingDir, held.StagedName);
            var type = FileType.FromStored(held.File.Mime, held.File.Ext);
            var render = RenderStaged;
            return ct => render(path, type, ThumbSpec.LargeSide, ct);
        }

        var match = entry.Match;
        var thumb = MatchThumb;
        var (title, load) = match.Kind switch
        {
            ReviewMatchKind.File => (Strings.ReviewPeekMatch, (Func<CancellationToken, Task<EncodedThumb?>>?)(ct => thumb(match.FileId!.Value, ct))),
            ReviewMatchKind.TrashedFile => (Strings.ReviewPeekTrashed, ct => thumb(match.FileId!.Value, ct)),
            ReviewMatchKind.Held => (Strings.ReviewPeekHeld, Staged(match.Staged!)),
            ReviewMatchKind.Skipped => (Strings.ReviewPeekSkipped, null),
            ReviewMatchKind.Replaced => (Strings.ReviewPeekReplaced, null),
            ReviewMatchKind.None => (Strings.ReviewPeekNone, null),
            _ => (Strings.ReviewPeekDeleted, null),
        };
        return new ReviewPeekViewModel(_ui.Dispatcher, item.Name, title, match.Hash, Staged(entry.Item), load);
    }

    private enum ReviewAction { Skip, ImportAnyway, Restore, Discard }

    /// <summary>What to say of a failed item: beside it, on a toast, and on a toast once its row is gone.</summary>
    private sealed record Failure(string OnItem, string OnToast, string? Gone = null);

    private sealed class Result
    {
        public Dictionary<long, Failure> Failed { get; } = [];

        public List<string> Repaired { get; } = [];

        public List<string> StoredInstead { get; } = [];

        public bool Busy { get; set; }

        public bool Unavailable { get; set; }
    }
}
