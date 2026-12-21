using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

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

    /// <summary>The demo window: the library page with N placeholder tiles and no library (Task 12's demo mode).</summary>
    private static MainWindow DemoWindow(int demoItems)
    {
        var ui = new UiContext(new ImmediateUiDispatcher(), new FakeDialogService(), new RecordingToastService(),
            new InMemorySettingsStore());
        var shell = new ShellViewModel(ui, new NoHostFactory());
        shell.StartDemo(demoItems);
        var window = new MainWindow();
        window.Bind(shell, new ToastHostViewModel(new FakeToastService()));
        return window;
    }

    /// <summary>Never opens a library.</summary>
    private sealed class NoHostFactory : ILibraryHostFactory
    {
        public Task<Curio.App.Services.LibraryHost> OpenAsync(Curio.App.Services.HostOpenRequest request,
            IProgress<Curio.App.Services.OpenStage> progress, CancellationToken ct) => throw new NotSupportedException();
    }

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
        var painted = CheckEachPaintedStep(grid, () => AssertRowAtTop(grid, tile));

        foreach (var width in DragWidths())
        {
            Resize(grid, width);
            AssertRowAtTop(grid, tile);
        }

        Assert.Equal(tile, TopLeft(grid));                          // back at 1280 px: the original top row
        painted.AssertAllShowedThePlace(DragWidths().Count());
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void Dragging_the_window_edge_at_the_end_stays_at_the_end(double scaling)
    {
        var grid = ShowScaled(ItemCount, scaling);
        grid.ScrollTo(MaxOffset(grid));
        var painted = CheckEachPaintedStep(grid, () => AssertAtEnd(grid));

        foreach (var width in DragWidths())
        {
            Resize(grid, width);
            AssertAtEnd(grid);
        }

        painted.AssertAllShowedThePlace(DragWidths().Count());
    }

    /// <summary>
    /// In the main window at 175% the grid's column is a fraction of a device pixel wider in
    /// measure than layout rounding makes it in arrange, and two window widths a pixel apart
    /// can round to the same arranged width. Avalonia then measures the grid at the new width
    /// but arranges nothing, so the ScrollViewer would keep the old extent and the end would
    /// stop short of the last row. The window sizes are whole device pixels, as on Windows.
    ///
    /// Task 12's library page puts the grid 921 device pixels in from the window's left edge at
    /// 175% (sidebar 385, splitter 11, right pane 525, all rounded to whole device pixels), so
    /// the grid's arranged width follows the window one device pixel at a time and the arranged
    /// width never collides: 1831 px is the narrowest window with three columns and 1830 px the
    /// widest with two. The resize below is the column change at 175% in the real layout.
    /// </summary>
    [AvaloniaFact]
    public void Resizing_the_main_window_at_the_end_at_175_percent_stays_at_the_end()
    {
        const double scaling = 1.75;
        var window = DemoWindow(ItemCount);
        window.Show();
        window.SetRenderScaling(scaling);
        Dispatcher.UIThread.RunJobs();
        var grid = new FileGrid(window, TestTree.Named<ListBox>(window, "FileGrid"), null);
        Resize(grid, 1831 / scaling);
        grid.ScrollTo(MaxOffset(grid));
        var viewportWidth = grid.Scroll.Viewport.Width;
        Assert.Equal(3, grid.Panel.Columns);
        var painted = CheckEachPaintedStep(grid, () => AssertAtEnd(grid));

        Resize(grid, 1830 / scaling);

        // The columns changed, and with them the arranged width by a single device pixel.
        Assert.Equal(2, grid.Panel.Columns);
        Assert.Equal(viewportWidth - 1 / scaling, grid.Scroll.Viewport.Width, 0.001);
        AssertAtEnd(grid);
        painted.AssertAllShowedThePlace(1);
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

    [AvaloniaFact]
    public void Narrowing_after_a_widening_that_reached_the_top_returns_to_the_top_left_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, 20).ToArray(), width: 400);
        grid.ScrollTo(800);                                         // 2 columns: tile 8, which is in row 1 at 7 columns
        var tile = TopLeft(grid);
        Assert.Equal(8, tile);

        Resize(grid, 1280);                                         // all 20 items fit: the view must show the top
        Assert.Equal(0, grid.Scroll.Offset.Y);
        Resize(grid, 400);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Narrowing_after_a_widening_that_reached_the_end_returns_to_the_top_left_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray(), width: 400);
        grid.ScrollTo(MaxOffset(grid) - 500);
        var tile = TopLeft(grid);

        Resize(grid, 1280);                                         // the tile's row cannot reach the top: the view stops at the end
        AssertAtEnd(grid);
        Resize(grid, 400);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Scrolling_after_a_resize_picks_a_new_top_left_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo((grid.Scroll.Extent.Height / 2) + 77);
        Resize(grid, 900);
        grid.ScrollTo(grid.Scroll.Offset.Y + 3000);
        var tile = TopLeft(grid);

        Resize(grid, 400);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Scrolling_away_and_back_to_the_end_after_a_resize_forgets_the_remembered_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray(), width: 400);
        grid.ScrollTo(MaxOffset(grid) - 500);
        Resize(grid, 1280);                                         // stops at the end, remembering the tile
        AssertAtEnd(grid);

        grid.ScrollTo(MaxOffset(grid) - 300);
        grid.ScrollTo(MaxOffset(grid));                             // back at the recorded top, through a real scroll
        Resize(grid, 400);

        AssertAtEnd(grid);
    }

    [AvaloniaFact]
    public void Scroll_into_view_that_does_not_scroll_forgets_the_remembered_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray(), width: 400);
        grid.ScrollTo(MaxOffset(grid) - 500);
        Resize(grid, 1280);                                         // stops at the end, remembering the tile
        AssertAtEnd(grid);
        var offset = grid.Scroll.Offset.Y;

        grid.List.ScrollIntoView(ItemCount - 1);                    // already fully on screen
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(offset, grid.Scroll.Offset.Y);                 // precondition: the view did not move
        Resize(grid, 400);

        AssertAtEnd(grid);
    }

    [AvaloniaFact]
    public void Appending_items_between_resizes_keeps_the_top_left_tile()
    {
        var items = new ObservableCollection<int>(Enumerable.Range(0, ItemCount));
        var grid = FileGrid.Show(items);
        grid.ScrollTo(701.25 * grid.Panel.CellSize.Height);
        var tile = TopLeft(grid);
        Assert.Equal(4907, tile);

        Resize(grid, 900);                                          // 5 columns: tile 4907 shares a row with 4905
        items.Add(-1);                                              // e.g. a download arriving during the drag
        Dispatcher.UIThread.RunJobs();
        Resize(grid, 1280);

        AssertRowAtTop(grid, tile);
        Assert.Equal(tile, TopLeft(grid));
    }

    [AvaloniaFact]
    public void Inserting_items_before_the_top_left_tile_between_resizes_picks_a_new_one()
    {
        var items = new ObservableCollection<int>(Enumerable.Range(0, ItemCount));
        var grid = FileGrid.Show(items);
        grid.ScrollTo(701.25 * grid.Panel.CellSize.Height);         // tile 4907
        Resize(grid, 900);                                          // tile 4907 shares a row with 4905
        for (var i = 0; i < 10; i++)
        {
            items.Insert(0, -1 - i);                                // e.g. newest-first downloads: every tile moves along
        }

        Dispatcher.UIThread.RunJobs();
        var tile = TopLeft(grid);

        Resize(grid, 400);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Replacing_the_items_between_resizes_picks_a_new_top_left_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(701.25 * grid.Panel.CellSize.Height);         // tile 4907
        Resize(grid, 900);                                          // tile 4907 shares a row with 4905
        var offset = grid.Scroll.Offset.Y;
        grid.List.ItemsSource = Enumerable.Range(0, ItemCount).Select(i => -i).ToArray();   // a new search: arrives as Remove + Add, which removes the tile
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(offset, grid.Scroll.Offset.Y, 1.0);
        var tile = TopLeft(grid);

        Resize(grid, 1280);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Appending_items_at_the_end_between_resizes_goes_to_the_new_end()
    {
        var items = new ObservableCollection<int>(Enumerable.Range(0, ItemCount));
        var grid = FileGrid.Show(items);
        grid.ScrollTo(MaxOffset(grid));
        Resize(grid, 900);
        for (var i = 0; i < 20; i++)
        {
            items.Add(ItemCount + i);                               // below the view: the last row is no longer visible
        }

        Dispatcher.UIThread.RunJobs();
        Resize(grid, 400);

        AssertAtEnd(grid);
    }

    [AvaloniaFact]
    public void A_reset_that_brings_more_items_forgets_a_remembered_end()
    {
        var items = new ResettableList(Enumerable.Range(0, ItemCount));
        var grid = FileGrid.Show(items);
        grid.ScrollTo(MaxOffset(grid));
        Resize(grid, 900);                                          // remembers the end
        var offset = grid.Scroll.Offset.Y;

        items.ResetTo(Enumerable.Range(0, ItemCount + 100));        // one real Reset, 100 more items below the view
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(offset, grid.Scroll.Offset.Y, 1.0);            // precondition: no longer at the end
        var tile = TopLeft(grid);

        Resize(grid, 400);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void A_reset_while_a_resize_is_pending_cancels_a_pending_end()
    {
        var items = new ResettableList(Enumerable.Range(0, ItemCount));
        var grid = FileGrid.Show(items);
        grid.ScrollTo(MaxOffset(grid));
        AssertAtEnd(grid);                                          // precondition: the resize decides "end"

        grid.Window.Width = 400;
        grid.Window.UpdateLayout();                                 // the resize is now pending, at the end
        items.ResetTo(Enumerable.Range(0, ItemCount + 100));        // 100 more items below: the end moved
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(400, grid.Window.ClientSize.Width);            // precondition: the resize landed,
        Assert.Equal(400 - 16, grid.Panel.Bounds.Width);            // arranged at the new width, so a kept end would have applied
        Assert.True(grid.Scroll.Offset.Y < MaxOffset(grid) - 1.0, "the pending end was applied after a Reset");
    }

    private sealed class ResettableList(IEnumerable<int> initial) : List<int>(initial), INotifyCollectionChanged, IList
    {
        public event NotifyCollectionChangedEventHandler? CollectionChanged;

        public void ResetTo(IEnumerable<int> items)
        {
            Clear();
            AddRange(items);
            CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    [AvaloniaTheory]
    [InlineData(500)]
    [InlineData(1000)]
    public void Changing_the_height_at_the_end_stays_at_the_end(double height)
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(MaxOffset(grid));
        var painted = CheckEachPaintedStep(grid, () => AssertAtEnd(grid));

        Resize(grid, 1280, height);

        AssertAtEnd(grid);
        painted.AssertAllShowedThePlace(1);
    }

    [AvaloniaTheory]
    [InlineData(500)]
    [InlineData(1000)]
    public void Changing_the_height_mid_list_moves_nothing(double height)
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(500.3 * grid.Panel.CellSize.Height);          // the top row partly scrolled past: no snap
        var offset = grid.Scroll.Offset.Y;

        Resize(grid, 1280, height);

        Assert.Equal(offset, grid.Scroll.Offset.Y, 0.5);
    }

    [AvaloniaFact]
    public void Shrinking_the_height_after_a_resize_that_stopped_at_the_end_brings_back_the_top_left_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray(), width: 400);
        grid.ScrollTo(MaxOffset(grid) - 500);
        var tile = TopLeft(grid);
        Resize(grid, 1280);                                         // the tile's row cannot reach the top: stops at the end
        AssertAtEnd(grid);
        var painted = CheckEachPaintedStep(grid, () => AssertRowAtTop(grid, tile));

        Resize(grid, 1280, 400);                                    // a shorter window: now it can

        AssertRowAtTop(grid, tile);
        painted.AssertAllShowedThePlace(1);
    }

    /// <summary>
    /// A taller window at the end makes the ScrollViewer lower the offset in the same layout
    /// pass. The grid decides from the old viewport before it treats that as a scroll, so the
    /// remembered tile survives the taller step and comes back on the shorter one.
    /// </summary>
    [AvaloniaFact]
    public void Growing_then_shrinking_the_height_after_a_resize_that_stopped_at_the_end_brings_back_the_top_left_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray(), width: 400);
        grid.ScrollTo(MaxOffset(grid) - 500);
        var tile = TopLeft(grid);
        Resize(grid, 1280);                                         // the tile's row cannot reach the top: stops at the end
        AssertAtEnd(grid);

        Resize(grid, 1280, 1000);                                   // taller than the 800 px window: still the end
        AssertAtEnd(grid);
        Resize(grid, 1280, 400);                                    // shorter than 800 px: now the tile's row can reach the top

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dragging_the_window_corner_keeps_the_place(bool atEnd)
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(atEnd ? MaxOffset(grid) : MaxOffset(grid) - 2000);
        var tile = TopLeft(grid);
        var painted = CheckEachPaintedStep(grid, atEnd ? () => AssertAtEnd(grid) : () => AssertRowAtTop(grid, tile));

        foreach (var width in DragWidths())
        {
            Resize(grid, width, 800 - ((1280 - width) / 3.0));       // the corner: 800 → about 507 px tall, and back
            if (atEnd)
            {
                AssertAtEnd(grid);
            }
            else
            {
                AssertRowAtTop(grid, tile);
            }
        }

        painted.AssertAllShowedThePlace(DragWidths().Count());
    }

    /// <summary>
    /// The viewport is 0 tall before the first layout, and when a host collapses the grid to
    /// nothing. Neither is a height change to keep a place through.
    /// </summary>
    [AvaloniaFact]
    public void A_height_of_zero_and_back_keeps_the_offset()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        Assert.Equal(0, grid.Scroll.Offset.Y);                      // the first layout (height 0 → 800) did not scroll
        grid.ScrollTo(MaxOffset(grid));                             // at the end, where a height change scrolls
        var offset = grid.Scroll.Offset.Y;

        Resize(grid, 1280, 0);                                      // collapsed to nothing
        Assert.Equal(offset, grid.Scroll.Offset.Y, 0.5);
        Resize(grid, 1280, 800);

        Assert.Equal(offset, grid.Scroll.Offset.Y, 0.5);
        AssertAtEnd(grid);
    }

    /// <summary>
    /// Dragging a GridSplitter can leave the grid's column narrower than the ListBox padding,
    /// so the panel is 0 wide and has no rows to keep a place in. The place decided on the way
    /// down waits for a width that has rows, instead of being used up at width 0, where the
    /// only offset the ScrollViewer allows is 0.
    /// </summary>
    [AvaloniaFact]
    public void Collapsing_the_grid_to_zero_width_and_back_keeps_the_top_left_tile_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo((grid.Scroll.Extent.Height / 2) + 77);
        var tile = TopLeft(grid);

        Resize(grid, 10);                                           // narrower than the 16 px padding
        Assert.Equal(0, grid.Panel.Bounds.Width);
        Resize(grid, 400);

        AssertRowAtTop(grid, tile);
    }

    private static void Resize(FileGrid grid, double width, double? height = null)
    {
        grid.ResizeLikeUser(width, height);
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

    /// <summary>
    /// Runs <paramref name="check"/> at each painted step of the resizes that follow and
    /// collects its failures. On Windows an edge drag sends WM_SIZE, Avalonia lays the window
    /// out at the new size right away, and the WM_PAINT that follows renders without running
    /// layout queued since. So each step must already show the place when the resize has been
    /// handled, not one layout pass later, or every step flashes the old offset in the new layout.
    /// </summary>
    private static PaintedSteps CheckEachPaintedStep(FileGrid grid, Action check)
    {
        var steps = new PaintedSteps();
        grid.CheckEachPaintedResize(() =>
        {
            steps.Count++;
            try
            {
                check();
            }
            catch (Exception failure)
            {
                steps.Wrong.Add($"{grid.Window.ClientSize.Width} px: {failure.Message}");
            }
        });
        return steps;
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
        var last = grid.List.ContainerFromIndex(grid.List.ItemCount - 1);
        Assert.NotNull(last);
        FileGrid.AssertOnScreen(grid.Scroll, last);
    }

    private static double TopOf(FileGrid grid, Visual tile) => tile.TranslatePoint(default, grid.Scroll)!.Value.Y;

    /// <summary>The painted steps seen by <see cref="CheckEachPaintedStep"/>.</summary>
    private sealed class PaintedSteps
    {
        public int Count { get; set; }

        public List<string> Wrong { get; } = [];

        /// <summary>
        /// Asserts every painted step showed the place, and that there was at least one per
        /// resize. There can be more: when layout rounding changes the window's size, Avalonia
        /// resizes the platform window again to the rounded size, a second resize of its own
        /// (at 125% and with fractional heights).
        /// </summary>
        public void AssertAllShowedThePlace(int resizes)
        {
            Assert.True(Count >= resizes, $"only {Count} painted steps for {resizes} resizes");
            Assert.True(Wrong.Count == 0, $"{Wrong.Count} of {Count} painted steps showed the wrong place, first: {Wrong.FirstOrDefault()}");
        }
    }
}
