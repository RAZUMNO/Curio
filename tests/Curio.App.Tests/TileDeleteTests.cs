using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Search;
using Curio.Data.Repositories;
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

    // The view, the keys and the menu: on the library page in a window.
    private static async Task ShowTrashAsync(FolderFixture f, int files)
    {
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "trash");
        await f.UntilAsync(() => f.Page.Grid!.IsTrashView);
        await f.ShowsAsync(files);
    }

    private static void SelectFirst(FolderFixture f)
    {
        f.Window.UpdateLayout();
        f.Named<ListBox>("Tiles").ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
        f.Page.Grid!.Selection.Select(0);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Del_key_deletes_for_good_in_the_Trash_and_trashes_elsewhere()
    {
        await using var f = await FolderFixture.OpenAsync(2);
        await f.ShowsAsync(2);
        f.Dialogs.ConfirmAnswer = false;

        SelectFirst(f);
        f.Press(Key.Delete, PhysicalKey.Delete);
        await f.ShowsAsync(1);
        Assert.Empty(f.Dialogs.Confirms);

        await ShowTrashAsync(f, 1);
        SelectFirst(f);
        f.Press(Key.Delete, PhysicalKey.Delete, RawInputModifiers.Control);   // only the key by itself
        await f.Page.Grid!.Commands.Reading;   // had it started a delete, the question follows the read
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(f.Dialogs.Confirms);

        f.Dialogs.ConfirmAnswer = true;
        f.Press(Key.Delete, PhysicalKey.Delete);
        await f.UntilAsync(() => f.Dialogs.Confirms.Count > 0, "the question");
        Assert.Equal(Strings.DeleteForeverTitle, Assert.Single(f.Dialogs.Confirms).Title);
        await f.ShowsAsync(0);
        using var c = f.Host.Session.Db.OpenReader();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM files";
        Assert.Equal(1L, cmd.ExecuteScalar());
    }

    [AvaloniaFact]
    public async Task The_menu_offers_it_only_in_the_Trash()
    {
        await using var f = await FolderFixture.OpenAsync(2);
        await f.ShowsAsync(2);
        var list = f.Named<ListBox>("Tiles");
        var menu = list.ContextMenu!;
        var items = menu.Items.OfType<MenuItem>().ToList();
        var item = items.Single(i => i.Name == "DeleteForeverMenuItem");

        menu.Open(list);
        Dispatcher.UIThread.RunJobs();
        Assert.False(item.IsVisible);
        menu.Close();

        await f.Host.Trash.TrashAsync(f.Files[0]);
        await ShowTrashAsync(f, 1);
        SelectFirst(f);
        menu.Open(list);
        Dispatcher.UIThread.RunJobs();
        Assert.True(item.IsVisible && item.IsEffectivelyEnabled);
        Assert.Equal(Strings.GridDeleteForever, item.Header);
        Assert.Equal(new KeyGesture(Key.Delete), item.InputGesture);
        Assert.Equal(items.FindIndex(i => i.Name == "RestoreMenuItem") + 1, items.IndexOf(item));
        Assert.Same(f.Page.Grid!.Commands.DeleteForeverCommand, item.Command);
        menu.Close();
    }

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

        Assert.Empty(_dialogs.Confirms);
        Assert.Equal(Strings.ToastDeleteRestorePending, Assert.Single(_toasts.Shown).Text);
        Assert.Equal([1L, 2], Rows());
    }

    [AvaloniaFact]
    public async Task A_restore_that_comes_while_the_question_is_open_is_told()
    {
        var grid = await OpenAsync(2);
        _dialogs.Confirm = async () =>
        {
            await SqlAsync("INSERT INTO settings(key, value) VALUES('restored_at', '1')");
            return true;
        };

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Equal(Strings.ToastDeleteRestorePending, Assert.Single(_toasts.Shown).Text);
        Assert.Equal([1L, 2], Rows());
    }

    /// <summary>
    /// The trashed files <paramref name="ids"/> as a trash whose move failed leaves them: in the store, and held there.
    /// </summary>
    private void HeldInStore(params long[] ids)
    {
        var layout = _host.Session.Layout;
        HashSet<string> held = [];
        using var c = _host.Session.Db.OpenReader();
        foreach (var id in ids)
        {
            var row = FilesRepository.GetById(c, null, id)!;
            var stored = layout.StoredPath(row.Sha256, row.Ext);
            Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
            File.Move(layout.TrashPath(row.Sha256, row.Ext), stored);
            held.Add(stored);
        }

        _store.BeforeMove = from =>
        {
            if (held.Contains(from)) throw new IOException("in use");
        };
    }

    [AvaloniaFact]
    public async Task A_file_that_cannot_leave_the_store_keeps_its_tile_and_its_undo()
    {
        var grid = await OpenAsync(3, LibraryView.Inbox, "inbox");
        Select(grid, 1, 2, 3);
        await Settled(grid.Commands.TrashSelectedAsync());
        await Settled(grid.RunAsync(In(LibraryView.Trash)));
        HeldInStore(1);

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Equal([1L], Rows());
        Assert.Equal([1L], Shown(grid));
        Assert.Equal(Deleted(2) + " " + Strings.ToastDeleteInUseOne, _toasts.Shown[^1].Text);
        Assert.True(grid.Commands.CanUndo);
        await Settled(grid.Commands.UndoAsync());
        Assert.Equal([1L], Rows("status = 'inbox'"));
    }

    [AvaloniaFact]
    public async Task Files_in_use_count_as_answered_for_when_an_error_follows()
    {
        var grid = await OpenAsync(3);
        grid.Commands.DeleteBatchSize = 1;
        HeldInStore(1, 2);
        _store.BeforeDelete = _ => throw new InvalidOperationException("broken");

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Equal([1L, 2], Rows());
        Assert.Equal(string.Join(' ', Format(Strings.ToastDeletedOne, Size(0)), Strings.ToastDeleteLeftOne,
            Format(Strings.ToastDeleteInUseMany, 2)), Assert.Single(_toasts.Shown).Text);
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
        Assert.Equal(string.Join(' ', Format(Strings.ToastDeletedMany, 2, Size(0)), Format(Strings.ToastDeleteLeftMany, 2),
            Format(Strings.ToastDeleteFailed, "broken")), _toasts.Shown[^1].Text);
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
        Assert.DoesNotContain(_toasts.Shown, t => t.Text == Strings.ToastDeleteNothing);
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

    /// <summary>Holds the worker at the first call until <see cref="Hold.Release"/>.</summary>
    private sealed class Hold : IDisposable
    {
        private readonly ManualResetEventSlim _go = new();
        private int _calls;

        public bool Entered => Volatile.Read(ref _calls) > 0;

        public void Wait()
        {
            if (Interlocked.Increment(ref _calls) == 1) _go.Wait(TimeSpan.FromSeconds(30));
        }

        public void Release() => _go.Set();

        public void Dispose() => _go.Dispose();
    }

    [AvaloniaFact]
    public async Task Empty_says_that_the_search_hides_files_while_shown_ones_are_on_their_way()
    {
        var grid = await OpenAsync(4);
        _dialogs.ConfirmAnswer = false;
        await SqlAsync("UPDATE files SET width = 5000 WHERE id IN (1, 2)");
        await Settled(grid.RunAsync(In(LibraryView.Trash, "width:>1000")));
        using var hold = new Hold();
        grid.Commands.Moving = _ => hold.Wait();
        Select(grid, 1, 2);
        var restore = grid.Commands.RestoreSelectedAsync();
        await UntilUiAsync(() => hold.Entered, "the restore");

        await Settled(grid.Commands.EmptyTrashAsync());
        hold.Release();
        await Settled(restore);

        Assert.Equal(Format(Strings.DeleteForeverMany, 2, Size(2000)) + " " + Strings.EmptyTrashHidden,
            Assert.Single(_dialogs.Confirms).Message);
    }

    [AvaloniaFact]
    public async Task Delete_pressed_again_on_files_being_deleted_says_nothing()
    {
        var grid = await OpenAsync(2);
        using var hold = new Hold();
        _store.BeforeDelete = _ => hold.Wait();
        Select(grid, 1, 2);
        var first = grid.Commands.DeleteSelectedAsync();
        await UntilUiAsync(() => hold.Entered, "the delete");

        await Settled(grid.Commands.DeleteSelectedAsync());
        Assert.Empty(_toasts.Shown);
        hold.Release();
        await Settled(first);

        Assert.Single(_dialogs.Confirms);
        Assert.Equal(Deleted(2), Assert.Single(_toasts.Shown).Text);
    }

    [AvaloniaFact]
    public async Task Empty_while_everything_is_being_deleted_says_nothing()
    {
        var grid = await OpenAsync(3);
        grid.Commands.DeleteBatchSize = 1;
        using var hold = new Hold();
        _store.BeforeDelete = _ => hold.Wait();
        var first = grid.Commands.EmptyTrashAsync();
        await UntilUiAsync(() => hold.Entered, "the first batch");   // two rows are still there

        await Settled(grid.Commands.EmptyTrashAsync());
        Assert.Empty(_toasts.Shown);
        hold.Release();
        await Settled(first);

        Assert.Single(_dialogs.Confirms);
        Assert.Equal(Deleted(3), Assert.Single(_toasts.Shown).Text);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Files_all_taken_while_the_question_is_open_say_nothing(bool everything)
    {
        var grid = await OpenAsync(2);
        using var hold = new Hold();
        grid.Commands.Moving = _ => hold.Wait();
        Task restore = Task.CompletedTask;
        _dialogs.Confirm = () =>
        {
            restore = grid.Commands.RestoreSelectedAsync();
            return Task.FromResult(true);
        };
        Select(grid, 1, 2);

        await Settled(everything ? grid.Commands.EmptyTrashAsync() : grid.Commands.DeleteSelectedAsync());
        Assert.Empty(_toasts.Shown);
        hold.Release();
        await Settled(restore);

        Assert.Equal([1L, 2], Rows("status = 'inbox'"));
        Assert.Empty(_toasts.Shown);
    }

    [AvaloniaFact]
    public async Task An_error_after_the_last_commit_does_not_say_that_files_were_not_deleted()
    {
        var grid = await OpenAsync(2);
        _store.BeforeDelete = _ => throw new InvalidOperationException("broken");

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Empty(Rows());
        Assert.Empty(grid.Items);
        Assert.Equal(Format(Strings.ToastDeletedMany, 2, Size(0)) + " " + Format(Strings.ToastDeleteLeftMany, 2),
            Assert.Single(_toasts.Shown).Text);
    }

    [AvaloniaFact]
    public async Task An_error_before_anything_was_deleted_is_told_so()
    {
        var grid = await OpenAsync(2);
        await SqlAsync("CREATE TRIGGER refuse BEFORE DELETE ON files BEGIN SELECT RAISE(ABORT, 'refused'); END");

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Equal([1L, 2], Rows());
        Assert.Equal(Format(Strings.ToastDeleteNothingFailed, "SQLite Error 19: 'refused'."), Assert.Single(_toasts.Shown).Text);
    }

    [AvaloniaFact]
    public async Task A_Trash_that_cannot_be_read_is_told()
    {
        var grid = await OpenAsync(2);
        grid.Commands.Listing = () => throw new InvalidOperationException("broken");

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Empty(_dialogs.Confirms);
        Assert.Equal(Format(Strings.ToastDeleteNothingFailed, "broken"), Assert.Single(_toasts.Shown).Text);
    }

    [AvaloniaFact]
    public async Task Files_cleaned_up_while_the_question_is_open_leave_the_grid_and_the_undo()
    {
        var grid = await OpenAsync(2, LibraryView.Inbox, "inbox");
        Select(grid, 1, 2);
        await Settled(grid.Commands.TrashSelectedAsync());
        await Settled(grid.RunAsync(In(LibraryView.Trash)));
        _dialogs.Confirm = async () =>
        {
            await SqlAsync("UPDATE files SET trashed_at = 0");
            Assert.Equal(2, await _host.Trash.PurgeAsync(Ct));
            return true;
        };

        await Settled(grid.Commands.EmptyTrashAsync());

        Assert.Empty(grid.Items);
        Assert.False(grid.Commands.CanUndo);
        Assert.Equal(Strings.ToastDeleteNothing, _toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task An_undo_pressed_while_the_delete_runs_finds_the_files_gone()
    {
        var grid = await OpenAsync(2, LibraryView.Inbox, "inbox");
        Select(grid, 1, 2);
        await Settled(grid.Commands.TrashSelectedAsync());
        await Settled(grid.RunAsync(In(LibraryView.Trash)));
        using var hold = new Hold();
        _store.BeforeDelete = _ => hold.Wait();
        var delete = grid.Commands.EmptyTrashAsync();
        await UntilUiAsync(() => hold.Entered, "the delete");

        var undo = grid.Commands.UndoAsync();
        hold.Release();
        await Settled(Task.WhenAll(delete, undo));

        Assert.Empty(Rows());
        Assert.Contains(_toasts.Shown, t => t.Text == Deleted(2));
        Assert.Equal(Format(Strings.UndoGoneFileMany, 2), _toasts.Shown[^1].Text);
        Assert.False(grid.Commands.CanUndo);
    }

    /// <summary>The library's search, which can read a result and hold it back.</summary>
    private sealed class LateSearch(ISearchEngine real) : ISearchEngine
    {
        public TaskCompletionSource? Gate { get; set; }

        public TaskCompletionSource Read { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async IAsyncEnumerable<long[]> StreamIdsAsync(SearchRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            var chunks = new List<long[]>();
            await foreach (var chunk in real.StreamIdsAsync(request, ct)) chunks.Add(chunk);
            if (Gate is { } gate)
            {
                Read.TrySetResult();
                await gate.Task.WaitAsync(ct);
            }

            foreach (var chunk in chunks) yield return chunk;
        }

        public Task<IReadOnlyList<DeletedHashNotice>> DeletedHashesAsync(SearchNode? query, CancellationToken ct) =>
            real.DeletedHashesAsync(query, ct);
    }

    [AvaloniaFact]
    public async Task A_view_switch_while_the_delete_runs_brings_no_tile_back()
    {
        _host = await _fixture.OpenAsync(create: true, files: _store);
        await SeedAsync(_host, 3, "trashed");
        var search = new LateSearch(_host.Search);
        var ui = new UiContext(AvaloniaUiDispatcher.Instance, _dialogs, _toasts,
            new AppSettingsStore(Path.Combine(_fixture.Tmp.Path, "settings.json")));
        var grid = _grid = new GridViewModel(_host, ui, search, history: _history);
        grid.Selection.Source = grid.Items;
        await Settled(grid.RunAsync(In(LibraryView.Trash)));
        grid.Commands.DeleteBatchSize = 1;
        using var hold = new Hold();
        _store.BeforeDelete = _ => hold.Wait();
        var delete = grid.Commands.EmptyTrashAsync();
        await UntilUiAsync(() => hold.Entered, "the first batch");

        await Settled(grid.RunAsync(In(LibraryView.Inbox)));
        search.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var back = grid.RunAsync(In(LibraryView.Trash));   // reads two rows that are still there
        await UntilUiAsync(() => search.Read.Task.IsCompleted, "the reading");
        hold.Release();
        await Settled(delete);
        search.Gate.SetResult();
        await Settled(back);

        Assert.Empty(Rows());
        Assert.Empty(grid.Items);
    }

    [AvaloniaFact]
    public async Task Closing_waits_for_the_reading_of_the_Trash()
    {
        var grid = await OpenAsync(2);
        using var hold = new Hold();
        grid.Commands.Listing = hold.Wait;
        var delete = grid.Commands.EmptyTrashAsync();
        await UntilUiAsync(() => hold.Entered, "the reading");

        var close = grid.CloseAsync();
        Assert.False(close.IsCompleted);
        hold.Release();
        await Settled(Task.WhenAll(delete, close));

        Assert.Empty(_dialogs.Confirms);
        Assert.Equal([1L, 2], Rows());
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
