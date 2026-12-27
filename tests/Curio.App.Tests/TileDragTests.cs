using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Search;
using Curio.Data.Folders;
using SortKey = Curio.Core.Search.SortKey;

namespace Curio.App.Tests;

/// <summary>Dragging tiles: onto a folder, and between tiles in a folder's own order.</summary>
public class TileDragTests
{
    private static ResultsGrid Grid(FolderFixture f) => f.Window.GetVisualDescendants().OfType<ResultsGrid>().Single();

    private static ListBox Tiles(FolderFixture f) => Grid(f).GetVisualDescendants().OfType<ListBox>().Single();

    private static ListBoxItem Tile(FolderFixture f, int index)
    {
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return Assert.IsType<ListBoxItem>(Tiles(f).ContainerFromIndex(index));
    }

    private static Point At(FolderFixture f, Control control, double x = 0.5, double y = 0.5) =>
        control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), f.Window)!.Value;

    private static long[] Ids(FolderFixture f) => [.. Enumerable.Range(0, f.Page.Grid!.Items.Count).Select(f.Page.Grid.Items.IdAt)];

    private static long[] Selected(FolderFixture f) => [.. f.Page.Grid!.SelectedIds()];

    private static List<IDataTransfer> Catch(FolderFixture f)
    {
        var dragged = new List<IDataTransfer>();
        Grid(f).StartDrag = (_, data) =>
        {
            dragged.Add(data);
            return Task.CompletedTask;
        };
        return dragged;
    }

    private static void Click(FolderFixture f, int index, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var at = At(f, Tile(f, index));
        f.Window.MouseDown(at, MouseButton.Left, modifiers);
        f.Window.MouseUp(at, MouseButton.Left, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Pull(FolderFixture f, int index, double distance = 30)
    {
        var at = At(f, Tile(f, index));
        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseMove(at + new Point(distance, 0), RawInputModifiers.LeftMouseButton);
        f.Window.MouseUp(at + new Point(distance, 0), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static long[] Dragged(IDataTransfer data) => [.. data.TryGetValue(ResultsGrid.Format)!.Ids];

    // The effect the window answers with: what the pointer shows.
    private static DragDropEffects Drag(FolderFixture f, Point at, IDataTransfer data, params RawDragEventType[] kinds)
    {
        var effects = DragDropEffects.None;
        void Seen(object? sender, DragEventArgs e) => effects = e.DragEffects;
        f.Window.AddHandler(DragDrop.DragEnterEvent, Seen, RoutingStrategies.Bubble, handledEventsToo: true);
        f.Window.AddHandler(DragDrop.DragOverEvent, Seen, RoutingStrategies.Bubble, handledEventsToo: true);
        f.Window.AddHandler(DragDrop.DropEvent, Seen, RoutingStrategies.Bubble, handledEventsToo: true);
        foreach (var kind in kinds) f.Window.DragDrop(at, kind, data, DragDropEffects.Move);
        Dispatcher.UIThread.RunJobs();
        f.Window.RemoveHandler(DragDrop.DragEnterEvent, Seen);
        f.Window.RemoveHandler(DragDrop.DragOverEvent, Seen);
        f.Window.RemoveHandler(DragDrop.DropEvent, Seen);
        return effects;
    }

    private static readonly RawDragEventType[] Over = [RawDragEventType.DragEnter, RawDragEventType.DragOver];
    private static readonly RawDragEventType[] Release = [RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop];

    private static Border Line(FolderFixture f) => f.Named<Border>("InsertLine");

    private static Border Label(FolderFixture f) => f.Named<Border>("DragLabel");

    private static string LabelText(FolderFixture f) => f.Named<TextBlock>("DragLabelText").Text ?? "";

    [AvaloniaFact]
    public async Task Dragging_a_selected_tile_drags_the_selection_and_another_only_itself()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        var dragged = Catch(f);
        var ids = Ids(f);
        Click(f, 1);
        Click(f, 3, RawInputModifiers.Control);
        Pull(f, 3);
        Assert.Equal([ids[1], ids[3]], Dragged(Assert.Single(dragged)));
        Assert.Equal([ids[1], ids[3]], Selected(f));

        Pull(f, 4);
        Assert.Equal([ids[4]], Dragged(dragged[^1]));
        Assert.Equal([ids[4]], Selected(f));
    }

    [AvaloniaFact]
    public async Task Clicks_and_ranges_work_as_before_and_a_drag_needs_four_pixels()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        var dragged = Catch(f);
        var ids = Ids(f);
        Click(f, 1);
        Click(f, 3, RawInputModifiers.Shift);
        Assert.Equal([ids[1], ids[2], ids[3]], Selected(f));
        Pull(f, 2, distance: 3);   // a click that trembled
        Assert.Empty(dragged);
        Assert.Equal([ids[2]], Selected(f));
        Assert.True(Tile(f, 2).IsFocused);

        // The range starts where the last click was.
        Click(f, 4, RawInputModifiers.Shift);
        Assert.Equal([ids[2], ids[3], ids[4]], Selected(f));
        Click(f, 3, RawInputModifiers.Control);
        Assert.Equal([ids[2], ids[4]], Selected(f));
        Click(f, 4);
        Click(f, 4);   // a double click
        Assert.Equal([ids[4]], Selected(f));
        Assert.Empty(dragged);
        Pull(f, 4, distance: 5);
        Assert.Single(dragged);
    }

    [AvaloniaFact]
    public async Task Nothing_is_dragged_out_of_the_Trash()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.Host.Trash.TrashAsync(f.Files[0]);
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "trash");
        await f.ShowsAsync(1);
        var dragged = Catch(f);
        Pull(f, 0);
        Assert.Empty(dragged);
    }

    [AvaloniaFact]
    public async Task Dropping_on_a_folder_adds_the_files_and_a_label_counts_them()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        var fate = await f.FolderAsync("Fate");
        var ids = Ids(f);
        var data = ResultsGrid.Data([ids[0], ids[1]]);

        Assert.Equal(DragDropEffects.Move, Drag(f, At(f, f.Container("Fate")), data, Over));
        Assert.True(Label(f).IsVisible);
        Assert.Equal("2 files", LabelText(f));
        Assert.True(f.Row("Fate").DropInto);

        Drag(f, At(f, f.Container("Fate")), data, RawDragEventType.Drop);
        await f.SettledAsync();
        Assert.False(Label(f).IsVisible);
        Assert.False(f.Row("Fate").DropInto);
        Assert.Equal(2, f.Query($"SELECT count(*) FROM folder_files WHERE folder_id = {fate}"));
        var toast = f.Toasts.Shown[^1];
        Assert.Equal("Added 2 files to Fate.", toast.Text);
        await toast.Actions.Single().Run();
        await f.SettledAsync();
        Assert.Equal(0, f.Query("SELECT count(*) FROM folder_files"));
    }

    [AvaloniaFact]
    public async Task Holding_over_a_closed_folder_opens_it()
    {
        await using var f = await FolderFixture.OpenAsync(2);
        var art = await f.FolderAsync("Art");
        await f.FolderAsync("Sketches", art);
        var photos = await f.FolderAsync("Photos");
        await f.FolderAsync("2024", photos);
        var waits = new List<(TimeSpan For, TaskCompletionSource Done, CancellationToken Ct)>();
        f.Tree.Delay = (time, ct) =>
        {
            var done = new TaskCompletionSource();
            waits.Add((time, done, ct));
            return done.Task;
        };
        var data = ResultsGrid.Data([f.Files[0]]);

        Drag(f, At(f, f.Container("Art")), data, Over);
        Drag(f, At(f, f.Container("Art"), 0.6), data, RawDragEventType.DragOver);   // still the same folder
        var first = Assert.Single(waits);
        Assert.Equal(TimeSpan.FromMilliseconds(700), first.For);
        Assert.False(f.Row("Art").IsOpen);

        Drag(f, At(f, f.Container("Photos")), data, RawDragEventType.DragOver);   // moved on before the time was up
        Assert.True(first.Ct.IsCancellationRequested);
        first.Done.SetResult();
        Dispatcher.UIThread.RunJobs();
        Assert.False(f.Row("Art").IsOpen);

        waits[^1].Done.SetResult();
        await f.UntilAsync(() => f.Row("Photos").IsOpen);
        Assert.Equal(["Art", "Photos", "  2024"], f.RowNames());

        Drag(f, At(f, f.Container("Art")), data, RawDragEventType.DragOver);
        Drag(f, new Point(600, 400), data, RawDragEventType.DragOver);   // out of the tree
        Assert.True(waits[^1].Ct.IsCancellationRequested);
    }

    // A folder with five files in it, open, in its own order.
    private static async Task<(FolderFixture F, long Folder, long[] Order)> OrderedAsync(int files = 6, int inside = 5)
    {
        var f = await FolderFixture.OpenAsync(files);
        var fate = await f.FolderAsync("Fate");
        await f.PutAsync(fate, f.Files[..inside]);
        await f.OpenFolderAsync("Fate", inside);
        f.Search.SortIndex = (int)SortKey.FolderOrder;
        await f.UntilAsync(() => Ids(f).SequenceEqual(f.Files[..inside]), "the folder's order");
        return (f, fate, f.Files[..inside]);
    }

    private static long[] Stored(FolderFixture f, long folder) => [.. Enumerable
        .Range(0, (int)f.Query($"SELECT count(*) FROM folder_files WHERE folder_id = {folder}"))
        .Select(i => f.Query($"SELECT file_id FROM folder_files WHERE folder_id = {folder} ORDER BY position, file_id LIMIT 1 OFFSET {i}"))];

    [AvaloniaFact]
    public async Task In_My_order_dropping_between_tiles_moves_them_there()
    {
        var (f, fate, order) = await OrderedAsync();
        await using var _f = f;
        f.Page.Grid!.Selection.Select(3);
        f.Page.Grid.Selection.Select(4);
        Dispatcher.UIThread.RunJobs();
        var data = ResultsGrid.Data([order[3], order[4]]);

        var tile = Tile(f, 1);
        Assert.Equal(DragDropEffects.Move, Drag(f, At(f, tile, 0.2), data, Over));
        Assert.True(Line(f).IsVisible);
        var left = Line(f).TranslatePoint(default, f.Window)!.Value;
        Assert.InRange(left.X - At(f, tile, 0).X, -2, 2);

        Drag(f, At(f, tile, 0.8), data, RawDragEventType.DragOver);   // the other half: behind this tile
        Assert.InRange(Line(f).TranslatePoint(default, f.Window)!.Value.X - At(f, tile, 1).X, -2, 2);

        Drag(f, At(f, tile, 0.2), data, RawDragEventType.DragOver, RawDragEventType.Drop);
        long[] wanted = [order[0], order[3], order[4], order[1], order[2]];
        await f.UntilAsync(() => Ids(f).SequenceEqual(wanted), "the new order");
        Assert.False(Line(f).IsVisible);
        Assert.Equal(wanted, Stored(f, fate));
        Assert.Equal([order[3], order[4]], Selected(f));
        var toast = f.Toasts.Shown[^1];
        Assert.Equal("Moved 2 files in Fate.", toast.Text);

        await toast.Actions.Single().Run();
        await f.UntilAsync(() => Ids(f).SequenceEqual(order), "the order of before");
    }

    [AvaloniaFact]
    public async Task A_drop_on_the_right_half_of_the_last_tile_or_behind_it_puts_the_files_at_the_end()
    {
        var (f, fate, order) = await OrderedAsync();
        await using var _f = f;
        Drag(f, At(f, Tile(f, 4), 0.9), ResultsGrid.Data([order[0]]), Release);
        await f.UntilAsync(() => Ids(f)[^1] == order[0], "it at the end");

        var last = Tile(f, 4);
        var below = new Point(At(f, last).X, At(f, Tiles(f), y: 0.95).Y);
        Drag(f, below, ResultsGrid.Data([order[1]]), Release);
        await f.UntilAsync(() => Ids(f)[^1] == order[1], "it at the end");
        Assert.Equal(Ids(f), Stored(f, fate));
    }

    private static Curio.App.Controls.VirtualizingUniformGrid Panel(FolderFixture f)
    {
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return Assert.IsType<Curio.App.Controls.VirtualizingUniformGrid>(Tiles(f).ItemsPanelRoot);
    }

    [AvaloniaFact]
    public async Task A_drop_beside_or_between_tiles_goes_to_that_cell_and_not_to_the_end()
    {
        var (f, fate, order) = await OrderedAsync(files: 20, inside: 20);
        await using var _f = f;
        var panel = Panel(f);
        var (columns, cell) = (panel.Columns, panel.CellSize);
        Assert.InRange(columns, 2, 9);
        Point In(double x, double y) => panel.TranslatePoint(new Point(x, y), f.Window)!.Value;

        // The margin right of the first row: behind its last tile.
        var right = In(panel.Bounds.Width + 3, cell.Height * 0.5);
        Assert.Equal(DragDropEffects.Move, Drag(f, right, ResultsGrid.Data([order[19]]), Over));
        var line = Line(f).TranslatePoint(default, f.Window)!.Value;
        var end = In(columns * cell.Width, 0);
        Assert.InRange(line.X - end.X, -2, 2);
        Assert.InRange(line.Y - end.Y, -2, 2);
        Drag(f, right, ResultsGrid.Data([order[19]]), RawDragEventType.Drop);
        await f.UntilAsync(() => Ids(f)[columns] == order[19], "it behind the first row");

        // The margin left of the second row: before its first tile.
        Drag(f, In(-3, cell.Height * 1.5), ResultsGrid.Data([order[18]]), Release);
        await f.UntilAsync(() => Ids(f)[columns] == order[18], "it at the start of the second row");

        // The edge of a tile, where one row ends and the next begins.
        Drag(f, In(cell.Width * 1.2, cell.Height + 1), ResultsGrid.Data([order[17]]), Release);
        await f.UntilAsync(() => Ids(f)[columns + 1] == order[17], "it before the second tile of the second row");
        await f.SettledAsync();
        Assert.Equal(Ids(f), Stored(f, fate));
    }

    // Ticks of an edge scroll, ended by hand.
    private sealed class Ticks
    {
        private readonly List<(TaskCompletionSource Done, CancellationToken Ct)> _waits = [];

        public Task Delay(TimeSpan time, CancellationToken ct)
        {
            var done = new TaskCompletionSource();
            ct.Register(() => done.TrySetCanceled(ct));
            _waits.Add((done, ct));
            return done.Task;
        }

        public bool Running => _waits.Count > 0 && !_waits[^1].Ct.IsCancellationRequested;

        public void Tick()
        {
            Assert.True(Running, "nothing is scrolling");
            _waits[^1].Done.SetResult();
            Dispatcher.UIThread.RunJobs();
        }
    }

    // How far one tick scrolls with the tiles held at this point.
    private static double Step(FolderFixture f, ScrollViewer scroll, Ticks ticks, Point at, IDataTransfer data)
    {
        Drag(f, at, data, RawDragEventType.DragOver);
        var before = scroll.Offset.Y;
        ticks.Tick();
        f.Window.UpdateLayout();
        return scroll.Offset.Y - before;
    }

    [AvaloniaFact]
    public async Task Held_near_the_top_or_bottom_of_My_order_the_grid_scrolls_faster_nearer_the_edge()
    {
        var (f, _, order) = await OrderedAsync(files: 80, inside: 80);
        await using var _f = f;
        var ticks = new Ticks();
        Grid(f).EdgeScroll.Delay = ticks.Delay;
        var scroll = (ScrollViewer)Tiles(f).Scroll!;
        var data = ResultsGrid.Data([order[0]]);
        Point At_(double y) => scroll.TranslatePoint(new Point(scroll.Bounds.Width / 2, y), f.Window)!.Value;

        Drag(f, At_(scroll.Bounds.Height / 2), data, Over);
        Assert.False(ticks.Running);

        var slow = Step(f, scroll, ticks, At_(scroll.Bounds.Height - 40), data);
        var fast = Step(f, scroll, ticks, At_(scroll.Bounds.Height - 2), data);
        Assert.True(slow > 0 && fast > slow * 2, $"{slow} then {fast}");
        Assert.True(Step(f, scroll, ticks, At_(2), data) < 0);

        // It goes on while the pointer rests, and the line follows what is under it.
        Drag(f, At_(scroll.Bounds.Height - 2), data, RawDragEventType.DragOver);
        for (var i = 0; i < 40; i++) ticks.Tick();
        f.Window.UpdateLayout();
        Assert.True(scroll.Offset.Y > 500);
        Assert.True(Line(f).IsVisible);
        var line = Line(f).TranslatePoint(default, f.Window)!.Value;
        Assert.InRange(At_(scroll.Bounds.Height - 2).Y - line.Y, -1, Line(f).Bounds.Height + 1);
    }

    [AvaloniaFact]
    public async Task The_scrolling_stops_on_leaving_dropping_and_Escape()
    {
        var (f, _, order) = await OrderedAsync(files: 80, inside: 80);
        await using var _f = f;
        var ticks = new Ticks();
        Grid(f).EdgeScroll.Delay = ticks.Delay;
        var end = new TaskCompletionSource();
        IDataTransfer? data = null;
        Grid(f).StartDrag = (_, dragged) =>
        {
            data = dragged;
            return end.Task;
        };
        Pull(f, 0);
        var bottom = At(f, Tiles(f), y: 0.99);

        Drag(f, bottom, data!, Over);
        Assert.True(ticks.Running);
        Drag(f, At(f, f.Named<TextBox>("SearchText")), data!, RawDragEventType.DragOver);   // out of the grid
        Assert.False(ticks.Running);

        Drag(f, bottom, data!, Over);
        Assert.True(ticks.Running);
        end.SetResult();   // Escape
        await f.UntilAsync(() => !ticks.Running, "Escape to stop it");

        Drag(f, bottom, ResultsGrid.Data([order[0]]), Over);
        Assert.True(ticks.Running);
        Drag(f, bottom, ResultsGrid.Data([order[0]]), RawDragEventType.Drop);
        Assert.False(ticks.Running);
    }

    [AvaloniaFact]
    public async Task In_another_sort_nothing_scrolls()
    {
        await using var f = await FolderFixture.OpenAsync(80);
        await f.ShowsAsync(80);
        var ticks = new Ticks();
        Grid(f).EdgeScroll.Delay = ticks.Delay;
        Drag(f, At(f, Tiles(f), y: 0.99), ResultsGrid.Data([f.Files[0]]), Over);
        Assert.False(ticks.Running);
    }

    [AvaloniaFact]
    public async Task Tiles_held_near_the_edge_of_the_folder_tree_scroll_it()
    {
        await using var f = await FolderFixture.OpenAsync(2);
        for (var i = 0; i < 40; i++) await f.FolderAsync($"F{i:00}");
        var ticks = new Ticks();
        var tree = f.Window.GetVisualDescendants().OfType<FolderTree>().Single();
        tree.EdgeScroll.Delay = ticks.Delay;
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var scroll = f.Named<ScrollViewer>("SidebarScroll");
        var data = ResultsGrid.Data([f.Files[0]]);

        Drag(f, At(f, scroll, y: 0.99), data, Over);
        Assert.True(Step(f, scroll, ticks, At(f, scroll, y: 0.99), data) > 0);
        Assert.True(Step(f, scroll, ticks, At(f, scroll, y: 0.01), data) < 0);
        Drag(f, new Point(600, 400), data, RawDragEventType.DragOver);   // out of the tree
        Assert.False(ticks.Running);

        Drag(f, At(f, scroll, y: 0.99), data, Over);
        Assert.True(ticks.Running);
        Drag(f, At(f, scroll, y: 0.99), data, RawDragEventType.Drop);
        Assert.False(ticks.Running);
        await f.SettledAsync();
    }

    [AvaloniaFact]
    public async Task Tiles_held_over_the_smart_folders_near_the_edge_scroll_the_sidebar()
    {
        await using var f = await FolderFixture.OpenAsync(2);
        for (var i = 0; i < 40; i++)
        {
            await f.Host.Folders.SaveSmartAsync($"S{i:00}", new SmartSearch("x", LibraryView.All, SortOrder.Default), TestContext.Current.CancellationToken);
        }

        var ticks = new Ticks();
        var tree = f.Window.GetVisualDescendants().OfType<FolderTree>().Single();
        tree.EdgeScroll.Delay = ticks.Delay;
        var scroll = f.Named<ScrollViewer>("SidebarScroll");
        await f.UntilAsync(() => scroll.Extent.Height > scroll.Viewport.Height * 1.5, "the smart folders");
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var data = ResultsGrid.Data([f.Files[0]]);
        var bottom = At(f, scroll, y: 0.99);
        var smart = f.Window.GetVisualDescendants().OfType<SmartFolders>().Single();
        Assert.True(new Rect(smart.Bounds.Size).Contains(f.Window.TranslatePoint(bottom, smart)!.Value), "the point is over the smart folders");

        Drag(f, bottom, data, Over);
        Assert.True(Step(f, scroll, ticks, bottom, data) > 0);
        Drag(f, new Point(600, 400), data, RawDragEventType.DragOver);   // out of the sidebar
        Assert.False(ticks.Running);

        Drag(f, bottom, data, Over);
        Assert.True(ticks.Running);
        Drag(f, bottom, data, RawDragEventType.Drop);
        Assert.False(ticks.Running);
        await f.SettledAsync();
    }

    [AvaloniaFact]
    public async Task Moving_keeps_the_scroll_place()
    {
        var (f, _, order) = await OrderedAsync(files: 80, inside: 80);
        await using var _f = f;
        var scroll = (ScrollViewer)Tiles(f).Scroll!;
        scroll.Offset = new Vector(0, 600);
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var before = scroll.Offset.Y;
        Assert.True(before > 100);
        var index = Enumerable.Range(0, 80).First(i => Tiles(f).ContainerFromIndex(i) is { } c && At(f, c).Y > At(f, Tiles(f), y: 0.3).Y);
        Drag(f, At(f, Tile(f, index), 0.2), ResultsGrid.Data([order[79]]), Release);
        await f.UntilAsync(() => f.Page.Grid!.Items.IdAt(index) == order[79], "the move");
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(before, scroll.Offset.Y);
    }

    [AvaloniaFact]
    public async Task Another_sort_is_no_place_to_drop_tiles()
    {
        await using var f = await FolderFixture.OpenAsync();
        var fate = await f.FolderAsync("Fate");
        await f.PutAsync(fate, f.Files[..3]);
        await f.OpenFolderAsync("Fate", 3);
        var ids = Ids(f);
        var data = ResultsGrid.Data([ids[2]]);
        Assert.Equal(DragDropEffects.None, Drag(f, At(f, Tile(f, 0), 0.2), data, Over));
        Assert.False(Line(f).IsVisible);
        Assert.Equal(DragDropEffects.None, Drag(f, At(f, Tile(f, 0), 0.2), data, Release));
        await f.SettledAsync();
        Assert.Equal(f.Files[..3], Stored(f, fate));
        Assert.Empty(f.Toasts.Shown);
    }

    [AvaloniaFact]
    public async Task Tiles_dropped_on_the_import_area_do_nothing_and_files_still_import()
    {
        var (f, _, order) = await OrderedAsync();
        await using var _f = f;
        var highlight = f.Named<Border>("DropHighlight");
        var search = At(f, f.Named<TextBox>("SearchText"));
        var inspector = At(f, f.Named<Border>("Inspector"));
        foreach (var point in new[] { search, inspector })
        {
            Assert.Equal(DragDropEffects.None, Drag(f, point, ResultsGrid.Data([order[0]]), Release));
            Assert.False(highlight.IsVisible);
        }

        Assert.Empty(f.Dialogs.ImportDialogs);

        // A file from Explorer over a tile is still an import, not a move.
        var path = Path.GetTempFileName();
        try
        {
            var files = new DataTransfer();
            files.Add(DataTransferItem.CreateFile(await f.Window.StorageProvider.TryGetFileFromPathAsync(new Uri(path))));
            f.Window.DragDrop(At(f, Tile(f, 0)), RawDragEventType.DragEnter, files, DragDropEffects.Copy);
            f.Window.DragDrop(At(f, Tile(f, 0)), RawDragEventType.DragOver, files, DragDropEffects.Copy);
            Dispatcher.UIThread.RunJobs();
            Assert.True(highlight.IsVisible);
            Assert.False(Line(f).IsVisible);
            Assert.False(Label(f).IsVisible);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public async Task The_label_and_the_line_go_when_the_drag_ends_without_a_drop()
    {
        var (f, _, order) = await OrderedAsync();
        await using var _f = f;
        var end = new TaskCompletionSource();
        IDataTransfer? data = null;
        Grid(f).StartDrag = (_, dragged) =>
        {
            data = dragged;
            return end.Task;
        };
        Pull(f, 0);
        Drag(f, At(f, Tile(f, 2), 0.2), data!, Over);
        Assert.True(Label(f).IsVisible);
        Assert.Equal("1 file", LabelText(f));
        Assert.True(Line(f).IsVisible);
        end.SetResult();   // Escape
        await f.UntilAsync(() => !Label(f).IsVisible && !Line(f).IsVisible, "the marks to go");
    }

    [AvaloniaFact]
    public async Task Shift_Del_in_My_order_leaves_the_rest_in_order()
    {
        var (f, fate, order) = await OrderedAsync();
        await using var _f = f;
        Click(f, 1);
        f.Press(Key.Delete, PhysicalKey.Delete, RawInputModifiers.Shift);
        await f.SettledAsync();
        long[] left = [order[0], order[2], order[3], order[4]];
        await f.UntilAsync(() => Ids(f).SequenceEqual(left), "the rest");
        Assert.Equal(left, Stored(f, fate));
        Assert.Empty(Selected(f));   // a second Shift+Del must not take the next file

        f.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await f.UntilAsync(() => Ids(f).SequenceEqual(order), "the order of before");
    }

    [AvaloniaTheory]
    [InlineData(false, 0)]
    [InlineData(true, 3)]
    public async Task A_change_too_large_to_undo_is_asked_about(bool go, int added)
    {
        await using var f = await FolderFixture.OpenAsync();
        var fate = await f.FolderAsync("Fate");
        var edits = new FolderEdits(f.Host, f.Page.Ui, new UndoHistory(maxBytes: 100));
        f.Dialogs.ConfirmAnswer = go;
        await edits.AddFilesAsync(fate, f.Files[..3]);
        Assert.Equal(Strings.TagsUndoTooLargeMessage, Assert.Single(f.Dialogs.Confirms).Message);
        Assert.Equal((true, true), (f.Dialogs.LastCancelByDefault, f.Dialogs.LastDanger));
        Assert.Equal(added, f.Query("SELECT count(*) FROM folder_files"));
        await edits.CloseAsync();
    }
}
