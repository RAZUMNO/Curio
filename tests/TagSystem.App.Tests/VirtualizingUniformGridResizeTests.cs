using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;

namespace TagSystem.App.Tests;

/// <summary>
/// Resizing the window changes the grid's columns and (because tiles stretch to fill each
/// row) its row height, so the same pixel offset points at different items. The grid keeps
/// the first tile of the top visible row where it was, scrolled past by the same fraction of
/// a row, instead of jumping to whatever row now sits at the old offset.
/// </summary>
public class VirtualizingUniformGridResizeTests
{
    private const int ItemCount = 10_000;

    [AvaloniaFact]
    public void Narrowing_the_window_keeps_the_top_row_in_place()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(grid.Scroll.Extent.Height - grid.Scroll.Viewport.Height - 2000);   // near the end
        var (anchor, fraction) = TopRow(grid);

        Resize(grid, 400);

        Assert.Equal(2, grid.Panel.Columns);
        AssertTopRow(grid, anchor, fraction);
    }

    [AvaloniaFact]
    public void Widening_the_window_keeps_the_top_row_in_place()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray(), width: 400);
        grid.ScrollTo((grid.Scroll.Extent.Height / 2) + 77);
        var (anchor, fraction) = TopRow(grid);

        Resize(grid, 1280);

        Assert.Equal(7, grid.Panel.Columns);
        AssertTopRow(grid, anchor, fraction);
    }

    [AvaloniaFact]
    public void Stretching_tiles_without_a_column_change_keeps_the_top_row_in_place()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo((grid.Scroll.Extent.Height / 2) + 77);
        var (anchor, fraction) = TopRow(grid);
        var columns = grid.Panel.Columns;
        var cellHeight = grid.Panel.CellSize.Height;

        Resize(grid, 1240);                                         // still 7 columns, smaller tiles

        Assert.Equal(columns, grid.Panel.Columns);
        Assert.NotEqual(cellHeight, grid.Panel.CellSize.Height);
        AssertTopRow(grid, anchor, fraction);
    }

    [AvaloniaFact]
    public void Resizing_at_the_top_stays_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());

        Resize(grid, 400);

        Assert.Equal(0, grid.Scroll.Offset.Y);
        AssertTopRow(grid, 0, 0);
    }

    [AvaloniaFact]
    public void Widening_at_the_bottom_stays_at_the_bottom()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray(), width: 400);
        grid.ScrollTo(grid.Scroll.Extent.Height);

        Resize(grid, 1280);

        Assert.Equal(grid.Scroll.Extent.Height - grid.Scroll.Viewport.Height, grid.Scroll.Offset.Y, 0.5);
        FileGrid.AssertOnScreen(grid.Scroll, grid.List.ContainerFromIndex(ItemCount - 1)!);
    }

    [AvaloniaFact]
    public void Inserting_items_while_a_resize_is_pending_keeps_the_same_item_at_the_top()
    {
        var items = new ObservableCollection<int>(Enumerable.Range(0, ItemCount));
        var grid = FileGrid.Show(items);
        grid.ScrollTo(grid.Scroll.Extent.Height - grid.Scroll.Viewport.Height - 2000);
        var (anchor, fraction) = TopRow(grid);

        // Setting the size from code: the first layout pass measures at the new width but
        // still arranges at the old one, so the grid holds its anchor until the platform resize.
        grid.Window.Width = 400;
        grid.Window.UpdateLayout();
        items.Insert(0, -1);
        items.Insert(0, -2);
        items.Insert(0, -3);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(anchor, grid.List.ContainerFromIndex(anchor + 3)?.DataContext);
        AssertTopRow(grid, anchor + 3, fraction);
    }

    private static void Resize(FileGrid grid, double width)
    {
        grid.Window.Width = width;
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// The first tile of the top visible row (the smallest realized index whose bottom edge is
    /// below the viewport's top) and how far the viewport has scrolled past that row's top,
    /// as a fraction of the row height.
    /// </summary>
    private static (int Index, double Fraction) TopRow(FileGrid grid)
    {
        var cellHeight = grid.Panel.CellSize.Height;
        var index = grid.Panel.Children
            .Where(tile => tile.IsVisible && TopOf(grid, tile) > -cellHeight + 0.5)
            .Min(grid.List.IndexFromContainer);
        Assert.Equal(0, index % grid.Panel.Columns);
        return (index, -TopOf(grid, grid.List.ContainerFromIndex(index)!) / cellHeight);
    }

    private static void AssertTopRow(FileGrid grid, int anchor, double fraction)
    {
        var tile = grid.List.ContainerFromIndex(anchor);
        Assert.True(tile is { IsVisible: true }, $"tile {anchor} is not realized after the resize");
        var expected = -fraction * grid.Panel.CellSize.Height;
        Assert.Equal(expected, TopOf(grid, tile!), 1.0);
    }

    private static double TopOf(FileGrid grid, Visual tile) => tile.TranslatePoint(default, grid.Scroll)!.Value.Y;
}
