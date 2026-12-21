using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

public class MainWindowTests
{
    private static (MainWindow Window, LibraryPage Page) ShowWindow(int demoItems)
    {
        var window = new MainWindow { DataContext = UiTestHarness.DemoShell(demoItems) };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, UiTestHarness.LibraryPageOf(window));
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
            (window, var page) = ShowWindow(1000);

            Assert.Equal(220, page.FindControl<Border>("Sidebar")!.Bounds.Width, 0.5);
            Assert.Equal(300, page.FindControl<Border>("Inspector")!.Bounds.Width, 0.5);
            Assert.Equal(6, page.FindControl<ListBox>("NavigationList")!.ItemCount);
            Assert.False(page.FindControl<TextBlock>("EmptyState")!.IsVisible);
            var grid = (VirtualizingUniformGrid)page.FindControl<ListBox>("FileGrid")!.ItemsPanelRoot!;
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
        var (window, page) = ShowWindow(0);
        try
        {
            Assert.True(page.FindControl<TextBlock>("EmptyState")!.IsVisible);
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
            (window, var page) = ShowWindow(0);   // the headless platform never grants Mica
            Assert.DoesNotContain("mica", window.Classes);
            var token = TokenColor(window, "SurfaceRaisedBrush");
            Assert.NotEqual(Colors.Transparent, token);
            Assert.Equal(token, BackgroundOf(window));
            Assert.Equal(token, BackgroundOf(page.FindControl<Border>("Sidebar")!));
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
        var (window, page) = ShowWindow(0);
        try
        {
            window.Classes.Add("mica");   // MainWindow adds this only when Windows 11 grants Mica
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Colors.Transparent, BackgroundOf(window));
            Assert.Equal(Colors.Transparent, BackgroundOf(page.FindControl<Border>("Sidebar")!));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_panes_are_grid_columns_so_a_splitter_resizes_them()
    {
        var (window, page) = ShowWindow(0);
        try
        {
            var grid = page.FindControl<Grid>("LayoutGrid")!;
            Assert.Equal(5, grid.ColumnDefinitions.Count);
            Assert.Equal(220, grid.ColumnDefinitions[0].ActualWidth, 0.5);
            Assert.Equal(GridUnitType.Pixel, grid.ColumnDefinitions[1].Width.GridUnitType);
            Assert.Equal(1, grid.ColumnDefinitions[1].Width.Value);
            Assert.Equal(GridUnitType.Star, grid.ColumnDefinitions[2].Width.GridUnitType);
            Assert.Equal(GridUnitType.Pixel, grid.ColumnDefinitions[3].Width.GridUnitType);
            Assert.Equal(1, grid.ColumnDefinitions[3].Width.Value);
            Assert.Equal(300, grid.ColumnDefinitions[4].ActualWidth, 0.5);
            var sidebar = page.FindControl<Border>("Sidebar")!;
            Assert.Equal(220, sidebar.Bounds.Width, 0.5);
            Assert.Equal(300, page.FindControl<Border>("Inspector")!.Bounds.Width, 0.5);

            grid.ColumnDefinitions[0].Width = new GridLength(320);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(320, sidebar.Bounds.Width, 0.5);   // the sidebar follows its column
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_views_that_arrive_later_are_disabled_items_with_a_tooltip()
    {
        var (window, page) = ShowWindow(0);
        try
        {
            var nav = page.FindControl<ListBox>("NavigationList")!;
            var items = nav.GetVisualDescendants().OfType<ListBoxItem>().ToList();
            Assert.Equal(6, items.Count);
            Assert.All(items.Take(3), item => Assert.True(item.IsEnabled));
            foreach (var item in items.Skip(3))
            {
                Assert.False(item.IsEnabled);
                Assert.Equal(Curio.App.Resources.Strings.NavLaterTooltip, Assert.IsType<string>(ToolTip.GetTip(item)));
                Assert.True(ToolTip.GetShowOnDisabled(item));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_four_tab_headers_fit_on_one_line()
    {
        var (window, page) = ShowWindow(0);
        try
        {
            var tabs = page.FindControl<TabControl>("RightTabs")!;
            var headers = tabs.GetVisualDescendants().OfType<TabItem>().Where(t => t.IsEffectivelyVisible).ToList();
            Assert.Equal(4, headers.Count);
            Assert.All(headers, header => Assert.Equal(headers[0].Bounds.Y, header.Bounds.Y, 0.01));
        }
        finally
        {
            window.Close();
        }
    }
}
