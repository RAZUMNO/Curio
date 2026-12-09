using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Threading;
using TagSystem.App.Controls;

namespace TagSystem.App.Tests;

/// <summary>Hosts N integer items in a ScrollViewer → ItemsControl → VirtualizingUniformGrid.</summary>
internal sealed record GridHost(Window Window, ScrollViewer Scroll, ItemsControl Items)
{
    public VirtualizingUniformGrid Panel => (VirtualizingUniformGrid)Items.ItemsPanelRoot!;

    public static IDataTemplate TileTemplate { get; } = new FuncDataTemplate<int>(
        (_, _) => new Border { Background = Brushes.DimGray, Margin = new Avalonia.Thickness(4) },
        supportsRecycling: true);

    public static GridHost Show(int count, double width = 1280, double height = 800)
    {
        var items = new ItemsControl
        {
            ItemsSource = Enumerable.Range(0, count).ToArray(),
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingUniformGrid { ItemWidth = 160, ItemHeight = 160 }),
            ItemTemplate = TileTemplate,
        };
        var scroll = new ScrollViewer { Content = items };
        var window = new Window { Width = width, Height = height, Content = scroll };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return new GridHost(window, scroll, items);
    }

    public void ScrollTo(double y)
    {
        Scroll.Offset = new Avalonia.Vector(0, y);
        Dispatcher.UIThread.RunJobs();
    }
}
