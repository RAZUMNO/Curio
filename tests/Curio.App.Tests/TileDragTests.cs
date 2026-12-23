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
        Assert.Equal(added, f.Query("SELECT count(*) FROM folder_files"));
        await edits.CloseAsync();
    }
}
