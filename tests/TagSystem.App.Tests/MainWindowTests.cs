using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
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

    private static Color TokenColor(MainWindow window, string key)
    {
        Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var value));
        return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
    }

    private static Color BackgroundOf(Border border)
    {
        var brush = Assert.IsAssignableFrom<ISolidColorBrush>(border.Background);
        return brush.Color;
    }

    private static Color BackgroundOf(MainWindow window)
    {
        var brush = Assert.IsAssignableFrom<ISolidColorBrush>(window.Background);
        return brush.Color;
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Shell_has_three_panes_and_renders(string variant)
    {
        var app = Application.Current!;
        var previous = app.RequestedThemeVariant;
        app.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        MainWindow? window = null;
        try
        {
            window = ShowWindow(1000);

            Assert.Equal(220, window.FindControl<Border>("Sidebar")!.Bounds.Width, 0.5);
            Assert.Equal(300, window.FindControl<Border>("Inspector")!.Bounds.Width, 0.5);
            Assert.Equal(5, window.FindControl<ListBox>("NavigationList")!.ItemCount);
            Assert.False(window.FindControl<TextBlock>("EmptyState")!.IsVisible);
            var grid = (VirtualizingUniformGrid)window.FindControl<ListBox>("FileGrid")!.ItemsPanelRoot!;
            Assert.True(grid.RealizedCount > 0);

            var frame = Snapshots.Capture(window, $"main-window-{variant}");
            Assert.True(Snapshots.DistinctColors(frame) >= 4);
        }
        finally
        {
            window?.Close();
            app.RequestedThemeVariant = previous;
        }
    }

    [AvaloniaFact]
    public void Empty_library_shows_the_empty_state()
    {
        var window = ShowWindow(0);
        try
        {
            Assert.True(window.FindControl<TextBlock>("EmptyState")!.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Without_mica_the_window_and_sidebar_use_the_solid_token(string variant)
    {
        var app = Application.Current!;
        var previous = app.RequestedThemeVariant;
        app.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        MainWindow? window = null;
        try
        {
            window = ShowWindow(0);   // the headless platform never grants Mica
            Assert.DoesNotContain("mica", window.Classes);
            var token = TokenColor(window, "SurfaceRaisedBrush");
            Assert.NotEqual(Colors.Transparent, token);
            Assert.Equal(token, BackgroundOf(window));
            Assert.Equal(token, BackgroundOf(window.FindControl<Border>("Sidebar")!));
        }
        finally
        {
            window?.Close();
            app.RequestedThemeVariant = previous;
        }
    }

    [AvaloniaFact]
    public void With_mica_the_window_and_sidebar_are_transparent()
    {
        var window = ShowWindow(0);
        try
        {
            window.Classes.Add("mica");   // MainWindow adds this only when Windows 11 grants Mica
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Colors.Transparent, BackgroundOf(window));
            Assert.Equal(Colors.Transparent, BackgroundOf(window.FindControl<Border>("Sidebar")!));
        }
        finally
        {
            window.Close();
        }
    }
}
