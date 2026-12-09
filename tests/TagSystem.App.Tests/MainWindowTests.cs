using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using TagSystem.App.Controls;
using TagSystem.App.ViewModels;
using TagSystem.App.Views;
using Xunit;

namespace TagSystem.App.Tests;

public class MainWindowTests
{
    private static MainWindow ShowWindow(int demoItems)
    {
        var window = new MainWindow { DataContext = new MainWindowViewModel(demoItems) };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Shell_has_three_panes_and_renders(string variant)
    {
        Application.Current!.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        var window = ShowWindow(1000);

        Assert.Equal(220, window.FindControl<Border>("Sidebar")!.Bounds.Width, 0.5);
        Assert.Equal(300, window.FindControl<Border>("Inspector")!.Bounds.Width, 0.5);
        Assert.Equal(5, window.FindControl<ListBox>("NavigationList")!.ItemCount);
        Assert.False(window.FindControl<TextBlock>("EmptyState")!.IsVisible);
        var grid = (VirtualizingUniformGrid)window.FindControl<ListBox>("FileGrid")!.ItemsPanelRoot!;
        Assert.True(grid.RealizedCount > 0);

        var frame = Snapshots.Capture(window, $"main-window-{variant}");
        Assert.True(Snapshots.DistinctColors(frame) >= 4);
        window.Close();
    }

    [AvaloniaFact]
    public void Empty_library_shows_the_empty_state()
    {
        var window = ShowWindow(0);
        Assert.True(window.FindControl<TextBlock>("EmptyState")!.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Without_mica_the_window_keeps_solid_backgrounds()
    {
        var window = ShowWindow(0);   // the headless platform never grants Mica
        Assert.DoesNotContain("mica", window.Classes);
        Assert.NotEqual(Avalonia.Media.Brushes.Transparent, window.Background);
        window.Close();
    }
}
