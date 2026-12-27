using System.Globalization;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Search;
using static Curio.App.Tests.SearchTestSupport;

namespace Curio.App.Tests;

/// <summary>"Delete permanently" and "Empty Trash" over a real library with stored files.</summary>
public sealed class TileDeleteTests : IAsyncDisposable
{
    private readonly HostFixture _fixture = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeToastService _toasts = new();
    private readonly UndoHistory _history = new();
    private readonly BlockingStore _store = new();
    private LibraryHost _host = null!;
    private GridViewModel _grid = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SearchRequest In(LibraryView view, string query = "") =>
        new(query.Length == 0 ? new AndNode([]) : SearchParser.Parse(query, DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc).Query!, view, SortOrder.Default);

    private async Task<GridViewModel> OpenAsync(int count, LibraryView view = LibraryView.Trash, string status = "trashed")
    {
        _host = await _fixture.OpenAsync(create: true, files: _store);
        await SeedAsync(_host, count, status);
        var ui = new UiContext(AvaloniaUiDispatcher.Instance, _dialogs, _toasts,
            new AppSettingsStore(Path.Combine(_fixture.Tmp.Path, "settings.json")));
        _grid = new GridViewModel(_host, ui, _host.Search, history: _history);
        _grid.Selection.Source = _grid.Items;   // the view does this in the app
        await Settled(_grid.RunAsync(In(view)));
        return _grid;
    }

    public async ValueTask DisposeAsync()
    {
        _store.BeforeDelete = null;
        if (_grid is not null) await _grid.CloseAsync();
        if (_host is not null) await _host.DisposeAsync();
        _fixture.Dispose();
        _store.Dispose();
    }

    private static async Task Settled(Task task)
    {
        await task;
        Dispatcher.UIThread.RunJobs();
    }

    private static Task UntilUiAsync(Func<bool> condition, string what) => UntilAsync(() =>
    {
        Dispatcher.UIThread.RunJobs();
        return condition();
    }, what);

    private static long[] Shown(GridViewModel grid) => [.. Enumerable.Range(0, grid.Items.Count).Select(grid.Items.IdAt)];

    private static void Select(GridViewModel grid, params long[] ids)
    {
        grid.Selection.Clear();
        for (var i = 0; i < grid.Items.Count; i++)
        {
            if (ids.Contains(grid.Items.IdAt(i))) grid.Selection.Select(i);
        }
    }

    /// <summary>The ids that still have a row.</summary>
    private long[] Rows(string where = "1")
    {
        using var c = _host.Session.Db.OpenReader();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT id FROM files WHERE {where} ORDER BY id";
        using var r = cmd.ExecuteReader();
        var ids = new List<long>();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return [.. ids];
    }

    private int StoredFiles() => Directory.Exists(_host.Session.Layout.TrashDir)
        ? Directory.GetFiles(_host.Session.Layout.TrashDir, "*.png", SearchOption.AllDirectories).Length
        : 0;

    private Task SqlAsync(string sql) => _host.Session.Db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd.ExecuteNonQuery();
    }, Ct);

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    private static string Size(long bytes) => InspectorViewModel.Size(bytes);

    private static string Deleted(int count) => count == 1
        ? Format(Strings.ToastDeletedOne, Size(1000))
        : Format(Strings.ToastDeletedMany, count, Size(1000L * count));

    [AvaloniaFact]
    public async Task Delete_asks_and_deletes_the_selection()
    {
        var grid = await OpenAsync(3);
        Select(grid, 1, 2);
        Assert.True(grid.Commands.DeleteForeverCommand.CanExecute(null));

        await Settled(grid.Commands.DeleteSelectedAsync());

        var asked = Assert.Single(_dialogs.Confirms);
        Assert.Equal((Strings.DeleteForeverTitle, Format(Strings.DeleteForeverMany, 2, Size(2000)), Strings.GridDeleteForever), asked);
        Assert.True(_dialogs.LastCancelByDefault);
        Assert.True(_dialogs.LastDanger);
        Assert.Equal([3L], Rows());
        Assert.Equal([3L], Shown(grid));
        Assert.Equal(1, StoredFiles());
        Assert.Equal(Deleted(2), Assert.Single(_toasts.Shown).Text);
    }

    [AvaloniaFact]
    public async Task One_file_is_asked_about_and_told_in_the_singular()
    {
        var grid = await OpenAsync(2);
        Select(grid, 1);

        await Settled(grid.Commands.DeleteSelectedAsync());

        Assert.Equal(Format(Strings.DeleteForeverOne, Size(1000)), _dialogs.Confirms[0].Message);
        Assert.Equal(Deleted(1), _toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task Cancel_deletes_nothing()
    {
        var grid = await OpenAsync(3);
        _dialogs.ConfirmAnswer = false;
        Select(grid, 1, 2);

        await Settled(grid.Commands.DeleteSelectedAsync());
        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Equal(2, _dialogs.Confirms.Count);
        Assert.Equal([1L, 2, 3], Rows());
        Assert.Equal(3, grid.Items.Count);
        Assert.Equal(3, StoredFiles());
        Assert.Empty(_toasts.Shown);
    }

    [AvaloniaFact]
    public async Task Outside_the_Trash_neither_command_runs()
    {
        var grid = await OpenAsync(2, LibraryView.Inbox, "inbox");
        Select(grid, 1);

        Assert.False(grid.Commands.DeleteForeverCommand.CanExecute(null));
        Assert.False(grid.Commands.EmptyTrashCommand.CanExecute(null));
        await Settled(grid.Commands.DeleteSelectedAsync());
        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Empty(_dialogs.Confirms);
        Assert.Equal([1L, 2], Rows());
    }

    [AvaloniaFact]
    public async Task Empty_deletes_everything_also_what_the_search_hides()
    {
        var grid = await OpenAsync(3);
        await SqlAsync("UPDATE files SET width = 5000 WHERE id = 2");
        await Settled(grid.RunAsync(In(LibraryView.Trash, "width:>1000")));
        Assert.Equal([2L], Shown(grid));

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Empty(Rows());
        Assert.Empty(grid.Items);
        Assert.Equal(0, StoredFiles());
        Assert.Equal(Deleted(3), _toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task Empty_says_that_the_search_hides_files()
    {
        var grid = await OpenAsync(3);
        _dialogs.ConfirmAnswer = false;
        await Settled(grid.RunAsync(In(LibraryView.Trash, "width:>1000")));
        Assert.True(grid.Commands.EmptyTrashCommand.CanExecute(null));   // empty on screen, not the Trash

        await Settled(grid.Commands.EmptyTrashAsync());

        var asked = Assert.Single(_dialogs.Confirms);
        Assert.Equal((Strings.EmptyTrashTitle, Format(Strings.DeleteForeverMany, 3, Size(3000)) + " " + Strings.EmptyTrashHidden,
            Strings.GridEmptyTrash), asked);
        Assert.True(_dialogs.LastCancelByDefault);
        Assert.True(_dialogs.LastDanger);
    }

    [AvaloniaTheory]
    [InlineData("")]             // no search
    [InlineData("width:>1")]     // one that shows them all
    public async Task Empty_does_not_say_so_when_nothing_is_hidden(string query)
    {
        var grid = await OpenAsync(3);
        _dialogs.ConfirmAnswer = false;
        await Settled(grid.RunAsync(In(LibraryView.Trash, query)));

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Equal(Format(Strings.DeleteForeverMany, 3, Size(3000)), Assert.Single(_dialogs.Confirms).Message);
    }

    [AvaloniaFact]
    public async Task Empty_is_off_in_an_empty_Trash()
    {
        var grid = await OpenAsync(1);
        Assert.True(grid.Commands.EmptyTrashCommand.CanExecute(null));

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.False(grid.Commands.EmptyTrashCommand.CanExecute(null));
        await Settled(grid.Commands.EmptyTrashAsync());
        Assert.Single(_dialogs.Confirms);
        Assert.Equal(Strings.EmptyTrash, _toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task Files_trashed_while_the_question_is_open_stay()
    {
        var grid = await OpenAsync(3);
        await SqlAsync("UPDATE files SET status = 'inbox' WHERE id = 3");
        _dialogs.Confirm = async () =>
        {
            await _host.Trash.TrashAsync(3);
            return true;
        };

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Equal([3L], Rows());
        Assert.Equal(Deleted(2), _toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task A_second_press_asks_nothing_more()
    {
        var grid = await OpenAsync(2);
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogs.Confirm = () => answer.Task;
        Select(grid, 1);

        var first = grid.Commands.DeleteSelectedAsync();
        var reading = grid.Commands.DeleteSelectedAsync();   // while it still reads
        await UntilUiAsync(() => _dialogs.Confirms.Count > 0, "the question");
        var asking = grid.Commands.EmptyTrashAsync();
        answer.SetResult(true);
        await Settled(Task.WhenAll(first, reading, asking));

        Assert.Single(_dialogs.Confirms);
        Assert.Equal([2L], Rows());

        Select(grid, 2);
        await Settled(grid.Commands.DeleteSelectedAsync());   // and the next one asks again
        Assert.Equal(2, _dialogs.Confirms.Count);
    }

    [AvaloniaFact]
    public async Task An_unplugged_folder_is_told()
    {
        var grid = await OpenAsync(2);
        var away = _fixture.FilesRoot + "-away";
        _dialogs.Confirm = () =>
        {
            Directory.Move(_fixture.FilesRoot, away);
            return Task.FromResult(true);
        };
        Select(grid, 1);

        await Settled(grid.Commands.DeleteSelectedAsync());

        Assert.Equal(Strings.ToastFilesUnavailable, Assert.Single(_toasts.Shown).Text);
        Assert.Equal([1L, 2], Rows());
        Assert.Equal(2, grid.Items.Count);

        await Settled(grid.Commands.EmptyTrashAsync());   // known by now: not even asked
        Assert.Single(_dialogs.Confirms);
        Assert.Equal(Strings.ToastFilesUnavailable, _toasts.Shown[^1].Text);
        Directory.Move(away, _fixture.FilesRoot);
    }

    [AvaloniaFact]
    public async Task A_folder_that_goes_after_the_first_batch_is_told_with_what_was_deleted()
    {
        var grid = await OpenAsync(2);
        grid.Commands.DeleteBatchSize = 1;
        var away = _fixture.FilesRoot + "-away";
        _store.BeforeDelete = _ =>
        {
            _store.BeforeDelete = null;
            Directory.Move(_fixture.FilesRoot, away);
        };

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Equal([2L], Rows());
        var text = _toasts.Shown[^1].Text;
        Assert.Equal(string.Join(' ', Format(Strings.ToastDeletedOne, Size(0)), Strings.ToastDeleteLeftOne,
            Format(Strings.ToastDeleteFailed, "The files folder is not available.")), text);
        Directory.Move(away, _fixture.FilesRoot);
    }

    [AvaloniaFact]
    public async Task A_pending_restore_is_told()
    {
        var grid = await OpenAsync(2);
        await SqlAsync("INSERT INTO settings(key, value) VALUES('restored_at', '1')");

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Equal(Strings.ToastDeleteRestorePending, Assert.Single(_toasts.Shown).Text);
        Assert.Equal([1L, 2], Rows());
    }

    [AvaloniaFact]
    public async Task A_busy_library_is_told()
    {
        var grid = await OpenAsync(2);

        using (await _host.Session.Maintenance.EnterExclusiveAsync(Ct))
        {
            await Settled(grid.Commands.EmptyTrashAsync());
        }

        Assert.Equal(Strings.ToastLibraryBusy, Assert.Single(_toasts.Shown).Text);
        Assert.Equal([1L, 2], Rows());
        Assert.Equal(2, grid.Items.Count);
    }

    [AvaloniaFact]
    public async Task Files_without_their_stored_copy_are_told_and_stay()
    {
        var grid = await OpenAsync(2);
        foreach (var file in Directory.GetFiles(_host.Session.Layout.TrashDir, "*.png", SearchOption.AllDirectories)) File.Delete(file);
        Select(grid, 1);

        await Settled(grid.Commands.DeleteSelectedAsync());
        Assert.Equal(Strings.ToastDeleteMissingOne, _toasts.Shown[^1].Text);
        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Equal(Format(Strings.ToastDeleteMissingMany, 2), _toasts.Shown[^1].Text);
        Assert.Equal([1L, 2], Rows());
        Assert.Equal(2, grid.Items.Count);
    }

    [AvaloniaFact]
    public async Task Closing_stops_between_batches()
    {
        var grid = await OpenAsync(3);
        grid.Commands.DeleteBatchSize = 1;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        _store.BeforeDelete = _ =>
        {
            entered.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(30));
        };

        var delete = grid.Commands.EmptyTrashAsync();
        await UntilUiAsync(() => entered.Task.IsCompleted, "the first batch");
        var close = grid.CloseAsync();
        Assert.False(close.IsCompleted);
        release.Set();
        await Settled(Task.WhenAll(delete, close));

        Assert.Equal([2L, 3], Rows());
        Assert.Equal(2, StoredFiles());
        Assert.Empty(_toasts.Shown);
    }

    [AvaloniaFact]
    public async Task Closing_while_the_question_is_open_deletes_nothing()
    {
        var grid = await OpenAsync(2);
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogs.Confirm = () => answer.Task;

        var delete = grid.Commands.EmptyTrashAsync();
        await UntilUiAsync(() => _dialogs.Confirms.Count > 0, "the question");
        await grid.CloseAsync();
        answer.SetResult(true);
        await Settled(delete);

        Assert.Equal([1L, 2], Rows());
    }

    [AvaloniaFact]
    public async Task An_error_in_the_second_batch_keeps_the_first()
    {
        var grid = await OpenAsync(3);
        grid.Commands.DeleteBatchSize = 1;
        await SqlAsync("CREATE TRIGGER refuse BEFORE DELETE ON files WHEN old.id = 2 BEGIN SELECT RAISE(ABORT, 'refused'); END");

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Equal([2L, 3], Rows());
        Assert.Equal([3L, 2], Shown(grid));
        Assert.Equal(Deleted(1) + " " + Format(Strings.ToastDeleteFailed, "SQLite Error 19: 'refused'."), _toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task An_error_after_the_commit_still_counts_the_files_as_deleted()
    {
        var grid = await OpenAsync(3);
        grid.Commands.DeleteBatchSize = 2;
        _store.BeforeDelete = _ => throw new InvalidOperationException("broken");

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Equal([3L], Rows());
        Assert.Equal([3L], Shown(grid));
        Assert.Equal(Format(Strings.ToastDeletedMany, 2, Size(0)) + " " + Format(Strings.ToastDeleteFailed, "broken"),
            _toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task A_file_in_use_is_told_and_not_counted_as_freed()
    {
        var grid = await OpenAsync(3);
        var locked = 0;
        _store.BeforeDelete = _ =>
        {
            if (++locked <= 2) throw new IOException("in use");
        };

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Empty(Rows());
        Assert.Equal(Format(Strings.ToastDeletedMany, 3, Size(1000)) + " " + Format(Strings.ToastDeleteLeftMany, 2), _toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task Deleted_files_leave_the_undo_of_their_del()
    {
        var grid = await OpenAsync(3, LibraryView.Inbox, "inbox");
        Select(grid, 1, 2, 3);
        await Settled(grid.Commands.TrashSelectedAsync());
        var offered = _toasts.Shown[^1];
        await Settled(grid.RunAsync(In(LibraryView.Trash)));
        Select(grid, 1);

        await Settled(grid.Commands.DeleteSelectedAsync());

        Assert.False(_toasts.IsPending(offered));
        Assert.Contains(_toasts.Shown, t => t.Text == Format(Strings.ToastTrashedMany, 2) && _toasts.IsPending(t));
        await Settled(grid.Commands.UndoAsync());
        Assert.Equal([2L, 3], Rows("status = 'inbox'"));
        Assert.Equal(Deleted(1), _toasts.Shown[^1].Text);   // nothing about missing files
        Assert.False(grid.Commands.CanUndo);
    }

    [AvaloniaFact]
    public async Task Deleting_all_of_a_del_takes_its_undo_away()
    {
        var grid = await OpenAsync(3, LibraryView.Inbox, "inbox");
        Select(grid, 1, 2, 3);
        await Settled(grid.Commands.TrashSelectedAsync());
        var offered = _toasts.Shown[^1];
        await Settled(grid.RunAsync(In(LibraryView.Trash)));

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.False(grid.Commands.CanUndo);
        Assert.False(grid.Commands.UndoCommand.CanExecute(null));
        Assert.False(_toasts.IsPending(offered));
    }

    [AvaloniaFact]
    public async Task An_undo_asked_before_the_delete_wins()
    {
        var grid = await OpenAsync(2, LibraryView.Inbox, "inbox");
        Select(grid, 1, 2);
        await Settled(grid.Commands.TrashSelectedAsync());
        await Settled(grid.RunAsync(In(LibraryView.Trash)));
        Select(grid, 1, 2);

        var undo = grid.Commands.UndoAsync();
        var delete = grid.Commands.DeleteSelectedAsync();
        await Settled(Task.WhenAll(undo, delete));

        Assert.Empty(_dialogs.Confirms);
        Assert.Equal([1L, 2], Rows("status = 'inbox'"));
        Assert.Contains(_toasts.Shown, t => t.Text == Strings.ToastDeleteNothing);
    }

    [AvaloniaFact]
    public async Task Files_restored_while_the_question_is_open_are_not_deleted()
    {
        var grid = await OpenAsync(2);
        _dialogs.Confirm = async () =>
        {
            await _host.Trash.RestoreAsync(1);
            await _host.Trash.RestoreAsync(2);
            return true;
        };

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Equal([1L, 2], Rows("status = 'inbox'"));
        Assert.Equal(Strings.ToastDeleteNothing, Assert.Single(_toasts.Shown).Text);
    }

    [AvaloniaFact]
    public async Task A_large_delete_says_how_far_it_is()
    {
        var grid = await OpenAsync(150);
        grid.Commands.DeleteBatchSize = 100;
        var told = new List<string?>();
        grid.Commands.ActivityChanged += () => told.Add(grid.Commands.ActivityText);

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Equal([Format(Strings.StatusDeleting, 0, 150), Format(Strings.StatusDeleting, 100, 150), null], told);
        Assert.Empty(Rows());
    }
}
