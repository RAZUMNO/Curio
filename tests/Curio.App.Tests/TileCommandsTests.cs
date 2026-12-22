using System.Globalization;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Search;
using Curio.Core.Undo;
using Microsoft.Data.Sqlite;
using static Curio.App.Tests.SearchTestSupport;

namespace Curio.App.Tests;

/// <summary>Del, Restore and Undo of the grid over a real library (rows without files are enough).</summary>
public sealed class TileCommandsTests : IAsyncDisposable
{
    private readonly HostFixture _fixture = new();
    private readonly FakeToastService _toasts = new();
    private readonly UndoHistory _history = new();
    private LibraryHost _host = null!;
    private GridViewModel _grid = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SearchRequest In(LibraryView view) => new(new AndNode([]), view, SortOrder.Default);

    private GatedSearch? _search;

    private async Task<GridViewModel> OpenAsync(int count, LibraryView view = LibraryView.Inbox, string status = "inbox")
    {
        _host = await _fixture.OpenAsync(create: true);
        await SeedAsync(_host, count, status);
        var ui = new UiContext(AvaloniaUiDispatcher.Instance, new FakeDialogService(), _toasts,
            new AppSettingsStore(Path.Combine(_fixture.Tmp.Path, "settings.json")));
        _search = new GatedSearch(_host.Search);
        _grid = new GridViewModel(_host, ui, _search, history: _history);
        _grid.Selection.Source = _grid.Items;   // the view does this in the app
        await Settled(_grid.RunAsync(In(view)));
        return _grid;
    }

    /// <summary>The library's search, which a test can keep from answering.</summary>
    private sealed class GatedSearch(ISearchEngine real) : ISearchEngine
    {
        public TaskCompletionSource? Gate { get; set; }

        public async IAsyncEnumerable<long[]> StreamIdsAsync(SearchRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            if (Gate is { } gate) await gate.Task.WaitAsync(ct);
            await foreach (var chunk in real.StreamIdsAsync(request, ct)) yield return chunk;
        }

        public Task<IReadOnlyList<DeletedHashNotice>> DeletedHashesAsync(SearchNode? query, CancellationToken ct) =>
            real.DeletedHashesAsync(query, ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_grid is not null) await _grid.CloseAsync();
        if (_host is not null) await _host.DisposeAsync();
        _fixture.Dispose();
    }

    /// <summary>Awaits the task and runs what it left posted to the UI.</summary>
    private static async Task Settled(Task task)
    {
        await task;
        Dispatcher.UIThread.RunJobs();
    }

    private static long[] Shown(GridViewModel grid) => [.. Enumerable.Range(0, grid.Items.Count).Select(grid.Items.IdAt)];

    private long[] WithStatus(string status)
    {
        using var c = _host.Session.Db.OpenReader();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id FROM files WHERE status = $s ORDER BY id";
        cmd.Parameters.AddWithValue("$s", status);
        using var r = cmd.ExecuteReader();
        var ids = new List<long>();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return [.. ids];
    }

    private static void Select(GridViewModel grid, params long[] ids)
    {
        grid.Selection.Clear();
        for (var i = 0; i < grid.Items.Count; i++)
        {
            if (ids.Contains(grid.Items.IdAt(i))) grid.Selection.Select(i);
        }
    }

    private static string Format(string format, int n) => string.Format(CultureInfo.CurrentCulture, format, n);

    /// <summary>Holds the database's writer until disposed, so that a trash in progress can be looked at.</summary>
    private async Task<IAsyncDisposable> HoldWriterAsync()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        var task = _host.Session.Db.Writer.RunAsync((_, _) =>
        {
            entered.SetResult();
            return release.Wait(TimeSpan.FromSeconds(30));
        }, Ct);
        await entered.Task;
        return new Held(release, task);
    }

    private sealed class Held(ManualResetEventSlim release, Task task) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            release.Set();
            await task;
        }
    }

    private Task SqlAsync(string sql) => _host.Session.Db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd.ExecuteNonQuery();
    }, Ct);

    [AvaloniaFact]
    public async Task Del_trashes_selection_and_moves_focus()
    {
        var grid = await OpenAsync(6);                  // shown: 6 5 4 3 2 1
        var focus = new List<int>();
        grid.FocusRequested += focus.Add;
        Select(grid, 5, 4);

        await Settled(grid.Commands.TrashSelectedAsync());

        Assert.Equal([4L, 5], WithStatus("trashed"));
        Assert.Equal([6L, 3, 2, 1], Shown(grid));
        Assert.Equal([1], focus);                       // the tile that followed
        Assert.Equal(0, grid.Selection.Count);          // nothing is selected for a second Del
        Assert.Equal(Format(Strings.StatusItemCount, 4), grid.CountText);
        var toast = Assert.Single(_toasts.Shown);
        Assert.Equal(Format(Strings.ToastTrashedMany, 2), toast.Text);
        Assert.Equal(Strings.ToastUndo, Assert.Single(toast.Actions).Label);
    }

    [AvaloniaFact]
    public async Task Focus_goes_to_the_previous_tile_at_the_end_and_nowhere_when_empty()
    {
        var grid = await OpenAsync(3);
        var focus = new List<int>();
        grid.FocusRequested += focus.Add;
        Select(grid, 1);
        await Settled(grid.Commands.TrashSelectedAsync());
        Assert.Equal([1], focus);
        Assert.Equal(Strings.ToastTrashedOne, _toasts.Shown[^1].Text);

        Select(grid, 2, 3);
        await Settled(grid.Commands.TrashSelectedAsync());

        Assert.Equal([1], focus);
        Assert.Empty(grid.Items);
        Assert.True(grid.FoundNothing);
    }

    [AvaloniaFact]
    public async Task Undo_restores_exactly_what_that_del_trashed()
    {
        var grid = await OpenAsync(5);
        Select(grid, 1);
        await Settled(grid.Commands.TrashSelectedAsync());
        var first = _toasts.Shown[^1];
        Select(grid, 2, 3);
        await Settled(grid.Commands.TrashSelectedAsync());
        var second = _toasts.Shown[^1];
        Assert.False(_toasts.IsPending(first));          // the newest Del's toast takes its place

        await Settled(second.Actions[0].Run());

        Assert.Equal([1L], WithStatus("trashed"));
        Assert.Equal([5L, 4, 3, 2], Shown(grid));
        Assert.False(_toasts.IsPending(second));
        await Settled(second.Actions[0].Run());                   // used up
        Assert.Equal([1L], WithStatus("trashed"));
        await Settled(grid.Commands.UndoAsync());                 // Ctrl+Z: the Del before it
        Assert.Empty(WithStatus("trashed"));
    }

    // Final review J-M3: the offer must not be lost because the files folder is away just then.
    [AvaloniaTheory]
    [InlineData(true)]    // the library already knows
    [InlineData(false)]   // the Undo is what finds out
    public async Task Undo_while_the_files_folder_is_gone_keeps_the_offer(bool known)
    {
        var grid = await OpenAsync(3);
        Select(grid, 2);
        await Settled(grid.Commands.TrashSelectedAsync());
        var toast = _toasts.Shown[^1];
        var away = _fixture.FilesRoot + "-away";
        Directory.Move(_fixture.FilesRoot, away);
        if (known) Assert.False(_host.Session.ProveFilesRoot());

        await Settled(toast.Actions[0].Run());

        Assert.Equal([2L], WithStatus("trashed"));
        Assert.Contains(_toasts.Shown, t => t.Text == Strings.ToastFilesUnavailable);
        Assert.True(grid.Commands.CanUndo);
        Assert.Equal(Strings.ToastUndo, Assert.Single(_toasts.Shown[^1].Actions).Label);
        Assert.NotSame(toast, _toasts.Shown[^1]);

        Directory.Move(away, _fixture.FilesRoot);
    }

    [AvaloniaFact]
    public async Task Ctrl_z_undoes_a_del_after_its_toast_is_gone()
    {
        var grid = await OpenAsync(3);
        Select(grid, 1);
        await Settled(grid.Commands.TrashSelectedAsync());
        _toasts.Withdraw(_toasts.Shown[^1]);             // closed by the user

        Assert.True(grid.Commands.CanUndo);
        Assert.True(grid.Commands.UndoCommand.CanExecute(null));
        await Settled(grid.Commands.UndoAsync());

        Assert.Empty(WithStatus("trashed"));
        Assert.Equal([3L, 2, 1], Shown(grid));
        Assert.False(grid.Commands.CanUndo);
        Assert.False(grid.Commands.UndoCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task A_del_toast_undoes_its_own_del_when_newer_steps_exist()
    {
        var grid = await OpenAsync(3);
        Select(grid, 1);
        await Settled(grid.Commands.TrashSelectedAsync());
        var toast = _toasts.Shown[^1];
        var newer = new FakeStep("tags");
        _history.Push(newer);

        await Settled(toast.Actions[0].Run());

        Assert.Empty(WithStatus("trashed"));
        Assert.Equal(0, newer.Runs);
        Assert.True(_history.Contains(newer));
    }

    [AvaloniaFact]
    public async Task Ctrl_z_takes_a_dels_toast_away()
    {
        var grid = await OpenAsync(3);
        Select(grid, 1);
        await Settled(grid.Commands.TrashSelectedAsync());
        var toast = _toasts.Shown[^1];

        await Settled(grid.Commands.UndoAsync());

        Assert.False(_toasts.IsPending(toast));
    }

    [AvaloniaFact]
    public async Task Ctrl_z_during_a_del_still_undoes_that_del()
    {
        var grid = await OpenAsync(3);
        var newer = new FakeStep("tags");
        Select(grid, 2);
        Task del, undo;
        await using (await HoldWriterAsync())
        {
            del = grid.Commands.TrashSelectedAsync();
            _history.Push(newer);
            undo = grid.Commands.UndoAsync();
        }

        await Settled(Task.WhenAll(del, undo));

        Assert.Empty(WithStatus("trashed"));
        Assert.Equal(0, newer.Runs);
        Assert.DoesNotContain(_toasts.Shown, t => t.Actions.Count > 0);
    }

    [AvaloniaFact]
    public async Task A_del_that_moves_nothing_does_not_offer_an_undone_del_again()
    {
        var grid = await OpenAsync(3);
        Select(grid, 1);
        await Settled(grid.Commands.TrashSelectedAsync());
        Select(grid, 2);
        Task first, press1, press2;
        using (await _host.Session.Maintenance.EnterExclusiveAsync(Ct))
        {
            first = grid.Commands.TrashSelectedAsync();      // refused: the library is busy
            press1 = grid.Commands.UndoAsync();              // that Del
            press2 = grid.Commands.UndoAsync();              // and the one before, busy too: it stays
            await Settled(Task.WhenAll(first, press1, press2));
        }

        Assert.True(_history.CanUndo);
        await Settled(grid.Commands.UndoAsync());
        Assert.Empty(WithStatus("trashed"));
        Assert.False(_history.CanUndo);
        Assert.False(_toasts.IsPending(_toasts.Shown.Last(t => t.Actions.Count > 0)));
    }

    [AvaloniaTheory]
    [InlineData(true)]    // the library already knows
    [InlineData(false)]   // the Undo is what finds out
    public async Task Missing_files_folder_keeps_the_trash_step(bool known)
    {
        var grid = await OpenAsync(3);
        Select(grid, 2);
        await Settled(grid.Commands.TrashSelectedAsync());
        _toasts.Withdraw(_toasts.Shown[^1]);
        var away = _fixture.FilesRoot + "-away";
        Directory.Move(_fixture.FilesRoot, away);
        if (known) Assert.False(_host.Session.ProveFilesRoot());

        await Settled(grid.Commands.UndoAsync());

        Assert.Equal([2L], WithStatus("trashed"));
        Assert.Single(_toasts.Shown, t => t.Text == Strings.ToastFilesUnavailable);
        Assert.True(_history.CanUndo);

        Directory.Move(away, _fixture.FilesRoot);
        Assert.True(await _host.Session.AttachFilesRootAsync(() => Task.CompletedTask));   // "Check again"
        await Settled(grid.Commands.UndoAsync());
        Assert.Empty(WithStatus("trashed"));
        Assert.False(_history.CanUndo);
    }

    [AvaloniaFact]
    public async Task A_trash_undo_that_fails_keeps_what_is_still_in_the_trash()
    {
        var grid = await OpenAsync(3);
        Select(grid, 1, 2);
        await Settled(grid.Commands.TrashSelectedAsync());
        await SqlAsync("CREATE TRIGGER refuse BEFORE UPDATE ON files WHEN old.id = 2 BEGIN SELECT RAISE(ABORT, 'refused'); END");

        await Settled(grid.Commands.UndoAsync());

        Assert.Equal([2L], WithStatus("trashed"));
        Assert.Equal("1 file could not be restored: SQLite Error 19: 'refused'.", _toasts.Shown[^1].Text);
        Assert.True(_history.CanUndo);
        await SqlAsync("DROP TRIGGER refuse");
        await Settled(grid.Commands.UndoAsync());
        Assert.Empty(WithStatus("trashed"));
        Assert.False(_history.CanUndo);
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_trash_undo_says_which_files_no_longer_exist(int purged)
    {
        var grid = await OpenAsync(4);
        Select(grid, 1, 2, 3);
        await Settled(grid.Commands.TrashSelectedAsync());
        await SqlAsync($"DELETE FROM files WHERE id <= {purged}");

        await Settled(grid.Commands.UndoAsync());

        Assert.Empty(WithStatus("trashed"));
        Assert.Equal(purged == 1 ? "1 file no longer exists." : "2 files no longer exist.", _toasts.Shown[^1].Text);
        Assert.DoesNotContain(_toasts.Shown, t => t.Text == Strings.ToastNotRestoredOne);
        Assert.False(_history.CanUndo);
    }

    [AvaloniaFact]
    public async Task A_trash_undo_that_fails_for_several_files_shows_the_first_reason()
    {
        var grid = await OpenAsync(3);
        Select(grid, 1, 2);
        await Settled(grid.Commands.TrashSelectedAsync());
        await SqlAsync("CREATE TRIGGER refuse BEFORE UPDATE ON files BEGIN SELECT RAISE(ABORT, 'refused ' || old.id); END");

        await Settled(grid.Commands.UndoAsync());

        Assert.Equal("2 files could not be restored. The first reason: SQLite Error 19: 'refused 2'.", _toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task A_trash_undo_that_fails_still_says_which_files_no_longer_exist()
    {
        var grid = await OpenAsync(4);
        Select(grid, 1, 2, 3);
        await Settled(grid.Commands.TrashSelectedAsync());
        await SqlAsync("DELETE FROM files WHERE id = 1");
        await SqlAsync("CREATE TRIGGER refuse BEFORE UPDATE ON files WHEN old.id = 2 BEGIN SELECT RAISE(ABORT, 'refused'); END");

        await Settled(grid.Commands.UndoAsync());

        Assert.Single(_toasts.Shown, t => t.Text == "1 file no longer exists.");
        await SqlAsync("DROP TRIGGER refuse");
        await Settled(grid.Commands.UndoAsync());
        Assert.Empty(WithStatus("trashed"));
        Assert.Single(_toasts.Shown, t => t.Text == "1 file no longer exists.");   // said once
    }

    [AvaloniaFact]
    public async Task A_stopped_trash_undo_is_offered_only_once_its_step_is_back()
    {
        var grid = await OpenAsync(3);
        Select(grid, 1, 2);
        await Settled(grid.Commands.TrashSelectedAsync());
        var offered = _toasts.Shown[^1];
        IDisposable? busy = null;
        var files = 0;
        grid.Commands.Moving = _ =>
        {
            // The library gets busy as the second file's turn comes.
            if (++files == 2) busy = _host.Session.Maintenance.EnterExclusiveAsync(Ct).GetAwaiter().GetResult();
        };
        var read = _search!.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var undo = grid.Commands.UndoAsync();
        await UntilAsync(() => { Dispatcher.UIThread.RunJobs(); return _toasts.Shown[^1] is { Actions.Count: > 0 } last && last != offered; },
            "the new offer");
        Assert.Single(WithStatus("trashed"));
        busy!.Dispose();
        grid.Commands.Moving = null;
        var click = _toasts.Shown[^1].Actions[0].Run();
        await UntilAsync(() => { Dispatcher.UIThread.RunJobs(); return WithStatus("trashed").Length == 0; }, "the click's restore");

        read.SetResult();
        await Settled(Task.WhenAll(undo, click));
        Assert.False(_history.CanUndo);
        Assert.Equal([3L, 2, 1], Shown(grid));
    }

    [AvaloniaFact]
    public async Task A_dels_toast_goes_when_its_step_is_dropped_from_the_history()
    {
        var grid = await OpenAsync(3);
        Select(grid, 1);
        await Settled(grid.Commands.TrashSelectedAsync());
        var toast = _toasts.Shown[^1];
        for (var i = 0; i < 99; i++) _history.Push(new FakeStep("tags"));
        Assert.True(_toasts.IsPending(toast));

        _history.Push(new FakeStep("tags"));

        Assert.False(_toasts.IsPending(toast));
    }

    [AvaloniaFact]
    public async Task A_dels_toast_stays_while_its_step_only_waits_to_run()
    {
        var grid = await OpenAsync(3);
        Select(grid, 1);
        await Settled(grid.Commands.TrashSelectedAsync());
        var toast = _toasts.Shown[^1];
        var slow = new FakeStep("tags") { Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        _history.Push(slow);

        var first = grid.Commands.UndoAsync();
        var second = grid.Commands.UndoAsync();
        Assert.True(_toasts.IsPending(toast));

        slow.Hold.SetResult();
        await Settled(Task.WhenAll(first, second));
        Assert.False(_toasts.IsPending(toast));
        Assert.Empty(WithStatus("trashed"));
    }

    [AvaloniaTheory]
    [InlineData(1, "This file is already back.")]
    [InlineData(2, "These files are already back.")]
    public async Task Undoing_a_del_whose_files_are_back_already_says_so(int count, string expected)
    {
        var grid = await OpenAsync(3);
        long[] ids = [.. new long[] { 1, 2 }.Take(count)];
        Select(grid, ids);
        await Settled(grid.Commands.TrashSelectedAsync());
        foreach (var id in ids) await _host.Trash.RestoreAsync(id);

        await Settled(grid.Commands.UndoAsync());

        Assert.Equal(expected, _toasts.Shown[^1].Text);
        Assert.False(_history.CanUndo);
    }

    [AvaloniaFact]
    public async Task A_blocked_undo_keeps_the_step_and_says_what_to_do()
    {
        var grid = await OpenAsync(1);
        var older = new FakeStep("older");
        var blocked = new FakeStep("blocked") { Result = new UndoResult(0, 0, Blocked: true) };
        _history.Push(older);
        _history.Push(blocked);
        var newer = new FakeStep("newer");
        _history.Push(newer);

        await Settled(grid.Commands.UndoAsync(blocked));

        Assert.Equal("This can't be undone yet. Undo the newer change to these tags first.", Assert.Single(_toasts.Shown).Text);
        Assert.True(_history.Contains(blocked));
        await Settled(grid.Commands.UndoAsync());       // back at its place: the newer one is still first
        Assert.Equal(1, newer.Runs);
        await Settled(grid.Commands.UndoAsync());
        Assert.Equal(2, blocked.Runs);
        Assert.Equal(0, older.Runs);
    }

    [AvaloniaFact]
    public async Task A_blocked_undo_that_nothing_newer_can_unblock_is_given_up()
    {
        var grid = await OpenAsync(1);
        var blocked = new FakeStep("blocked") { Result = new UndoResult(0, 0, Blocked: true) };
        _history.Push(blocked);

        await Settled(grid.Commands.UndoAsync());

        Assert.Equal("This can no longer be undone.", Assert.Single(_toasts.Shown).Text);
        Assert.False(_history.CanUndo);
    }

    public static TheoryData<string, int, bool, string?> UndoAnswers => new()
    {
        { UndoKinds.TagsAdded, 2, false, "2 files no longer exist." },
        { UndoKinds.Rating, 1, false, "1 file no longer exists." },
        { UndoKinds.TagMerged, 1, false, "1 tag, file or rule could not be put back, because it no longer exists or fits." },
        { UndoKinds.TagDeleted, 3, false, "3 tags, files or rules could not be put back, because they no longer exist or fit." },
        { UndoKinds.TagRenamed, 0, true, "This can't be undone: another tag has that name now." },
        { UndoKinds.TagsAdded, 0, false, null },
    };

    [AvaloniaTheory]
    [MemberData(nameof(UndoAnswers))]
    public async Task An_undo_says_what_could_not_be_put_back(string kind, int gone, bool nameTaken, string? expected)
    {
        var grid = await OpenAsync(1);
        _history.Push(new FakeStep("step") { Kind = kind, Result = new UndoResult(1, gone, nameTaken) });

        await Settled(grid.Commands.UndoAsync());

        Assert.Equal(expected is null ? [] : [expected], _toasts.Shown.Select(t => t.Text));
    }

    [AvaloniaFact]
    public async Task A_database_error_keeps_the_step_and_shows_the_reason()
    {
        var grid = await OpenAsync(1);
        var step = new FakeStep("step") { Fail = new SqliteException("SQLite Error 13: 'database or disk is full'.", 13) };
        _history.Push(step);

        await Settled(grid.Commands.UndoAsync());

        Assert.Equal("This could not be undone: SQLite Error 13: 'database or disk is full'.", Assert.Single(_toasts.Shown).Text);
        Assert.True(_history.Contains(step));
    }

    [AvaloniaTheory]
    [InlineData(UndoKinds.Archived, 3)]
    [InlineData(UndoKinds.TagsAdded, 1)]
    public async Task Undoing_an_archive_reads_the_grid_again_and_a_tag_edit_does_not(string kind, int shown)
    {
        var grid = await OpenAsync(1);
        await SeedAsync(_host, 2, "inbox");
        _history.Push(new FakeStep("step") { Kind = kind });

        await Settled(grid.Commands.UndoAsync());

        if (shown == 1) await Task.Delay(100, Ct);
        await UntilAsync(() => { Dispatcher.UIThread.RunJobs(); return grid.Items.Count == shown; }, "the grid");
    }

    [AvaloniaFact]
    public async Task Busy_library_shows_toast()
    {
        var grid = await OpenAsync(3);
        Select(grid, 1, 2);

        using (await _host.Session.Maintenance.EnterExclusiveAsync(Ct))
        {
            await Settled(grid.Commands.TrashSelectedAsync());
        }

        Assert.Empty(WithStatus("trashed"));
        Assert.Equal([3L, 2, 1], Shown(grid));
        Assert.Equal(2, grid.Selection.Count);
        var toast = Assert.Single(_toasts.Shown);
        Assert.Equal(Strings.ToastLibraryBusy, toast.Text);
        Assert.Empty(toast.Actions);
    }

    [AvaloniaFact]
    public async Task Failed_files_stay_and_the_count_is_honest()
    {
        var grid = await OpenAsync(4);
        await _host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "CREATE TRIGGER refuse BEFORE UPDATE ON files WHEN old.id = 2 BEGIN SELECT RAISE(ABORT, 'refused'); END";
            return cmd.ExecuteNonQuery();
        }, Ct);
        Select(grid, 1, 2, 3);

        await Settled(grid.Commands.TrashSelectedAsync());

        Assert.Equal([1L, 3], WithStatus("trashed"));
        Assert.Equal([4L, 2], Shown(grid));
        Assert.Equal(1, grid.Selection.Count);
        Assert.Equal([Format(Strings.ToastTrashedMany, 2), Strings.ToastTrashFailedOne], _toasts.Shown.Select(t => t.Text));
    }

    [AvaloniaFact]
    public async Task A_new_search_during_del_changes_nothing_about_what_is_trashed()
    {
        var grid = await OpenAsync(5);
        Select(grid, 1, 2);
        Task trash, search;
        await using (await HoldWriterAsync())
        {
            trash = grid.Commands.TrashSelectedAsync();
            search = grid.RunAsync(In(LibraryView.All));
            await Settled(search);                                // read before the trash committed
            Select(grid, 4);
        }

        await Settled(trash);

        Assert.Equal([1L, 2], WithStatus("trashed"));
        Assert.Equal([5L, 4, 3], Shown(grid));
        Assert.Equal([4L], grid.SelectedIds());          // the user's selection in the new list stays
    }

    [AvaloniaFact]
    public async Task A_second_del_acts_only_on_what_was_selected_when_it_was_pressed()
    {
        var grid = await OpenAsync(5);
        var focus = new List<int>();
        grid.FocusRequested += focus.Add;
        Select(grid, 5);
        Task first, second, third;
        await using (await HoldWriterAsync())
        {
            first = grid.Commands.TrashSelectedAsync();
            second = grid.Commands.TrashSelectedAsync();    // the same selection: nothing more
            Select(grid, 3);
            third = grid.Commands.TrashSelectedAsync();     // seen selected: its own turn
        }

        await Settled(Task.WhenAll(first, second, third));

        Assert.Equal([3L, 5], WithStatus("trashed"));
        Assert.Equal([4L, 2, 1], Shown(grid));
        Assert.Single(_toasts.Shown);                                    // only the newest Del is offered
    }

    [AvaloniaFact]
    public async Task Undo_during_a_second_del_undoes_that_del_not_the_first()
    {
        var grid = await OpenAsync(3);
        Select(grid, 1);
        await Settled(grid.Commands.TrashSelectedAsync());
        var firstOffer = _toasts.Shown[^1];
        Select(grid, 2);
        Task second, undo;
        await using (await HoldWriterAsync())
        {
            second = grid.Commands.TrashSelectedAsync();
            Assert.False(_toasts.IsPending(firstOffer));            // not on offer while a newer Del runs
            Assert.True(grid.Commands.UndoCommand.CanExecute(null));
            undo = grid.Commands.UndoAsync();
        }

        await Settled(Task.WhenAll(second, undo));

        Assert.Equal([1L], WithStatus("trashed"));
        Assert.Equal([3L, 2], Shown(grid));
        await Settled(grid.Commands.UndoAsync());                    // the first Del is still in the history
        Assert.Empty(WithStatus("trashed"));
        Assert.False(grid.Commands.CanUndo);
    }

    [AvaloniaFact]
    public async Task A_del_that_moves_nothing_puts_the_earlier_undo_back()
    {
        var grid = await OpenAsync(3);
        Select(grid, 1);
        await Settled(grid.Commands.TrashSelectedAsync());
        Select(grid, 2);

        using (await _host.Session.Maintenance.EnterExclusiveAsync(Ct))
        {
            await Settled(grid.Commands.TrashSelectedAsync());      // refused: the library is busy
        }

        Assert.True(grid.Commands.CanUndo);
        Assert.Equal(Format(Strings.ToastTrashedOne, 1), _toasts.Shown.Last(t => t.Actions.Count > 0).Text);
        await Settled(grid.Commands.UndoAsync());
        Assert.Empty(WithStatus("trashed"));
    }

    [AvaloniaFact]
    public async Task Only_the_newest_of_two_queued_dels_is_offered()
    {
        var grid = await OpenAsync(4);
        Task first, second;
        await using (await HoldWriterAsync())
        {
            Select(grid, 1);
            first = grid.Commands.TrashSelectedAsync();
            Select(grid, 2);
            second = grid.Commands.TrashSelectedAsync();
        }

        await Settled(Task.WhenAll(first, second));
        await Settled(grid.Commands.UndoAsync());

        Assert.Equal([1L], WithStatus("trashed"));
    }

    [AvaloniaFact]
    public async Task Close_waits_for_the_trash_work_and_withdraws_the_undo()
    {
        var grid = await OpenAsync(3);
        Select(grid, 1);
        await Settled(grid.Commands.TrashSelectedAsync());
        var toast = _toasts.Shown[^1];
        Select(grid, 2, 3);
        Task trash, closing;
        await using (await HoldWriterAsync())
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            grid.Commands.Moving = _ => started.TrySetResult();
            trash = grid.Commands.TrashSelectedAsync();
            await started.Task;
            closing = grid.CloseAsync();
            await Task.Delay(50, Ct);
            Assert.False(closing.IsCompleted);
        }

        await Settled(closing);
        await Settled(trash);

        Assert.False(_toasts.IsPending(toast));
        await Settled(toast.Actions[0].Run());                    // does nothing after the library closed
        await Settled(grid.Commands.TrashSelectedAsync());
        Assert.Equal(2, WithStatus("trashed").Length);   // 1 before, then the file in hand: no further one was started
    }

    [AvaloniaFact]
    public async Task Trash_view_restore()
    {
        var grid = await OpenAsync(4, LibraryView.Trash, "inbox");
        await _host.Trash.TrashAsync(1);
        await _host.Trash.TrashAsync(2);
        await _host.Trash.TrashAsync(3);
        await Settled(grid.RunAsync(In(LibraryView.Trash)));
        Assert.True(grid.IsTrashView);
        Select(grid, 1, 3);

        await Settled(grid.Commands.RestoreSelectedAsync());

        Assert.Equal([2L], WithStatus("trashed"));
        Assert.Equal([2L], Shown(grid));
        Assert.Empty(_toasts.Shown);
    }

    [AvaloniaFact]
    public async Task Del_in_trash_view_does_nothing()
    {
        var grid = await OpenAsync(2, LibraryView.Trash, "trashed");
        Select(grid, 1, 2);

        await Settled(grid.Commands.TrashSelectedAsync());

        Assert.Equal([2L, 1], Shown(grid));
        Assert.False(grid.Commands.TrashCommand.CanExecute(null));
        Assert.True(grid.Commands.RestoreCommand.CanExecute(null));
        Assert.Empty(_toasts.Shown);
    }

    [AvaloniaFact]
    public async Task Restore_does_nothing_outside_the_trash()
    {
        var grid = await OpenAsync(2);
        Select(grid, 1);

        await Settled(grid.Commands.RestoreSelectedAsync());

        Assert.False(grid.Commands.RestoreCommand.CanExecute(null));
        Assert.True(grid.Commands.TrashCommand.CanExecute(null));
        Assert.Equal([2L, 1], Shown(grid));
        grid.Selection.Clear();
        Assert.False(grid.Commands.TrashCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task Removing_over_a_thousand_keeps_the_rest_of_the_selection()
    {
        var grid = await OpenAsync(1_500);
        grid.Selection.SelectRange(0, 1_099);
        Task trash;
        await using (await HoldWriterAsync())
        {
            trash = grid.Commands.TrashSelectedAsync();
            grid.Selection.Select(1_200);
        }

        await Settled(trash);

        Assert.Equal(400, grid.Items.Count);
        Assert.Equal([300L], grid.SelectedIds());
        Assert.Equal(1_100, WithStatus("trashed").Length);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_large_move_says_how_far_it_is(bool toTrash)
    {
        var grid = await OpenAsync(150, toTrash ? LibraryView.Inbox : LibraryView.Trash, toTrash ? "inbox" : "trashed");
        using var release = new ManualResetEventSlim();
        var moved = 0;
        grid.Commands.Moving = _ =>
        {
            if (Interlocked.Increment(ref moved) == 41) release.Wait(TimeSpan.FromSeconds(30));
        };
        grid.Selection.SelectRange(0, 149);

        var move = toTrash ? grid.Commands.TrashSelectedAsync() : grid.Commands.RestoreSelectedAsync();
        var expected = Format2(toTrash ? Strings.StatusTrashing : Strings.StatusRestoring, 40, 150);
        await UntilAsync(() => { Dispatcher.UIThread.RunJobs(); return grid.Commands.ActivityText == expected; }, "the progress");
        release.Set();
        await Settled(move);

        Assert.Null(grid.Commands.ActivityText);
    }

    [AvaloniaFact]
    public async Task A_small_move_says_nothing_about_its_progress()
    {
        var grid = await OpenAsync(5);
        var said = new List<string?>();
        grid.Commands.ActivityChanged += () => said.Add(grid.Commands.ActivityText);
        grid.Selection.SelectRange(0, 4);

        await Settled(grid.Commands.TrashSelectedAsync());

        Assert.All(said, Assert.Null);
    }

    private static string Format2(string format, int a, int b) => string.Format(CultureInfo.CurrentCulture, format, a, b);
}
