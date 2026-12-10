using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using TagSystem.App.ViewModels;
using TagSystem.App.Views;
using Xunit;

namespace TagSystem.App.Tests;

/// <summary>
/// Resizing the window changes the grid's columns and (because tiles stretch to fill each
/// row) its row height, so the same pixel offset points at different items. The grid keeps
/// the user's place instead. At the top it stays at the top. With the last row fully visible
/// it stays at the very end. Otherwise the top-left tile, the first tile of the first row
/// with at least half its height on screen, has its row at the top of the viewport.
/// </summary>
public class VirtualizingUniformGridResizeTests
{
    private const int ItemCount = 10_000;

    [AvaloniaFact]
    public void Narrowing_the_window_keeps_the_top_left_tile_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(MaxOffset(grid) - 2000);                      // near the end
        var tile = TopLeft(grid);

        Resize(grid, 400);

        Assert.Equal(2, grid.Panel.Columns);
        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Widening_the_window_keeps_the_top_left_tile_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray(), width: 400);
        grid.ScrollTo((grid.Scroll.Extent.Height / 2) + 77);
        var tile = TopLeft(grid);

        Resize(grid, 1280);

        Assert.Equal(7, grid.Panel.Columns);
        AssertRowAtTop(grid, tile);
    }

    [AvaloniaTheory]
    [InlineData(0.49, 0)]
    [InlineData(0.51, 1)]
    public void The_top_left_tile_is_in_the_first_row_at_least_half_on_screen(double scrolledPast, int rowsDown)
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        const int row = 500;
        grid.ScrollTo((row + scrolledPast) * grid.Panel.CellSize.Height);
        var tile = (row + rowsDown) * grid.Panel.Columns;
        Assert.Equal(tile, TopLeft(grid));

        Resize(grid, 400);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Stretching_tiles_without_a_column_change_keeps_the_top_left_tile_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo((grid.Scroll.Extent.Height / 2) + 77);
        var tile = TopLeft(grid);
        var columns = grid.Panel.Columns;
        var cellHeight = grid.Panel.CellSize.Height;

        Resize(grid, 1240);                                         // still 7 columns, smaller tiles

        Assert.Equal(columns, grid.Panel.Columns);
        Assert.NotEqual(cellHeight, grid.Panel.CellSize.Height);
        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Changing_the_tile_size_keeps_the_top_left_tile_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo((grid.Scroll.Extent.Height / 2) + 77);
        var tile = TopLeft(grid);
        var columns = grid.Panel.Columns;

        grid.Panel.ItemWidth = 120;                                 // as a later Ctrl+wheel zoom would
        grid.Panel.ItemHeight = 120;
        Dispatcher.UIThread.RunJobs();

        Assert.NotEqual(columns, grid.Panel.Columns);
        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Resizing_at_the_top_stays_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());

        Resize(grid, 400);

        Assert.Equal(0, grid.Scroll.Offset.Y);
        AssertRowAtTop(grid, 0);
    }

    [AvaloniaFact]
    public void Narrowing_a_list_that_fits_stays_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, 20).ToArray());   // 3 rows of 7: at the top and at the end at once

        Resize(grid, 700);                                          // 5 rows of 4 no longer fit

        Assert.True(MaxOffset(grid) > 1, "the list should no longer fit");
        Assert.Equal(0, grid.Scroll.Offset.Y);
        AssertRowAtTop(grid, 0);
    }

    [AvaloniaFact]
    public void Narrowing_at_the_end_stays_at_the_end()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(MaxOffset(grid));

        Resize(grid, 400);

        AssertAtEnd(grid);
    }

    [AvaloniaFact]
    public void Widening_at_the_end_stays_at_the_end()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray(), width: 400);
        grid.ScrollTo(MaxOffset(grid));

        Resize(grid, 1280);

        AssertAtEnd(grid);
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void Dragging_the_window_edge_keeps_the_top_left_tile_at_the_top(double scaling)
    {
        var grid = ShowScaled(ItemCount, scaling);
        grid.ScrollTo(MaxOffset(grid) - 2000);
        var tile = TopLeft(grid);

        foreach (var width in DragWidths())
        {
            Resize(grid, width);
            AssertRowAtTop(grid, tile);
        }

        Assert.Equal(tile, TopLeft(grid));                          // back at 1280 px: the original top row
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void Dragging_the_window_edge_at_the_end_stays_at_the_end(double scaling)
    {
        var grid = ShowScaled(ItemCount, scaling);
        grid.ScrollTo(MaxOffset(grid));

        foreach (var width in DragWidths())
        {
            Resize(grid, width);
            AssertAtEnd(grid);
        }
    }

    /// <summary>
    /// In the main window at 175% the grid's column is a fraction of a device pixel wider in
    /// measure than layout rounding makes it in arrange, and two window widths a pixel apart
    /// can round to the same arranged width. Avalonia then measures the grid at the new width
    /// but arranges nothing, so the ScrollViewer would keep the old extent and the end would
    /// stop short of the last row. The window sizes are whole device pixels, as on Windows.
    /// </summary>
    [AvaloniaFact]
    public void Resizing_the_main_window_at_the_end_at_175_percent_stays_at_the_end()
    {
        const double scaling = 1.75;
        var window = new MainWindow { DataContext = new MainWindowViewModel(ItemCount) };
        window.Show();
        window.SetRenderScaling(scaling);
        Dispatcher.UIThread.RunJobs();
        var grid = new FileGrid(window, window.FindControl<ListBox>("FileGrid")!, null);
        Resize(grid, 1824 / scaling);
        grid.ScrollTo(MaxOffset(grid));

        Resize(grid, 1823 / scaling);

        AssertAtEnd(grid);
        window.Close();
    }

    [AvaloniaFact]
    public void A_row_aligned_with_the_viewport_top_stays_the_top_row()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        var row = 1000;
        grid.ScrollTo(Math.Floor(row * grid.Panel.CellSize.Height));   // a sliver under a pixel of the row above shows
        var tile = TopLeft(grid);
        Assert.Equal(row * grid.Panel.Columns, tile);

        Resize(grid, 400);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Two_resizes_before_the_first_is_laid_out_keep_the_top_left_tile_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo((grid.Scroll.Extent.Height / 2) + 77);
        var tile = TopLeft(grid);

        grid.ResizeLikeUser(900);
        grid.ResizeLikeUser(400);
        Dispatcher.UIThread.RunJobs();

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Inserting_items_while_a_resize_is_pending_keeps_the_same_tile_at_the_top()
    {
        var items = new ObservableCollection<int>(Enumerable.Range(0, ItemCount));
        var grid = FileGrid.Show(items);
        grid.ScrollTo(MaxOffset(grid) - 2000);
        var tile = TopLeft(grid);

        // Setting the size from code: the first layout pass measures at the new width but
        // still arranges at the old one, so the grid holds its place until the platform resize.
        grid.Window.Width = 400;
        grid.Window.UpdateLayout();
        items.Insert(0, -1);
        items.Insert(0, -2);
        items.Insert(0, -3);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(tile, grid.List.ContainerFromIndex(tile + 3)?.DataContext);
        AssertRowAtTop(grid, tile + 3);
    }

    [AvaloniaFact]
    public void Removing_the_top_left_tile_while_a_resize_is_pending_keeps_the_place()
    {
        var items = new ObservableCollection<int>(Enumerable.Range(0, ItemCount));
        var grid = FileGrid.Show(items);
        grid.ScrollTo(MaxOffset(grid) - 2000);
        var tile = TopLeft(grid);

        grid.Window.Width = 400;
        grid.Window.UpdateLayout();
        items.RemoveAt(tile);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(tile + 1, grid.List.ContainerFromIndex(tile)?.DataContext);
        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Scroll_into_view_during_a_pending_resize_wins_over_the_kept_place()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(MaxOffset(grid) - 2000);

        grid.Window.Width = 400;                                    // from code: the place waits for the platform resize
        grid.Window.UpdateLayout();
        grid.List.ScrollIntoView(100);
        Dispatcher.UIThread.RunJobs();

        FileGrid.AssertOnScreen(grid.Scroll, grid.List.ContainerFromIndex(100)!);
    }

    private static void Resize(FileGrid grid, double width)
    {
        grid.ResizeLikeUser(width);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>A slow drag of the window edge, one layout pass per 10 px step: 1270 → 400 → 1280.</summary>
    private static IEnumerable<int> DragWidths()
    {
        for (var width = 1270; width >= 400; width -= 10)
        {
            yield return width;
        }

        for (var width = 410; width <= 1280; width += 10)
        {
            yield return width;
        }
    }

    private static FileGrid ShowScaled(int count, double scaling)
    {
        var grid = FileGrid.Show(Enumerable.Range(0, count).ToArray());
        grid.Window.SetRenderScaling(scaling);
        Dispatcher.UIThread.RunJobs();
        return grid;
    }

    private static double MaxOffset(FileGrid grid) => grid.Scroll.Extent.Height - grid.Scroll.Viewport.Height;

    /// <summary>
    /// The top-left tile as the user sees it: the first tile of the first row with at least
    /// half its height on screen, from the realized tiles' arranged positions.
    /// </summary>
    private static int TopLeft(FileGrid grid)
    {
        var index = grid.Panel.Children
            .Where(tile => tile.IsVisible && TopOf(grid, tile) + (tile.Bounds.Height / 2) >= 0)
            .Min(grid.List.IndexFromContainer);
        Assert.Equal(0, index % grid.Panel.Columns);
        return index;
    }

    /// <summary>Asserts that the row of the tile at <paramref name="index"/> sits at the top of the viewport.</summary>
    private static void AssertRowAtTop(FileGrid grid, int index)
    {
        var tile = grid.List.ContainerFromIndex(index);
        Assert.True(tile is { IsVisible: true }, $"tile {index} is not realized after the resize");
        Assert.Equal(0d, TopOf(grid, tile!), 1.0);
    }

    /// <summary>Asserts that the view is at the very end: the largest offset, with the last tile on screen.</summary>
    private static void AssertAtEnd(FileGrid grid)
    {
        Assert.Equal(MaxOffset(grid), grid.Scroll.Offset.Y, 0.5);
        FileGrid.AssertOnScreen(grid.Scroll, grid.List.ContainerFromIndex(grid.List.ItemCount - 1)!);
    }

    private static double TopOf(FileGrid grid, Visual tile) => tile.TranslatePoint(default, grid.Scroll)!.Value.Y;
}
