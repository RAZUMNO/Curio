using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.ViewModels;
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
            Assert.Equal(316, page.FindControl<Border>("Inspector")!.Bounds.Width, 0.5);
            Assert.Equal(4, Places(page).Count);
            Assert.False(page.FindControl<Curio.App.Controls.EmptyNote>("EmptyState")!.IsVisible);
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
            Assert.True(page.FindControl<Curio.App.Controls.EmptyNote>("EmptyState")!.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void The_window_and_sidebar_use_the_solid_token_and_there_is_no_mica(string variant)
    {
        var app = Application.Current!;
        var previous = app.RequestedThemeVariant;
        app.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        MainWindow? window = null;
        try
        {
            (window, var page) = ShowWindow(0);
            Assert.DoesNotContain(WindowTransparencyLevel.Mica, window.TransparencyLevelHint);
            var token = TokenColor(window, "SurfaceRaisedBrush");
            Assert.NotEqual(Colors.Transparent, token);
            Assert.Equal(token, BackgroundOf(window));
            Assert.Equal(TokenColor(window, "ChromeBrush"), BackgroundOf(page.FindControl<Border>("Sidebar")!));
        }
        finally
        {
            window?.Close();
            app.RequestedThemeVariant = previous;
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
            Assert.Equal(316, grid.ColumnDefinitions[4].ActualWidth, 0.5);
            var sidebar = page.FindControl<Border>("Sidebar")!;
            Assert.Equal(220, sidebar.Bounds.Width, 0.5);
            Assert.Equal(316, page.FindControl<Border>("Inspector")!.Bounds.Width, 0.5);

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
    public void The_views_that_arrive_later_are_not_offered()
    {
        var (window, page) = ShowWindow(0);
        try
        {
            var model = (LibraryPageViewModel)page.DataContext!;
            Assert.DoesNotContain(model.NavItems, i => i.Key == "downloads");
            Assert.Equal(["inbox", "all", "tags", "trash"], Places(page).Select(b => ((PlaceViewModel)b.DataContext!).Key));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_places_stand_on_one_line_and_the_demo_has_no_panel_buttons()
    {
        var (window, page) = ShowWindow(0);
        try
        {
            var places = Places(page);
            Assert.All(places, place => Assert.Equal(places[0].Bounds.Y, place.Bounds.Y, 0.01));
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<StateButton>(),
                b => b.IsEffectivelyVisible && b.Classes.Contains("panel"));
        }
        finally
        {
            window.Close();
        }
    }

    private static List<StateButton> Places(LibraryPage page) =>
        [.. page.GetVisualDescendants().OfType<StateButton>().Where(b => b.Classes.Contains("place") && b.IsEffectivelyVisible)];
}
