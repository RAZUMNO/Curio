using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using TagSystem.App.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Xunit;

namespace TagSystem.App.Tests;

public class VirtualizingUniformGridTests
{
    [AvaloniaFact]
    public void Realizes_only_visible_rows_plus_buffer()
    {
        var host = GridHost.Show(500_000);
        Assert.Equal(8, host.Panel.Columns);                       // 1280 / 160
        Assert.InRange(host.Panel.RealizedCount, 1, 7 * 8);         // 5 visible + 2 buffer rows at the top
        Assert.Equal(500_000 / 8 * 160, host.Panel.Bounds.Height, 0.5);
    }

    [AvaloniaFact]
    public void Scrolling_to_the_end_realizes_last_items_and_recycles_first()
    {
        var host = GridHost.Show(500_000);
        host.ScrollTo(host.Scroll.Extent.Height - host.Scroll.Viewport.Height);
        Assert.NotNull(host.Items.ContainerFromIndex(499_999));
        Assert.Null(host.Items.ContainerFromIndex(0));
        Assert.InRange(host.Panel.RealizedCount, 1, 9 * 8);         // 5 visible + 2 buffer rows on each side
    }

    [AvaloniaFact]
    public void Cells_stretch_to_fill_the_row_and_keep_aspect()
    {
        var host = GridHost.Show(100, width: 1000);                  // 1000 / 160 = 6 columns, 40 px left over
        Assert.Equal(6, host.Panel.Columns);
        Assert.Equal(1000.0 / 6, host.Panel.CellSize.Width, 0.01);
        Assert.Equal(host.Panel.CellSize.Width, host.Panel.CellSize.Height, 0.01);
    }

    [AvaloniaFact]
    public void Resizing_the_window_changes_the_column_count()
    {
        var host = GridHost.Show(1000);
        host.Window.Width = 640;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, host.Panel.Columns);
    }

    [AvaloniaFact]
    public void Replacing_the_items_source_resets_realized_containers()
    {
        var host = GridHost.Show(1000);
        host.Items.ItemsSource = Enumerable.Range(0, 3).ToArray();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, host.Panel.RealizedCount);
        Assert.Null(host.Items.ContainerFromIndex(3));
    }

    [AvaloniaFact]
    public void Arrow_down_moves_focus_one_row()
    {
        var list = new ListBox
        {
            ItemsSource = Enumerable.Range(0, 1000).ToArray(),
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingUniformGrid { ItemWidth = 160, ItemHeight = 160 }),
            ItemTemplate = GridHost.TileTemplate,
        };
        var window = new Window { Width = 1280, Height = 800, Content = list };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        list.ContainerFromIndex(0)!.Focus();

        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(list.ContainerFromIndex(8), window.FocusManager!.GetFocusedElement());
    }

    [AvaloniaTheory]
    [InlineData(0.0)]
    [InlineData(-160.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Item_size_must_be_positive_and_finite(double size)
    {
        var panel = new VirtualizingUniformGrid();
        Assert.Throws<ArgumentException>(() => panel.ItemWidth = size);
        Assert.Throws<ArgumentException>(() => panel.ItemHeight = size);
        Assert.Equal(160, panel.ItemWidth);
        Assert.Equal(160, panel.ItemHeight);
    }

    [AvaloniaFact]
    public void Buffer_rows_must_not_be_negative()
    {
        var panel = new VirtualizingUniformGrid();
        Assert.Throws<ArgumentException>(() => panel.BufferRows = -1);
        panel.BufferRows = 0;
        Assert.Equal(0, panel.BufferRows);
    }

    [AvaloniaFact]
    public void Containers_without_a_recycle_key_are_removed_instead_of_pooled()
    {
        var items = new NonRecyclingItemsControl
        {
            ItemsSource = Enumerable.Range(0, 1000).ToArray(),
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingUniformGrid()),
            ItemTemplate = GridHost.TileTemplate,
        };
        var prepared = new List<Control>();
        items.ContainerPrepared += (_, e) => prepared.Add(e.Container);
        var host = Show(items);

        host.ScrollTo(5000);

        Assert.Equal(prepared.Count, prepared.Distinct().Count());   // no container prepared twice
        Assert.Equal(host.Panel.RealizedCount, host.Panel.Children.Count);
    }

    [AvaloniaFact]
    public void Reused_containers_still_follow_styles_that_set_IsVisible()
    {
        var host = GridHost.Show(1000);
        host.Window.Styles.Add(new Style(x => x.OfType<ContentPresenter>().Class("hidden"))
        {
            Setters = { new Setter(Visual.IsVisibleProperty, false) },
        });
        host.ScrollTo(5000);                                          // recycle the first screen...
        host.ScrollTo(0);                                             // ...and reuse pooled containers for it

        var tile = host.Items.ContainerFromIndex(0)!;
        tile.Classes.Add("hidden");
        Dispatcher.UIThread.RunJobs();

        Assert.False(tile.IsVisible);
    }

    private static GridHost Show(ItemsControl items)
    {
        var scroll = new ScrollViewer { Content = items };
        var window = new Window { Width = 1280, Height = 800, Content = scroll };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return new GridHost(window, scroll, items);
    }

    /// <summary>An ItemsControl whose containers cannot be recycled (null recycle key).</summary>
    private sealed class NonRecyclingItemsControl : ItemsControl
    {
        protected override Type StyleKeyOverride => typeof(ItemsControl);

        protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
        {
            recycleKey = null;
            return true;
        }
    }
}
