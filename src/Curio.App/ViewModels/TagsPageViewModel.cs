using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls.Selection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Tags;
using Curio.Core.Text;
using Curio.Core.Undo;
using Curio.Data.Tags;

namespace Curio.App.ViewModels;

/// <summary>
/// The Tags page (spec §6.6): every tag, filtered and sorted, and the groups (<see cref="GroupList"/>). It reads only while
/// shown; the ids of the list are read at once and the rows as they come on screen. A change made elsewhere reads the list
/// again, keeping the selection and the place. UI thread only; the reads run on worker threads and are posted back.
/// </summary>
public sealed partial class TagsPageViewModel : ObservableObject
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(150);

    private readonly LibraryHost _host;
    private readonly IUiDispatcher _ui;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly CancellationTokenSource _closing = new();
    private readonly List<Task> _running = [];
    private readonly HashSet<long> _unread = [];
    private CancellationTokenSource? _load;      // of the list being read; null when none is
    private CancellationTokenSource? _typing;
    private int _version;                        // of the latest read of the list
    private bool _toTop;                         // the next list shown is of another filter or order
    private bool _again;                         // something changed while the list was read
    private bool _settingDirection;
    private bool _shown;
    private bool _closed;
    private bool _detailAsked;

    public TagsPageViewModel(LibraryHost host, UiContext ui, UndoHistory history, Func<IUndoStep, Task> undo, TagActions actions)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(actions);
        Actions = actions;
        Detail = new TagDetailViewModel(host, ui, actions);
        _host = host;
        _ui = ui.Dispatcher;
        _delay = ui.Delay;
        GroupList = new TagGroupsViewModel(host.Tags, ui, history, undo);
        // The view gives the model its source, on the UI thread (as with the grid's): the page may be built off it.
        Selection = new SelectionModel<TagRowViewModel> { SingleSelect = false };
        Rows.Made += ReadRow;
        Selection.SelectionChanged += (_, _) => FollowSelection();
        host.Tags.Changed += OnTagsChanged;
        host.Matches.Written += OnCountsWritten;
    }

    public TagRowList Rows { get; } = new();

    public SelectionModel<TagRowViewModel> Selection { get; }

    public TagGroupsViewModel GroupList { get; }

    public TagActions Actions { get; }

    /// <summary>The selected tag and its rules, under the list.</summary>
    public TagDetailViewModel Detail { get; }

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    /// <summary>The sort picker's index, in the order of <see cref="TagSort"/>.</summary>
    [ObservableProperty]
    public partial int SortIndex { get; set; }

    /// <summary>The direction picker's index: 0 descending, 1 ascending.</summary>
    [ObservableProperty]
    public partial int DirectionIndex { get; set; } = 1;

    public TagSort Sort => (TagSort)SortIndex;

    public bool Descending => DirectionIndex == 0;

    [ObservableProperty]
    public partial string CountText { get; private set; } = "";

    /// <summary>The number <see cref="CountText"/> says.</summary>
    public int Counted { get; private set; }

    /// <summary>True when the list was read and has nothing.</summary>
    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    /// <summary>Why, while <see cref="IsEmpty"/>.</summary>
    [ObservableProperty]
    public partial string EmptyText { get; private set; } = "";

    /// <summary>The list was read and there is nothing in it to show.</summary>
    [ObservableProperty]
    public partial bool HasNoRows { get; private set; }

    /// <summary>The list could not be read again: the old rows stay, and <see cref="EmptyText"/> says why.</summary>
    [ObservableProperty]
    public partial bool HasStaleRows { get; private set; }

    /// <summary>A double click or Enter on a tag.</summary>
    public event Action<TagRef>? SearchRequested;

    internal bool IsClosed => _closed;

    /// <summary>The reads that are running.</summary>
    internal Task Idle => Task.WhenAll(_running);

    public void Show()
    {
        if (_closed) return;
        _shown = true;
        Read(toTop: false);
    }

    public void Hide() => _shown = false;

    /// <summary>F5.</summary>
    public void Reload()
    {
        if (_shown) Read(toTop: false);
    }

    /// <summary>Searches for the tag in that row.</summary>
    public void Open(int index)
    {
        if (_closed || index < 0 || index >= Rows.Count) return;
        Track(OpenAsync(Rows.IdAt(index)));
    }

    // Concurrent executions, so that a button is not disabled, and loses the focus, while its window is open: TagActions
    // does one action at a time.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RenameAsync() => SelectedOne() is { } tag ? Actions.RenameAsync(tag) : Task.CompletedTask;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task AddSynonymAsync() => SelectedOne() is { } tag ? Actions.AddSynonymAsync(tag) : Task.CompletedTask;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task AddParentAsync() => SelectedOne() is { } tag ? Actions.AddParentAsync(tag) : Task.CompletedTask;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task DeleteAsync() => Actions.DeleteAsync(SelectedIds());

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ClearUnusedAsync() => Actions.ClearUnusedAsync();

    /// <summary>The selected tags, as of now.</summary>
    internal long[] SelectedIds() =>
        _closed ? [] : [.. Selection.SelectedIndexes.Where(i => i >= 0 && i < Rows.Count).Select(Rows.IdAt)];

    private long? SelectedOne() => SelectedIds() is [var one] ? one : null;

    // Posted, so that the list being replaced (cleared and selected again) is seen only as its result.
    private void FollowSelection()
    {
        if (_detailAsked || _closed) return;
        _detailAsked = true;
        _ui.Post(() =>
        {
            _detailAsked = false;
            if (!_closed) Detail.Show(SelectedIds());
        });
    }

    /// <summary>The library is closing: nothing more is read or shown.</summary>
    internal Task CloseAsync()
    {
        if (!_closed)
        {
            _closed = true;
            _host.Tags.Changed -= OnTagsChanged;
            _host.Matches.Written -= OnCountsWritten;
            _closing.Cancel();
        }

        return Task.WhenAll(Idle, GroupList.CloseAsync(), Actions.CloseAsync(), Detail.CloseAsync());
    }

    partial void OnFilterChanged(string value)
    {
        _typing?.Cancel();
        _typing?.Dispose();
        _typing = null;
        if (_closed) return;
        var typing = _typing = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        Track(ReadLaterAsync(typing.Token));
    }

    partial void OnSortIndexChanged(int oldValue, int newValue)
    {
        if (!Enum.IsDefined((TagSort)newValue))
        {
            SortIndex = oldValue;   // a picker reports -1 while it is rebuilt
            return;
        }

        if (!Enum.IsDefined((TagSort)oldValue)) return;
        // Names from the start; counts and dates from the largest.
        _settingDirection = true;
        DirectionIndex = Sort == TagSort.Name ? 1 : 0;
        _settingDirection = false;
        if (_shown) Read(toTop: true);
    }

    partial void OnDirectionIndexChanged(int oldValue, int newValue)
    {
        if (newValue is not (0 or 1))
        {
            DirectionIndex = oldValue;
            return;
        }

        if (!_settingDirection && oldValue is 0 or 1 && _shown) Read(toTop: true);
    }

    private async Task ReadLaterAsync(CancellationToken ct)
    {
        try
        {
            await _delay(Debounce, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _ui.Post(() =>
        {
            if (!ct.IsCancellationRequested && _shown) Read(toTop: true);
        });
    }

    // One read of the list at a time: a change during it reads once more afterwards, another filter or order replaces it.
    private void Read(bool toTop)
    {
        if (_closed) return;
        _toTop |= toTop;
        if (_load is not null && !toTop)
        {
            _again = true;
            return;
        }

        _load?.Cancel();
        _load?.Dispose();
        _again = false;
        _load = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        Track(ReadAsync(++_version, Filter, Sort, Descending, Rows.CachedIds(), _load.Token));
    }

    private async Task ReadAsync(int version, string filter, TagSort sort, bool descending, long[] cached, CancellationToken ct)
    {
        long[]? ids = null;
        IReadOnlyList<TagRow> rows = [];
        try
        {
            var db = _host.Session.Db;
            ids = await TagPageQueries.IdsAsync(db, filter, null, sort, descending, ct).ConfigureAwait(false);
            if (cached.Length > 0) rows = await TagPageQueries.RowsAsync(db, cached, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Reading the tags failed: {e.Message}");
            ids = null;
        }

        _ui.Post(() => Apply(version, filter, ids, rows));
    }

    private void Apply(int version, string filter, long[]? ids, IReadOnlyList<TagRow> rows)
    {
        if (_closed || version != _version) return;
        _load?.Dispose();
        _load = null;
        var toTop = _toTop;
        _toTop = false;
        if (ids is not null)
        {
            Fill(rows);
            if (toTop || !Rows.Holds(ids)) Replace(ids, keepPlace: !toTop);
            FollowSelection();   // its names and rules may have changed
        }

        Counted = Rows.Count;
        CountText = Rows.Count == 1
            ? Strings.TagsPageCountOne
            : string.Format(CultureInfo.CurrentCulture, Strings.TagsPageCount, Rows.Count);
        IsEmpty = ids is null || Rows.Count == 0;
        HasNoRows = IsEmpty && Rows.Count == 0;
        HasStaleRows = IsEmpty && Rows.Count > 0;
        EmptyText = ids is null ? Strings.TagsPageReadFailed
            : string.IsNullOrWhiteSpace(filter) ? Strings.TagsPageNoTags : Strings.TagsPageNoMatch;
        if (_again) Read(toTop: false);
    }

    private void Replace(long[] ids, bool keepPlace)
    {
        var selected = Selection.SelectedIndexes.Where(i => i >= 0 && i < Rows.Count).Select(Rows.IdAt).ToHashSet();
        Rows.Replace(ids, keepPlace, () =>
        {
            Selection.Clear();
            if (selected.Count == 0) return;
            using (Selection.BatchUpdate())
            {
                for (var i = 0; i < ids.Length; i++)
                {
                    if (selected.Contains(ids[i])) Selection.Select(i);
                }
            }
        });
    }

    // The rows made in one layout pass are read together.
    private void ReadRow(long id)
    {
        if (_closed) return;
        if (_unread.Add(id) && _unread.Count == 1) _ui.Post(ReadRows);
    }

    private void ReadRows()
    {
        if (_closed || _unread.Count == 0) return;
        long[] ids = [.. _unread];
        _unread.Clear();
        Track(ReadRowsAsync(ids));
    }

    private async Task ReadRowsAsync(long[] ids)
    {
        try
        {
            var rows = await TagPageQueries.RowsAsync(_host.Session.Db, ids, _closing.Token).ConfigureAwait(false);
            _ui.Post(() =>
            {
                if (!_closed) Fill(rows);
            });
        }
        catch (OperationCanceledException)
        {
            // the library is closing
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Reading tag rows failed: {e.Message}");
        }
    }

    private void Fill(IReadOnlyList<TagRow> rows)
    {
        var groups = _host.Tags.Groups.ToDictionary(g => g.Name);
        foreach (var row in rows)
        {
            if (Rows.Cached(row.Info.Id) is not { } item) continue;
            var info = row.Info;
            groups.TryGetValue(info.Ref.Group, out var group);
            var name = DisplayText.SanitizeName(info.Display);
            var groupText = DisplayText.SanitizeName(group?.Display ?? info.Ref.Group);
            var count = info.MatchCount ?? info.FileCount;   // also the files a rule brings to it
            var files = count == 1
                ? string.Format(CultureInfo.CurrentCulture, Strings.TagsFileCountOne, count)
                : string.Format(CultureInfo.CurrentCulture, Strings.TagsFileCount, count);
            var synonymOf = row.SynonymOf is null
                ? null
                : string.Format(CultureInfo.CurrentCulture, Strings.TagsPageSynonymOf, DisplayText.SanitizeName(row.SynonymOf));
            var accessible = string.Format(CultureInfo.CurrentCulture, Strings.TagsPageRowName, name, groupText, files);
            if (synonymOf is not null) accessible = string.Format(CultureInfo.CurrentCulture, Strings.TagsPageRowNameSynonym, accessible, synonymOf);
            item.Set(name, groupText, group?.Color, count.ToString("N0", CultureInfo.CurrentCulture),
                Some(row.Synonyms), Some(row.Parents), synonymOf, accessible);
        }

        static string Some(int count) => count == 0 ? "" : count.ToString("N0", CultureInfo.CurrentCulture);
    }

    private async Task OpenAsync(long id)
    {
        try
        {
            var rows = await TagPageQueries.RowsAsync(_host.Session.Db, [id], _closing.Token).ConfigureAwait(false);
            _ui.Post(() =>
            {
                if (!_closed && _shown && rows.Count == 1) SearchRequested?.Invoke(rows[0].Info.Ref);
            });
        }
        catch (OperationCanceledException)
        {
            // the library is closing
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Reading a tag failed: {e.Message}");
        }
    }

    // On a worker thread, and possibly just after closing began.
    private void OnTagsChanged(TagsChanged change) => _ui.Post(() =>
    {
        if (_closed || (change.Tags.Count == 0 && !change.Rules && !change.Groups)) return;   // ratings and archiving
        if (change.Groups) GroupList.Refresh();
        if (_shown) Read(toTop: false);
    });

    // The match counts are written after the change that made them. On the counter's thread.
    private void OnCountsWritten() => _ui.Post(() =>
    {
        if (!_closed && _shown) Read(toTop: false);   // a hidden page reads when it is shown
    });

    private void Track(Task task)
    {
        _running.RemoveAll(t => t.IsCompleted);
        _running.Add(task);
    }
}
