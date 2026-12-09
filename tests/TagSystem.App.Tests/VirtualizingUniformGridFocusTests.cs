using System.Collections;
using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TagSystem.App.Controls;
using Xunit;

namespace TagSystem.App.Tests;

/// <summary>
/// Keyboard focus in a ListBox set up like the main window's FileGrid (Task 8): the focused
/// tile keeps its container while it is scrolled out of the realized rows or shifted by a
/// collection change, so focus is never dropped, Tab re-enters the grid at the last focused
/// tile and arrow keys move relative to it. A ScrollIntoView target keeps its container
/// until the scroll lands.
/// </summary>
public class VirtualizingUniformGridFocusTests
{
    [AvaloniaFact]
    public void Focus_survives_scrolling_the_focused_tile_far_out_of_view()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, 1000).ToArray());
        var tile = grid.FocusItem(0);

        grid.ScrollTo(5000);                                        // mouse wheel / scroll bar, far past the buffer rows

        Assert.Same(tile, grid.Focused);
        Assert.Same(tile, grid.List.ContainerFromIndex(0));
        Assert.Equal(0, grid.List.IndexFromContainer(tile));

        grid.Press(Key.Down, PhysicalKey.ArrowDown);

        Assert.Equal(grid.Panel.Columns, grid.FocusedIndex);        // one row below tile 0
        Assert.Equal([grid.Panel.Columns], grid.List.Selection.SelectedIndexes);
        grid.AssertFocusedTileIsOnScreen();
    }

    [AvaloniaFact]
    public void A_tile_kept_for_focus_is_recycled_once_focus_moves_to_a_visible_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, 1000).ToArray());
        grid.FocusItem(0);
        grid.ScrollTo(5000);
        var keptCount = grid.Panel.RealizedCount;
        var visible = (int)Math.Ceiling(5000 / grid.Panel.CellSize.Height) * grid.Panel.Columns;

        grid.FocusItem(visible);                                    // focus moves to a tile in view

        Assert.Null(grid.List.ContainerFromIndex(0));
        Assert.Equal(keptCount - 1, grid.Panel.RealizedCount);
    }

    [AvaloniaFact]
    public void Focus_survives_scrolling_back_to_the_anchor_after_shift_arrows()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, 1000).ToArray());
        grid.FocusItem(0);
        for (var i = 0; i < 10; i++)
        {
            grid.Press(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
        }

        var tile = grid.Focused!;
        Assert.Null(grid.List.ContainerFromIndex(0));               // the anchor tile was recycled

        // Re-realizing the anchor makes it the ListBox's TabOnceActiveElement again, while
        // keyboard focus stays on the tile ten rows down.
        grid.ScrollTo(0);

        Assert.Same(tile, grid.Focused);
        Assert.Equal(10 * grid.Panel.Columns, grid.FocusedIndex);

        grid.Press(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);

        Assert.Equal(11 * grid.Panel.Columns, grid.FocusedIndex);
        Assert.Equal(Enumerable.Range(0, (11 * grid.Panel.Columns) + 1), grid.List.Selection.SelectedIndexes.Order());
    }

    [AvaloniaFact]
    public void Tab_returns_to_the_last_focused_tile_after_it_was_scrolled_out_of_view()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, 1000).ToArray(), withSearchBox: true);
        var tile = grid.FocusItem(0);
        grid.SearchBox!.Focus(NavigationMethod.Tab);                // focus leaves the grid...
        Dispatcher.UIThread.RunJobs();
        grid.ScrollTo(5000);                                        // ...and the grid is scrolled with the wheel

        // The ListBox's tab navigation is Once: Tab enters it at its TabOnceActiveElement.
        grid.Press(Key.Tab, PhysicalKey.Tab);

        Assert.Same(tile, grid.Focused);
        Assert.Equal(0, grid.FocusedIndex);
        grid.AssertFocusedTileIsOnScreen();
    }

    [AvaloniaFact]
    public void Page_down_scrolls_without_dropping_focus_and_the_next_arrow_moves_from_the_focused_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, 1000).ToArray());
        var tile = grid.FocusItem(0);
        var selection = grid.List.Selection.SelectedIndexes.ToArray();

        // Inside a ListBox the ScrollViewer handles PageDown before the ListBox does: the view
        // scrolls a page and the selection stays (as with a stock ListBox).
        grid.Press(Key.PageDown, PhysicalKey.PageDown);

        Assert.Same(tile, grid.Focused);

        grid.Press(Key.PageDown, PhysicalKey.PageDown);

        Assert.Same(tile, grid.Focused);
        Assert.True(grid.Scroll.Offset.Y > 1000, $"offset {grid.Scroll.Offset.Y}");
        Assert.Equal(selection, grid.List.Selection.SelectedIndexes);

        grid.Press(Key.Down, PhysicalKey.ArrowDown);

        Assert.Equal(grid.Panel.Columns, grid.FocusedIndex);
        grid.AssertFocusedTileIsOnScreen();
    }

    [AvaloniaFact]
    public void Page_up_scrolls_without_dropping_focus_and_the_next_arrow_moves_from_the_focused_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, 1000).ToArray());
        grid.ScrollTo(grid.Scroll.Extent.Height);
        var tile = grid.FocusItem(999);

        grid.Press(Key.PageUp, PhysicalKey.PageUp);

        Assert.Same(tile, grid.Focused);

        grid.Press(Key.PageUp, PhysicalKey.PageUp);

        Assert.Same(tile, grid.Focused);
        Assert.True(grid.Scroll.Offset.Y < grid.Scroll.Extent.Height - grid.Scroll.Viewport.Height - 1000);

        grid.Press(Key.Left, PhysicalKey.ArrowLeft);

        Assert.Equal(998, grid.FocusedIndex);
        grid.AssertFocusedTileIsOnScreen();
    }

    [AvaloniaFact]
    public void End_and_Home_move_focus_and_selection_to_the_last_and_first_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, 1000).ToArray());
        grid.FocusItem(0);

        grid.Press(Key.End, PhysicalKey.End);

        Assert.Equal(999, grid.FocusedIndex);
        Assert.Equal([999], grid.List.Selection.SelectedIndexes);
        grid.AssertFocusedTileIsOnScreen();

        grid.Press(Key.Left, PhysicalKey.ArrowLeft);

        Assert.Equal(998, grid.FocusedIndex);

        grid.Press(Key.Home, PhysicalKey.Home);

        Assert.Equal(0, grid.FocusedIndex);
        Assert.Equal([0], grid.List.Selection.SelectedIndexes);
        grid.AssertFocusedTileIsOnScreen();
    }

    [AvaloniaFact]
    public void Scroll_into_view_keeps_the_target_container_until_the_new_viewport_arrives()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, 1000).ToArray());
        Control? prepared = null;
        var cleared = new List<Control>();
        grid.List.ContainerPrepared += (_, e) => prepared = e.Index == 999 ? prepared ?? e.Container : prepared;
        grid.List.ContainerClearing += (_, e) => cleared.Add(e.Container);

        grid.List.ScrollIntoView(999);
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(prepared);
        Assert.DoesNotContain(prepared, cleared);
        Assert.Same(prepared, grid.List.ContainerFromIndex(999));
        FileGrid.AssertOnScreen(grid.Scroll, prepared);
    }

    [AvaloniaFact]
    public void Scroll_into_view_target_survives_an_insert_before_the_new_viewport_arrives()
    {
        var source = new ObservableCollection<int>(Enumerable.Range(0, 1000));
        var grid = FileGrid.Show(source);
        Control? prepared = null;
        var cleared = new List<Control>();
        grid.List.ContainerPrepared += (_, e) => prepared = e.Index == 999 ? prepared ?? e.Container : prepared;
        grid.List.ContainerClearing += (_, e) => cleared.Add(e.Container);

        grid.List.ScrollIntoView(999);
        source.Insert(0, -1);                                       // same frame: item 999 is now at 1000
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(prepared);
        Assert.DoesNotContain(prepared, cleared);
        Assert.Same(prepared, grid.List.ContainerFromIndex(1000));
    }

    [AvaloniaFact]
    public void Focus_on_a_control_inside_a_tile_survives_scrolling_the_tile_out_of_view()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, 1000).ToArray());
        grid.List.ItemTemplate = new FuncDataTemplate<int>((_, _) => new Button(), supportsRecycling: true);
        Dispatcher.UIThread.RunJobs();
        var button = grid.List.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Button>().Single();
        button.Focus(NavigationMethod.Tab);
        Dispatcher.UIThread.RunJobs();

        grid.ScrollTo(5000);

        Assert.Same(button, grid.Window.FocusManager!.GetFocusedElement());
        Assert.NotNull(grid.List.ContainerFromIndex(0));
    }

    [AvaloniaFact]
    public void Appending_an_item_keeps_focus_on_the_focused_tile()
    {
        var source = new ObservableCollection<int>(Enumerable.Range(0, 1000));
        var grid = FileGrid.Show(source);
        var tile = grid.FocusItem(5);

        source.Add(1000);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(tile, grid.Focused);
        Assert.Equal(5, grid.FocusedIndex);

        grid.Press(Key.Right, PhysicalKey.ArrowRight);

        Assert.Equal(6, grid.FocusedIndex);
    }

    [AvaloniaFact]
    public void Inserting_before_the_focused_tile_keeps_focus_on_the_same_item()
    {
        var source = new ObservableCollection<int>(Enumerable.Range(0, 1000));
        var grid = FileGrid.Show(source);
        var tile = grid.FocusItem(5);

        source.Insert(0, -1);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(tile, grid.Focused);
        Assert.Equal(6, grid.FocusedIndex);
        Assert.Equal(5, tile.DataContext);

        grid.Press(Key.Right, PhysicalKey.ArrowRight);

        Assert.Equal(7, grid.FocusedIndex);
        Assert.Equal(6, grid.Focused!.DataContext);
    }

    [AvaloniaFact]
    public void Removing_before_the_focused_tile_keeps_focus_on_the_same_item()
    {
        var source = new ObservableCollection<int>(Enumerable.Range(0, 1000));
        var grid = FileGrid.Show(source);
        var tile = grid.FocusItem(5);

        source.RemoveAt(0);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(tile, grid.Focused);
        Assert.Equal(4, grid.FocusedIndex);
        Assert.Equal(5, tile.DataContext);

        grid.Press(Key.Right, PhysicalKey.ArrowRight);

        Assert.Equal(5, grid.FocusedIndex);
        Assert.Equal(6, grid.Focused!.DataContext);
    }

    [AvaloniaFact]
    public void Moving_the_focused_item_keeps_focus_on_it()
    {
        var source = new ObservableCollection<int>(Enumerable.Range(0, 1000));
        var grid = FileGrid.Show(source);
        var tile = grid.FocusItem(5);

        source.Move(5, 0);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(tile, grid.Focused);
        Assert.Equal(0, grid.FocusedIndex);
        Assert.Equal(5, tile.DataContext);

        source.Move(3, 10);                                         // an item before the focused one moves past it
        Dispatcher.UIThread.RunJobs();

        Assert.Same(tile, grid.Focused);
        Assert.Equal(0, grid.FocusedIndex);

        grid.Press(Key.Right, PhysicalKey.ArrowRight);

        Assert.Equal(1, grid.FocusedIndex);
        Assert.Equal(0, grid.Focused!.DataContext);
    }

    [AvaloniaFact]
    public void Replacing_another_item_keeps_focus_on_the_focused_tile()
    {
        var source = new ObservableCollection<int>(Enumerable.Range(0, 1000));
        var grid = FileGrid.Show(source);
        var tile = grid.FocusItem(5);

        source[6] = -6;
        Dispatcher.UIThread.RunJobs();

        Assert.Same(tile, grid.Focused);

        grid.Press(Key.Right, PhysicalKey.ArrowRight);

        Assert.Equal(6, grid.FocusedIndex);
        Assert.Equal(-6, grid.Focused!.DataContext);
    }

    [AvaloniaFact]
    public void Inserting_while_the_focused_tile_is_scrolled_out_keeps_focus_on_the_same_item()
    {
        var source = new ObservableCollection<int>(Enumerable.Range(0, 1000));
        var grid = FileGrid.Show(source);
        var tile = grid.FocusItem(0);
        grid.ScrollTo(5000);

        source.Insert(0, -1);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(tile, grid.Focused);
        Assert.Equal(1, grid.FocusedIndex);
        Assert.Equal(0, tile.DataContext);

        grid.Press(Key.Down, PhysicalKey.ArrowDown);

        Assert.Equal(1 + grid.Panel.Columns, grid.FocusedIndex);
        grid.AssertFocusedTileIsOnScreen();
    }

    /// <summary>A ListBox configured like Task 8's <c>ListBox#FileGrid</c>.</summary>
    private sealed record FileGrid(Window Window, ListBox List, TextBox? SearchBox)
    {
        public VirtualizingUniformGrid Panel => (VirtualizingUniformGrid)List.ItemsPanelRoot!;

        public ScrollViewer Scroll => List.GetVisualDescendants().OfType<ScrollViewer>().First();

        public Control? Focused => Window.FocusManager!.GetFocusedElement() as Control;

        public int FocusedIndex => Focused is { } focused ? List.IndexFromContainer(focused) : -1;

        public static FileGrid Show(IEnumerable source, bool withSearchBox = false)
        {
            var list = new ListBox
            {
                ItemsSource = source,
                SelectionMode = SelectionMode.Multiple,
                ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingUniformGrid { ItemWidth = 168, ItemHeight = 168 }),
                ItemTemplate = GridHost.TileTemplate,
            };
            var searchBox = withSearchBox ? new TextBox() : null;
            var window = new Window
            {
                Width = 1280,
                Height = 800,
                Content = searchBox is null ? list : new DockPanel { Children = { searchBox, list } },
            };
            if (searchBox is not null)
            {
                DockPanel.SetDock(searchBox, Dock.Top);
            }

            window.Show();
            Dispatcher.UIThread.RunJobs();
            return new FileGrid(window, list, searchBox);
        }

        public static void AssertOnScreen(ScrollViewer scroll, Control tile)
        {
            var topLeft = tile.TranslatePoint(default, scroll);
            Assert.NotNull(topLeft);
            Assert.True(tile.IsEffectivelyVisible, "tile is hidden");
            Assert.InRange(topLeft.Value.Y, -0.5, scroll.Viewport.Height - tile.Bounds.Height + 0.5);
        }

        public Control FocusItem(int index)
        {
            var tile = List.ContainerFromIndex(index)!;
            tile.Focus(NavigationMethod.Directional);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(tile, Focused);
            return tile;
        }

        public void ScrollTo(double y)
        {
            Scroll.Offset = new Vector(0, y);
            Dispatcher.UIThread.RunJobs();
        }

        public void Press(Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window.KeyPress(key, modifiers, physicalKey, null);
            Dispatcher.UIThread.RunJobs();
        }

        public void AssertFocusedTileIsOnScreen()
        {
            Assert.NotNull(Focused);
            AssertOnScreen(Scroll, Focused);
        }
    }
}
