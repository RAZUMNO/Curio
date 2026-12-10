using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Headless;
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

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void Dragging_the_window_edge_keeps_the_original_top_row_in_place(double scaling)
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.Window.SetRenderScaling(scaling);
        Dispatcher.UIThread.RunJobs();
        grid.ScrollTo(grid.Scroll.Extent.Height - grid.Scroll.Viewport.Height - 2000);
        var (anchor, fraction) = TopRow(grid);
        var offset = grid.Scroll.Offset.Y;

        for (var width = 1270; width >= 400; width -= 10)        // one layout pass per step
        {
            Resize(grid, width);
        }

        AssertTopRow(grid, anchor, fraction);

        for (var width = 410; width <= 1280; width += 10)
        {
            Resize(grid, width);
        }

        AssertTopRow(grid, anchor, fraction);
        Assert.Equal(offset, grid.Scroll.Offset.Y, 1.0);
    }

    [AvaloniaFact]
    public void Narrowing_after_a_widening_that_reached_the_top_stays_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, 20).ToArray(), width: 400);
        grid.ScrollTo(600);

        Resize(grid, 1280);                                         // all 20 items fit: the offset clamps to 0
        Assert.Equal(0, grid.Scroll.Offset.Y);
        Resize(grid, 700);

        Assert.Equal(0, grid.Scroll.Offset.Y);
        AssertTopRow(grid, 0, 0);
    }

    [AvaloniaFact]
    public void Narrowing_after_a_widening_that_reached_the_bottom_keeps_the_new_top_row_in_place()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray(), width: 400);
        grid.ScrollTo(grid.Scroll.Extent.Height - grid.Scroll.Viewport.Height - 500);

        Resize(grid, 1280);                                         // the old top row cannot reach the top: clamps at the bottom
        Assert.Equal(grid.Scroll.Extent.Height - grid.Scroll.Viewport.Height, grid.Scroll.Offset.Y, 0.5);
        var (anchor, fraction) = TopRow(grid);
        Resize(grid, 700);

        AssertTopRow(grid, anchor, fraction);
    }

    [AvaloniaFact]
    public void A_row_aligned_with_the_viewport_top_stays_the_top_row()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        var row = 1000;
        grid.ScrollTo(Math.Floor(row * grid.Panel.CellSize.Height));   // a sliver under a pixel of the row above shows
        var (anchor, fraction) = TopRow(grid);
        Assert.Equal(row * grid.Panel.Columns, anchor);

        Resize(grid, 400);

        AssertTopRow(grid, anchor, fraction);
    }

    [AvaloniaFact]
    public void Two_resizes_before_the_first_is_laid_out_keep_the_top_row_in_place()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo((grid.Scroll.Extent.Height / 2) + 77);
        var (anchor, fraction) = TopRow(grid);

        grid.ResizeLikeUser(900);
        grid.ResizeLikeUser(400);
        Dispatcher.UIThread.RunJobs();

        AssertTopRow(grid, anchor, fraction);
    }

    [AvaloniaFact]
    public void Scroll_into_view_during_a_pending_resize_wins_over_the_anchor()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(grid.Scroll.Extent.Height - grid.Scroll.Viewport.Height - 2000);

        grid.Window.Width = 400;                                    // from code: the anchor waits for the platform resize
        grid.Window.UpdateLayout();
        grid.List.ScrollIntoView(100);
        Dispatcher.UIThread.RunJobs();

        FileGrid.AssertOnScreen(grid.Scroll, grid.List.ContainerFromIndex(100)!);
    }

    [AvaloniaFact]
    public void Removing_the_anchor_item_while_a_resize_is_pending_keeps_the_place()
    {
        var items = new ObservableCollection<int>(Enumerable.Range(0, ItemCount));
        var grid = FileGrid.Show(items);
        grid.ScrollTo(grid.Scroll.Extent.Height - grid.Scroll.Viewport.Height - 2000);
        var (anchor, fraction) = TopRow(grid);

        grid.Window.Width = 400;
        grid.Window.UpdateLayout();
        items.RemoveAt(anchor);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(anchor + 1, grid.List.ContainerFromIndex(anchor)?.DataContext);
        AssertTopRow(grid, anchor, fraction);
    }

    private static void Resize(FileGrid grid, double width)
    {
        grid.ResizeLikeUser(width);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// The first tile of the top visible row (the smallest realized index whose bottom edge is
    /// more than a pixel below the viewport's top: layout rounding can leave a sliver of the
    /// row above that nobody sees) and how far the viewport has scrolled past that row's top,
    /// as a fraction of the row height.
    /// </summary>
    private static (int Index, double Fraction) TopRow(FileGrid grid)
    {
        var cellHeight = grid.Panel.CellSize.Height;
        var index = grid.Panel.Children
            .Where(tile => tile.IsVisible && TopOf(grid, tile) + tile.Bounds.Height > 1)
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
