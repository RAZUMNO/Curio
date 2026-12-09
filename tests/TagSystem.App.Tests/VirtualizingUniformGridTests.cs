using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using TagSystem.App.Controls;
using Avalonia.Input;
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
}
