using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Search;
using static Curio.App.Tests.SearchTestSupport;

namespace Curio.App.Tests;

/// <summary>A and Shift+A in the shell's window, over a real library.</summary>
public class ArchiveTests
{
    private static long[] Ids(GridRefreshTests.Page p) => [.. Enumerable.Range(0, p.Grid.Items.Count).Select(p.Grid.Items.IdAt)];

    private static List<string> Status(GridRefreshTests.Page p, params long[] ids)
    {
        using var c = p.Library.Host!.Session.Db.OpenReader();
        return [.. ids.Select(id =>
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT status FROM files WHERE id = " + id;
            return (string)cmd.ExecuteScalar()!;
        })];
    }

    private static void Select(GridRefreshTests.Page p, int from, int to)
    {
        p.ClickTile(from);
        p.Grid.Selection.SelectRange(from, to);
        Dispatcher.UIThread.RunJobs();
    }

    private static void A(GridRefreshTests.Page p, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        p.Press(Key.A, PhysicalKey.A, modifiers);
        Release(p, modifiers);
    }

    private static void Release(GridRefreshTests.Page p, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        p.Window.KeyRelease(Key.A, modifiers, PhysicalKey.A, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static Task IdleAsync(GridRefreshTests.Page p) => p.PumpAsync(() => !p.Library.Edits!.IsWorking, "the edit");

    private static async Task ViewAsync(GridRefreshTests.Page p, string key, int count)
    {
        p.Library.SelectedView = p.Library.NavItems.First(n => n.Key == key);
        await p.PumpAsync(() => p.Grid.Items.Count == count, key);
    }

    [AvaloniaFact]
    public async Task A_in_the_inbox_takes_the_tile_away_and_focuses_the_next_file_without_selecting_it()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(4);
        var ids = Ids(p);
        p.ClickTile(1);

        A(p);
        await p.PumpAsync(() => p.Grid.Items.Count == 3 && p.FocusedIndex >= 0, "the tile to leave");

        Assert.Equal([ids[0], ids[2], ids[3]], Ids(p));
        Assert.Equal(1, p.FocusedIndex);
        Assert.Empty(p.Grid.SelectedIds());
        Assert.Equal(["archived", "inbox"], Status(p, ids[1], ids[2]));
        A(p);   // only focused: nothing to archive
        await p.SettleAsync();
        Assert.Equal(3, p.Grid.Items.Count);
        var toast = Assert.Single(p.Toasts.Shown);
        Assert.Equal("Archived 1 file.", toast.Text);
        Assert.Equal("Undo", Assert.Single(toast.Actions).Label);
    }

    [AvaloniaFact]
    public async Task Undo_brings_the_tiles_back_although_something_is_selected()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(5);
        var ids = Ids(p);
        Select(p, 0, 2);

        A(p);
        await p.PumpAsync(() => p.Grid.Items.Count == 2, "the tiles to leave");
        var toast = Assert.Single(p.Toasts.Shown);
        Assert.Equal("Archived 3 files.", toast.Text);
        p.ClickTile(1);

        var undo = toast.Actions[0].Run();
        await p.PumpAsync(() => undo.IsCompleted && p.Grid.Items.Count == 5, "the tiles to come back");

        Assert.Equal(ids, Ids(p));
        Assert.Equal([ids[4]], p.Grid.SelectedIds());
    }

    [AvaloniaFact]
    public async Task Ctrl_z_brings_them_back_too()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(3);
        var ids = Ids(p);
        p.ClickTile(0);
        A(p);
        await p.PumpAsync(() => p.Grid.Items.Count == 2);

        p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await p.PumpAsync(() => p.Grid.Items.Count == 3, "the tile to come back");

        Assert.Equal(ids, Ids(p));
        Assert.Equal(["inbox"], Status(p, ids[0]));
    }

    [AvaloniaFact]
    public async Task In_all_files_the_tiles_stay_and_shift_a_returns_them_to_the_inbox()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(3);
        await ViewAsync(p, "all", 3);
        var ids = Ids(p);
        Select(p, 0, 1);

        A(p);
        await IdleAsync(p);
        await p.SettleAsync();
        Assert.Equal(["archived", "archived", "inbox"], Status(p, ids));
        Assert.Equal(ids, Ids(p));
        Assert.Equal([ids[0], ids[1]], p.Grid.SelectedIds());

        A(p, RawInputModifiers.Shift);
        await IdleAsync(p);
        Assert.Equal(["inbox", "inbox", "inbox"], Status(p, ids));
        Assert.Equal(["Archived 2 files.", "Returned 2 files to the Inbox."], p.Toasts.Shown.Select(t => t.Text));
    }

    [AvaloniaFact]
    public async Task Shift_a_right_after_a_in_the_inbox_brings_the_tile_back()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(3);
        var ids = Ids(p);
        p.ClickTile(1);

        // The archiving waits until both keys were pressed: once the tile has left, nothing is selected for Shift+A.
        using var hold = new ManualResetEventSlim();
        var held = p.Library.Host!.Session.Db.Writer.RunAsync((_, _) => hold.Wait(TimeSpan.FromSeconds(30)) ? 1 : 0,
            TestContext.Current.CancellationToken);
        p.Press(Key.A, PhysicalKey.A);
        Release(p);
        p.Press(Key.A, PhysicalKey.A, RawInputModifiers.Shift);
        Release(p, RawInputModifiers.Shift);
        hold.Set();
        Assert.Equal(1, await held);
        await IdleAsync(p);
        await p.PumpAsync(() => p.Grid.Items.Count == 3, "the tile");
        await p.SettleAsync();

        Assert.Equal(ids, Ids(p));
        Assert.Equal(["inbox"], Status(p, ids[1]));
    }

    [AvaloniaFact]
    public async Task Holding_a_down_archives_once_also_while_the_selection_moves()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(4);
        var ids = Ids(p);
        p.ClickTile(0);

        p.Press(Key.A, PhysicalKey.A);
        await p.PumpAsync(() => p.Grid.Items.Count == 3 && p.FocusedIndex == 0, "the tile to leave");
        p.Press(Key.Right, PhysicalKey.ArrowRight);   // selects a neighbour while A is still down
        Assert.NotEmpty(p.Grid.SelectedIds());
        p.Press(Key.A, PhysicalKey.A);                // the key repeating
        p.Press(Key.A, PhysicalKey.A, RawInputModifiers.Shift);
        await p.SettleAsync();
        Assert.Equal(["archived", "inbox", "inbox", "inbox"], Status(p, ids));

        Release(p);
        var selected = Assert.Single(p.Grid.SelectedIds());
        A(p);
        await p.PumpAsync(() => p.Grid.Items.Count == 2, "the second file");
        Assert.Equal(["archived"], Status(p, selected));
    }

    [AvaloniaFact]
    public async Task Ctrl_a_held_with_ctrl_released_first_does_not_archive_the_selection()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(3);
        var ids = Ids(p);
        p.ClickTile(0);

        p.Press(Key.A, PhysicalKey.A, RawInputModifiers.Control);
        Assert.Equal(3, p.Grid.Selection.Count);
        p.Press(Key.A, PhysicalKey.A);   // Ctrl let go, A still down: the key repeating
        await p.SettleAsync();

        Assert.False(p.Library.Edits!.IsWorking);
        Assert.Equal(["inbox", "inbox", "inbox"], Status(p, ids));
        Release(p);
        A(p);
        await p.PumpAsync(() => p.Grid.Items.Count == 0, "the archiving");
    }

    [AvaloniaFact]
    public async Task A_key_up_that_went_elsewhere_does_not_leave_a_dead()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(3);
        p.ClickTile(0);
        p.Press(Key.A, PhysicalKey.A);
        await p.PumpAsync(() => p.Grid.Items.Count == 2);

        p.Search.Focus();   // the grid loses the focus; no key-up reaches it
        Dispatcher.UIThread.RunJobs();
        p.ClickTile(0);
        p.Press(Key.A, PhysicalKey.A);

        await p.PumpAsync(() => p.Grid.Items.Count == 1, "the second file");
    }

    [AvaloniaFact]
    public async Task A_typed_in_a_text_box_is_text()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(2);
        Select(p, 0, 1);
        p.Search.Focus();
        Dispatcher.UIThread.RunJobs();

        A(p);
        A(p, RawInputModifiers.Shift);
        await p.SettleAsync();

        Assert.Equal(["inbox", "inbox"], Status(p, Ids(p)));
        Assert.Empty(p.Toasts.Shown);
    }

    private static MenuItem[] Menu(GridRefreshTests.Page p)
    {
        var menu = p.List.ContextMenu!;
        menu.Open(p.List);
        Dispatcher.UIThread.RunJobs();
        return [.. menu.Items.OfType<MenuItem>()];
    }

    [AvaloniaFact]
    public async Task The_tile_menu_archives_and_returns()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(2);
        await ViewAsync(p, "all", 2);
        var ids = Ids(p);
        p.ClickTile(0);

        var archive = Menu(p).Single(i => i.Name == "ArchiveMenuItem");
        Assert.True(archive.IsVisible && archive.IsEffectivelyEnabled);
        Assert.Equal("Archive", archive.Header);
        archive.Command!.Execute(null);
        await IdleAsync(p);
        Assert.Equal(["archived"], Status(p, ids[0]));

        var back = Menu(p).Single(i => i.Name == "UnarchiveMenuItem");
        Assert.Equal("Return to Inbox", back.Header);
        back.Command!.Execute(null);
        await IdleAsync(p);
        Assert.Equal(["inbox"], Status(p, ids[0]));
    }

    [AvaloniaFact]
    public async Task The_trash_view_neither_archives_nor_returns()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(0);
        await SeedAsync(p.Library.Host!, 2, "trashed");
        await ViewAsync(p, "trash", 2);
        p.ClickTile(0);

        A(p);
        A(p, RawInputModifiers.Shift);
        await p.SettleAsync();

        Assert.Equal(["trashed", "trashed"], Status(p, Ids(p)));
        Assert.False(p.Library.ArchiveCommand!.CanExecute(null));
        Assert.False(p.Library.UnarchiveCommand!.CanExecute(null));
        var items = Menu(p);
        Assert.False(items.Single(i => i.Name == "ArchiveMenuItem").IsVisible);
        Assert.False(items.Single(i => i.Name == "UnarchiveMenuItem").IsVisible);
    }

    [AvaloniaFact]
    public async Task A_search_that_still_streams_does_not_bring_an_archived_tile_back()
    {
        var f = new HostFixture();
        using var disposeFixture = f;
        await using var host = await f.OpenAsync(create: true);
        var engine = new FakeSearchEngine();
        var vm = new GridViewModel(host, Ui(ImmediateUiDispatcher.Instance, f.Tmp.Path), engine);
        var run = vm.RunAsync(new SearchRequest(new AndNode([]), LibraryView.Inbox, SortOrder.Default));
        var stream = await engine.NextAsync();
        stream.Send(1, 2);
        await UntilAsync(() => vm.Items.Count == 2);

        vm.RemoveArchived([2, 3]);
        stream.Send(3, 4);
        stream.Finish();
        await run;

        Assert.Equal([1L, 4L], Enumerable.Range(0, vm.Items.Count).Select(vm.Items.IdAt));
        await vm.CloseAsync();
    }
}
