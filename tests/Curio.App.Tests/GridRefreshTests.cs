using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Jobs;
using static Curio.App.Tests.SearchTestSupport;

namespace Curio.App.Tests;

/// <summary>The real window over a real library: keys, focus, selection, and when the grid reads the search again.</summary>
public class GridRefreshTests
{
    internal sealed class Page : IAsyncDisposable
    {
        private readonly HostFixture _f = new();

        public required ShellViewModel Shell { get; init; }
        public required MainWindow Window { get; init; }
        public required FakeToastService Toasts { get; init; }

        public LibraryPageViewModel Library => (LibraryPageViewModel)Shell.CurrentPage!;
        public GridViewModel Grid => Library.Grid!;
        public ListBox List => Window.GetVisualDescendants().OfType<ResultsGrid>().Single().GetVisualDescendants().OfType<ListBox>().Single();
        public ScrollViewer Scroll => List.GetVisualDescendants().OfType<ScrollViewer>().First();
        public TextBox Search => Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "SearchText");

        public static async Task<Page> OpenAsync(int files, string status = "inbox",
            Func<TimeSpan, CancellationToken, Task>? delay = null, IClipboardText? clipboardText = null, bool noCheck = false)
        {
            var f = new HostFixture();
            var toasts = new FakeToastService();
            var shell = new ShellViewModel(AvaloniaUiDispatcher.Instance, new FakeDialogService(),
                new AppSettingsStore(Path.Combine(f.Tmp.Path, "settings.json")), f.Platform(), toasts,
                clipboardText: clipboardText)
            {
                // The library check reads the grid again when it is done; noCheck keeps it from starting.
                OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, f.Platform(), p, ct,
                    noCheck ? f.Options() with { MaintenanceDelay = new ManualDelay().Delay } : f.Options()),
            };
            if (delay is not null) shell.DelayForTests = delay;
            var window = new MainWindow { DataContext = shell };
            window.Show();
            var page = new Page(f) { Shell = shell, Window = window, Toasts = toasts };
            await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, true));
            await page.PumpAsync(() => page.Window.GetVisualDescendants().OfType<ResultsGrid>().Any());
            if (files > 0)
            {
                await SeedAsync(page.Library.Host!, files, status);
                await page.RerunAsync();
                await page.PumpAsync(() => page.Grid.Items.Count == files);
            }

            return page;
        }

        private Page(HostFixture f) => _f = f;

        public Task RerunAsync()
        {
            Library.Search!.Refresh();
            return Task.CompletedTask;
        }

        public async Task PumpAsync(Func<bool> condition, string what = "condition")
        {
            var start = Environment.TickCount64;
            while (true)
            {
                Dispatcher.UIThread.RunJobs();
                if (condition()) break;
                Assert.True(Environment.TickCount64 - start < 30_000, "timed out waiting for " + what);
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }

            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>Waits a little: for checking that something does not happen.</summary>
        public async Task SettleAsync()
        {
            for (var i = 0; i < 60; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }
        }

        public void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window.KeyPress(key, modifiers, physical, null);
            Dispatcher.UIThread.RunJobs();
        }

        public void ClickTile(int index)
        {
            var tile = (Control)List.ContainerFromIndex(index)!;
            tile.Focus(NavigationMethod.Directional);
            Grid.Selection.Clear();
            Grid.Selection.Select(index);
            Dispatcher.UIThread.RunJobs();
        }

        public int FocusedIndex => Window.FocusManager!.GetFocusedElement() is Control c ? List.IndexFromContainer(c) : -1;

        /// <summary>One batch of one job that ends in <paramref name="kind"/>, as an import would.</summary>
        public async Task ImportBatchAsync(string kind)
        {
            var host = Library.Host!;
            var finished = new List<long>();
            Library.Jobs!.BatchFinished += finished.Add;
            var batch = await host.Jobs.NextBatchIdAsync();
            host.Scheduler.Register("grid_refresh_test", (_, _, _) => Task.FromResult<string?>(new ImportJobResult(kind, null, 1, "None").ToJson()));
            await host.Scheduler.EnqueueManyAsync("grid_refresh_test", ["{}"], batchId: batch);
            await PumpAsync(() => finished.Contains(batch), "the batch to finish");
            Library.Jobs!.BatchFinished -= finished.Add;
        }

        public async ValueTask DisposeAsync()
        {
            var close = Shell.CloseLibraryAsync();
            await PumpAsync(() => close.IsCompleted);
            Window.Close();
            Shell.Dispose();
            _f.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task F5_reads_the_search_again()
    {
        await using var p = await Page.OpenAsync(3);
        await SeedAsync(p.Library.Host!, 2);
        await p.SettleAsync();
        Assert.Equal(3, p.Grid.Items.Count);

        p.Press(Key.F5, PhysicalKey.F5);

        await p.PumpAsync(() => p.Grid.Items.Count == 5, "the new files");
    }

    [AvaloniaFact]
    public async Task An_import_fills_an_empty_grid()
    {
        await using var p = await Page.OpenAsync(0);
        await SeedAsync(p.Library.Host!, 2);

        await p.ImportBatchAsync("Imported");

        await p.PumpAsync(() => p.Grid.Items.Count == 2, "the imported files");
        Assert.False(p.Library.IsEmpty);
    }

    [AvaloniaFact]
    public async Task An_import_shows_at_the_top_when_nothing_is_selected()
    {
        await using var p = await Page.OpenAsync(3);
        await SeedAsync(p.Library.Host!, 2);

        await p.ImportBatchAsync("Imported");

        await p.PumpAsync(() => p.Grid.Items.Count == 5, "the imported files");
    }

    [AvaloniaTheory]
    [InlineData("selected")]
    [InlineData("scrolled")]
    [InlineData("nothing imported")]
    public async Task Otherwise_an_import_leaves_the_grid_alone(string case_)
    {
        await using var p = await Page.OpenAsync(300);
        if (case_ == "selected") p.ClickTile(2);
        if (case_ == "scrolled")
        {
            p.Scroll.Offset = new Avalonia.Vector(0, 500);
            Dispatcher.UIThread.RunJobs();
        }

        var offset = p.Scroll.Offset;
        await SeedAsync(p.Library.Host!, 2);

        await p.ImportBatchAsync(case_ == "nothing imported" ? "AlreadyInLibrary" : "Imported");
        await p.SettleAsync();

        Assert.Equal(300, p.Grid.Items.Count);
        Assert.Equal(offset, p.Scroll.Offset);
        if (case_ == "selected") Assert.Equal(1, p.Grid.Selection.Count);
    }

    [AvaloniaTheory]
    [InlineData("selected")]
    [InlineData("scrolled")]
    public async Task What_arrived_while_the_grid_was_disturbed_shows_once_it_no_longer_is(string case_)
    {
        // The wait between an import's readings never ends here: no later reading comes to the rescue.
        await using var p = await Page.OpenAsync(300, delay: new ManualDelay().Delay, noCheck: true);
        if (case_ == "selected") p.ClickTile(2);
        else p.Scroll.Offset = new Avalonia.Vector(0, 500);
        Dispatcher.UIThread.RunJobs();
        await SeedAsync(p.Library.Host!, 2);
        await p.ImportBatchAsync("Imported");
        await p.SettleAsync();
        Assert.Equal(300, p.Grid.Items.Count);

        if (case_ == "selected") p.Grid.Selection.Clear();
        else p.Scroll.Offset = default;

        await p.PumpAsync(() => p.Grid.Items.Count == 302, "the imported files");
    }

    private static Avalonia.Point BelowTheTiles(Page p) =>
        p.List.TranslatePoint(new Avalonia.Point(p.List.Bounds.Width / 2, p.List.Bounds.Height - 20), p.Window)!.Value;

    private static void Click(Page p, Avalonia.Point at, MouseButton button = MouseButton.Left, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        p.Window.MouseDown(at, button, modifiers);
        p.Window.MouseUp(at, button, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task A_click_on_empty_space_clears_the_selection_and_keeps_the_focus()
    {
        await using var p = await Page.OpenAsync(3, delay: new ManualDelay().Delay, noCheck: true);
        p.ClickTile(1);
        await SeedAsync(p.Library.Host!, 2);
        await p.ImportBatchAsync("Imported");
        await p.SettleAsync();
        Assert.Equal(3, p.Grid.Items.Count);
        var id = p.Grid.Items.IdAt(1);

        Click(p, BelowTheTiles(p));

        Assert.Equal(0, p.Grid.Selection.Count);
        await p.PumpAsync(() => p.Grid.Items.Count == 5, "the imported files");
        await p.SettleAsync();
        Assert.True(p.FocusedIndex >= 0, "the focus was lost");
        Assert.Equal(id, p.Grid.Items.IdAt(p.FocusedIndex));
    }

    [AvaloniaFact]
    public async Task A_click_on_empty_space_from_the_search_box_leaves_the_focus_in_the_grid()
    {
        await using var p = await Page.OpenAsync(3);
        p.ClickTile(1);
        p.Search.Focus();
        Dispatcher.UIThread.RunJobs();

        Click(p, BelowTheTiles(p));

        Assert.Equal(0, p.Grid.Selection.Count);
        Assert.False(p.Search.IsFocused);
        p.Press(Key.A, PhysicalKey.A, RawInputModifiers.Control);
        Assert.Equal(3, p.Grid.Selection.Count);
    }

    [AvaloniaTheory]
    [InlineData(MouseButton.Left, RawInputModifiers.Control)]
    [InlineData(MouseButton.Left, RawInputModifiers.Shift)]
    [InlineData(MouseButton.Right, RawInputModifiers.None)]
    public async Task Another_click_on_empty_space_keeps_the_selection(MouseButton button, RawInputModifiers modifiers)
    {
        await using var p = await Page.OpenAsync(3);
        p.ClickTile(1);

        Click(p, BelowTheTiles(p), button, modifiers);

        Assert.Equal(1, p.Grid.Selection.Count);
        p.List.ContextMenu!.Close();
    }

    [AvaloniaFact]
    public async Task A_click_on_the_scroll_bar_keeps_the_selection()
    {
        await using var p = await Page.OpenAsync(300);
        p.ClickTile(1);
        await p.SettleAsync();
        var bar = p.Scroll.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
            .Single(b => b.Orientation == Avalonia.Layout.Orientation.Vertical);
        var at = bar.TranslatePoint(new Avalonia.Point(bar.Bounds.Width / 2, bar.Bounds.Height * 0.7), p.Window)!.Value;
        p.Window.MouseMove(at);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(bar, ((Avalonia.Visual)p.Window.InputHitTest(at)!).GetVisualAncestors());

        Click(p, at);

        Assert.Equal(1, p.Grid.Selection.Count);
    }

    [AvaloniaFact]
    public async Task A_click_in_the_context_menu_keeps_the_selection()
    {
        await using var p = await Page.OpenAsync(3);
        p.ClickTile(1);
        RightClick(p, 1);
        var menu = p.List.ContextMenu!;
        Assert.True(menu.IsOpen);
        var item = menu.Items.OfType<MenuItem>().First(i => i.IsVisible && i.Bounds.Height > 0);
        var top = TopLevel.GetTopLevel(item)!;
        Assert.Same(p.Window, top);
        var at = item.TranslatePoint(new Avalonia.Point(4, item.Bounds.Height / 2), p.Window)!.Value;

        p.Window.MouseDown(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, p.Grid.Selection.Count);
        menu.Close();
    }

    [AvaloniaFact]
    public async Task Esc_in_the_grid_clears_the_selection()
    {
        await using var p = await Page.OpenAsync(3);
        p.ClickTile(1);
        var unhandled = 0;
        p.Window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) unhandled++;
        };

        p.Press(Key.Escape, PhysicalKey.Escape);

        Assert.Equal(0, p.Grid.Selection.Count);
        Assert.Equal(0, unhandled);
        Assert.Equal(1, p.FocusedIndex);
        p.Press(Key.Escape, PhysicalKey.Escape);   // nothing to clear: left to others
        Assert.Equal(1, unhandled);
    }

    [AvaloniaFact]
    public async Task Esc_in_the_search_box_keeps_the_selection()
    {
        await using var p = await Page.OpenAsync(3);
        p.ClickTile(1);
        p.Search.Focus();
        Dispatcher.UIThread.RunJobs();

        p.Press(Key.Escape, PhysicalKey.Escape);

        Assert.Equal(1, p.Grid.Selection.Count);
    }

    [AvaloniaFact]
    public async Task Del_and_undo_keys_leave_a_text_box_alone()
    {
        await using var p = await Page.OpenAsync(5);
        p.ClickTile(1);
        p.Search.Focus();
        Dispatcher.UIThread.RunJobs();

        p.Press(Key.Delete, PhysicalKey.Delete);
        await p.SettleAsync();
        Assert.Equal(5, p.Grid.Items.Count);

        p.List.ContainerFromIndex(1)!.Focus(NavigationMethod.Tab);
        p.Press(Key.Delete, PhysicalKey.Delete);
        await p.PumpAsync(() => p.Grid.Items.Count == 4 && p.FocusedIndex == 1, "the removal and the focus");
        Assert.Equal(0, p.Grid.Selection.Count);
        p.Press(Key.Delete, PhysicalKey.Delete);        // the focused tile is not selected
        await p.SettleAsync();
        Assert.Equal(4, p.Grid.Items.Count);

        p.Search.Focus();
        p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await p.SettleAsync();
        Assert.Equal(4, p.Grid.Items.Count);

        p.List.ContainerFromIndex(1)!.Focus(NavigationMethod.Tab);
        p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await p.PumpAsync(() => p.Grid.Items.Count == 5, "the undo");
    }

    [AvaloniaFact]
    public async Task Ctrl_R_restores_in_the_trash_view_and_the_bar_and_menu_follow_the_view()
    {
        await using var p = await Page.OpenAsync(4);
        var view = p.Window.GetVisualDescendants().OfType<ResultsGrid>().Single();
        var bar = view.FindControl<Border>("TrashBar")!;
        var menu = p.List.ContextMenu!;
        var trashItem = menu.Items.OfType<MenuItem>().Single(i => i.Name == "TrashMenuItem");
        var restoreItem = menu.Items.OfType<MenuItem>().Single(i => i.Name == "RestoreMenuItem");
        Assert.False(bar.IsVisible);
        menu.Open(p.List);
        Dispatcher.UIThread.RunJobs();
        Assert.True(trashItem.IsVisible);
        Assert.False(restoreItem.IsVisible);
        menu.Close();

        p.ClickTile(0);
        p.ClickTile(0);
        p.Press(Key.Delete, PhysicalKey.Delete);
        await p.PumpAsync(() => p.Grid.Items.Count == 3);
        p.Library.SelectedView = p.Library.NavItems[2];
        await p.PumpAsync(() => p.Grid.Items.Count == 1, "the trash");
        Assert.True(bar.IsVisible);
        menu.Open(p.List);
        Dispatcher.UIThread.RunJobs();
        Assert.False(trashItem.IsVisible);
        Assert.True(restoreItem.IsVisible);
        menu.Close();

        p.ClickTile(0);
        p.Search.Focus();
        p.Press(Key.R, PhysicalKey.R, RawInputModifiers.Control);
        await p.SettleAsync();
        Assert.Single(p.Grid.Items);
        p.ClickTile(0);
        p.Press(Key.R, PhysicalKey.R, RawInputModifiers.Control);
        await p.PumpAsync(() => p.Grid.Items.Count == 0, "the restore");
    }

    [AvaloniaFact]
    public async Task Select_all_loads_only_the_realized_tiles_and_keeps_no_tile_per_file_afterwards()
    {
        await using var p = await Page.OpenAsync(5_000);
        p.ClickTile(0);

        p.Press(Key.A, PhysicalKey.A, RawInputModifiers.Control);
        await p.SettleAsync();

        Assert.Equal(5_000, p.Grid.Selection.Count);
        Assert.True(p.Grid.Tiles.LoadedCount < 200, $"{p.Grid.Tiles.LoadedCount} tiles are loading");

        // The list holds the selected items while they are selected; after that, nothing does.
        p.ClickTile(1);
        await p.PumpAsync(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return p.Grid.Items.MaterializedCount < 500;
        }, "the selection's tiles to be let go");
    }

    private static void RightClick(Page p, int index)
    {
        var tile = (Control)p.List.ContainerFromIndex(index)!;
        var at = tile.TranslatePoint(new Avalonia.Point(tile.Bounds.Width / 2, tile.Bounds.Height / 2), p.Window)!.Value;
        p.Window.MouseDown(at, MouseButton.Right);
        p.Window.MouseUp(at, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task A_right_click_selects_the_tile_it_opens_the_menu_for()
    {
        await using var p = await Page.OpenAsync(5);
        p.ClickTile(0);

        RightClick(p, 2);
        Assert.Equal([p.Grid.Items.IdAt(2)], p.Grid.SelectedIds());
        p.List.ContextMenu!.Close();

        p.Grid.Selection.Select(3);
        RightClick(p, 3);   // on a selected tile the selection stays
        Assert.Equal([p.Grid.Items.IdAt(2), p.Grid.Items.IdAt(3)], p.Grid.SelectedIds());
        p.List.ContextMenu!.Close();
    }

    [AvaloniaFact]
    public async Task A_reading_in_place_keeps_the_focused_tile()
    {
        await using var p = await Page.OpenAsync(5);
        p.ClickTile(2);
        p.Grid.Selection.Clear();
        var id = p.Grid.Items.IdAt(2);
        await SeedAsync(p.Library.Host!, 2);

        await p.ImportBatchAsync("Imported");
        await p.PumpAsync(() => p.Grid.Items.Count == 7, "the imported files");
        await p.SettleAsync();

        Assert.True(p.FocusedIndex >= 0, "the focus was lost");
        Assert.Equal(id, p.Grid.Items.IdAt(p.FocusedIndex));
        Assert.Equal(0, p.Grid.Selection.Count);
    }

    [AvaloniaFact]
    public async Task Removing_tiles_keeps_the_scroll_position()
    {
        await using var p = await Page.OpenAsync(3_000);
        p.Scroll.Offset = new Avalonia.Vector(0, 4_000);
        await p.SettleAsync();

        p.Grid.Selection.SelectRange(100, 1_300);
        await p.Grid.Commands.TrashSelectedAsync().ContinueWith(_ => { }, TaskScheduler.Default);
        await p.PumpAsync(() => p.Grid.Items.Count == 1_799, "the removal");
        await p.SettleAsync();

        Assert.True(p.Scroll.Offset.Y > 2_000, $"the grid jumped to {p.Scroll.Offset.Y}");
    }

    [AvaloniaFact]
    public async Task A_long_del_does_not_pull_the_focus_back_to_the_grid()
    {
        await using var p = await Page.OpenAsync(5);
        p.ClickTile(1);
        using var release = new ManualResetEventSlim();
        p.Grid.Commands.Moving = _ => release.Wait(TimeSpan.FromSeconds(30));
        p.Press(Key.Delete, PhysicalKey.Delete);
        var button = p.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "LibraryMenuButton");
        button.Focus(NavigationMethod.Tab);
        Dispatcher.UIThread.RunJobs();

        release.Set();
        await p.PumpAsync(() => p.Grid.Items.Count == 4, "the removal");
        await p.SettleAsync();

        Assert.Same(button, p.Window.FocusManager!.GetFocusedElement());
    }

    [AvaloniaFact]
    public async Task A_del_that_partly_fails_leaves_the_focus_on_a_tile()
    {
        await using var p = await Page.OpenAsync(5);
        var keep = p.Grid.Items.IdAt(3);
        await p.Library.Host!.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"CREATE TRIGGER stuck BEFORE UPDATE ON files WHEN OLD.id = {keep} BEGIN SELECT RAISE(ABORT, 'stuck'); END";
            return cmd.ExecuteNonQuery();
        }, TestContext.Current.CancellationToken);
        p.ClickTile(1);
        p.Grid.Selection.Select(3);
        Dispatcher.UIThread.RunJobs();

        p.Press(Key.Delete, PhysicalKey.Delete);
        await p.PumpAsync(() => p.Grid.Items.Count == 4, "the removal");
        await p.PumpAsync(() => p.FocusedIndex >= 0, "the focus");

        Assert.Equal([keep], p.Grid.SelectedIds());
    }

    [AvaloniaFact]
    public async Task A_reading_in_place_that_moves_the_focused_tile_far_away_keeps_the_focus_in_the_grid()
    {
        await using var p = await Page.OpenAsync(5);
        p.ClickTile(2);
        p.Grid.Selection.Clear();
        await SeedAsync(p.Library.Host!, 300);

        await p.ImportBatchAsync("Imported");
        await p.PumpAsync(() => p.Grid.Items.Count == 305, "the imported files");
        await p.SettleAsync();

        Assert.True(p.FocusedIndex >= 0, "the focus was lost");
        Assert.Equal(0, p.Scroll.Offset.Y);
        Assert.Equal(0, p.Grid.Selection.Count);
    }

    [AvaloniaFact]
    public async Task Tiles_have_names_for_screen_readers()
    {
        await using var p = await Page.OpenAsync(0);
        await p.Library.Host!.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO files(sha256, storage, ext, md5, size, mime, width, height, duration_ms, status, imported_at, modified_at, disk_mtime)
                VALUES(randomblob(32), 'store', 'mp4', randomblob(16), 1, 'video/mp4', 1, 1, 83000, 'inbox', 2, 2, 2),
                      (randomblob(32), 'store', 'png', randomblob(16), 1, 'image/png', 1, 1, NULL, 'inbox', 1, 1, 1)
                """;
            return cmd.ExecuteNonQuery();
        }, TestContext.Current.CancellationToken);
        await p.RerunAsync();
        string? Name(int i) => p.List.ContainerFromIndex(i) is { } c ? Avalonia.Automation.AutomationProperties.GetName(c) : null;

        await p.PumpAsync(() => p.Grid.Items.Count == 2 && Name(0) == "Video, 1:23" && Name(1) == "Image", "the names");
    }

    private static string? EmptyText(Page p)
    {
        var line = p.Window.GetVisualDescendants().OfType<LibraryPage>().Single().FindControl<TextBlock>("EmptyState")!;
        return line.IsVisible ? line.Text : null;
    }

    [AvaloniaFact]
    public async Task An_empty_view_says_why_it_is_empty()
    {
        await using var p = await Page.OpenAsync(0);
        await p.PumpAsync(() => EmptyText(p) == Strings.EmptyLibrary, "the empty library");
        await SeedAsync(p.Library.Host!, 2);
        await p.RerunAsync();
        await p.PumpAsync(() => p.Grid.Items.Count == 2);

        p.Library.Search!.Text = "name:nothing";
        p.Library.Search.SubmitNow();
        await p.PumpAsync(() => EmptyText(p) == Strings.EmptyNoMatch, "no hits");
        p.Library.Search.Text = "";      // typed, not searched yet: the grid still shows the search
        Assert.Equal(Strings.EmptyNoMatch, EmptyText(p));
        p.Library.Search.SubmitNow();
        await p.PumpAsync(() => p.Grid.Items.Count == 2);

        p.Library.SelectedView = p.Library.NavItems[2];
        await p.PumpAsync(() => EmptyText(p) == Strings.EmptyTrash, "the empty Trash");

        p.Library.SelectedView = p.Library.NavItems[0];
        await p.PumpAsync(() => p.Grid.Items.Count == 2);
        p.Grid.Selection.SelectRange(0, 1);
        _ = p.Grid.Commands.TrashSelectedAsync();
        await p.PumpAsync(() => EmptyText(p) == Strings.EmptyInbox, "the emptied Inbox");

        await p.RerunAsync();            // read anew, not only emptied
        await p.SettleAsync();
        Assert.Equal(Strings.EmptyInbox, EmptyText(p));
        p.Library.SelectedView = p.Library.NavItems[1];
        await p.PumpAsync(() => EmptyText(p) == Strings.EmptyNoFilesHere, "all files, all of them in the Trash");
    }

    [AvaloniaFact]
    public async Task A_first_import_fills_the_grid_while_it_runs()
    {
        var delay = new ManualDelay();
        await using var p = await Page.OpenAsync(0, delay: delay.Delay);
        var host = p.Library.Host!;
        using var next = new SemaphoreSlim(0);
        host.Scheduler.Register("grid_refresh_test", async (_, _, ct) =>
        {
            await next.WaitAsync(ct);
            return new ImportJobResult("Imported", null, 1, "None").ToJson();
        });
        await host.Scheduler.EnqueueManyAsync("grid_refresh_test", ["{}", "{}", "{}"], batchId: await host.Jobs.NextBatchIdAsync());
        await p.PumpAsync(() => EmptyText(p) == Strings.EmptyImporting, "the importing line");

        await SeedAsync(host, 2);
        next.Release();
        await p.PumpAsync(() => p.Grid.Items.Count == 2, "the first files");
        Assert.Null(EmptyText(p));
        var wait = Assert.Single(delay.Calls, c => c.Span != SidebarCounts.Gap);   // the sidebar's counts wait with the same delay
        Assert.Equal(TimeSpan.FromSeconds(3), wait.Span);

        await SeedAsync(host, 1);
        next.Release();
        await p.PumpAsync(() => p.Library.ActivityText.Contains('2', StringComparison.Ordinal), "the second job");
        await p.SettleAsync();
        Assert.Equal(2, p.Grid.Items.Count);   // not again before the wait is over

        delay.Fire();
        await p.PumpAsync(() => p.Grid.Items.Count == 3, "the next reading");
        next.Release();
    }
}
