using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.ViewModels;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

public class PageLayoutTests
{
    [Theory]
    // width, height, search width: panel labels, right overlay, place labels, sidebar keys, art
    [InlineData(1440, 900, 420, true, false, true, true, true)]
    [InlineData(1200, 900, 420, true, false, true, true, true)]
    [InlineData(1199, 900, 420, false, false, true, true, true)]
    [InlineData(1040, 900, 420, false, false, true, true, true)]
    [InlineData(1039, 900, 420, false, true, true, true, true)]
    [InlineData(900, 900, 240, false, true, true, true, true)]
    [InlineData(900, 900, 239, false, true, false, true, true)]
    [InlineData(1440, 700, 420, true, false, true, true, true)]
    [InlineData(1440, 699, 420, true, false, true, false, false)]
    public void PageLayout_follows_the_table(double width, double height, double search,
        bool panelLabels, bool overlay, bool placeLabels, bool keys, bool art) =>
        Assert.Equal(new PageLayout(panelLabels, overlay, placeLabels, keys, art), PageLayout.For(width, height, search));

    [AvaloniaFact]
    public void The_backdrop_has_art_while_there_is_room()
    {
        var shell = UiTestHarness.DemoShell(3);
        var window = new MainWindow { DataContext = shell, Width = 1280, Height = 800 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var backdrop = window.GetVisualDescendants().OfType<Backdrop>().Single();
            Assert.Equal((true, false), (backdrop.Art, backdrop.Outside));
            Assert.DoesNotContain(":plain", backdrop.Classes);
            Assert.DoesNotContain(":outside", backdrop.Classes);
            Assert.False(backdrop.IsHitTestVisible);

            window.Height = 650;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.False(backdrop.Art);
            Assert.Contains(":plain", backdrop.Classes);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(typeof(StartPage))]
    [InlineData(typeof(OpeningPage))]
    public void The_pages_outside_the_library_have_a_backdrop_of_their_own(Type page)
    {
        var window = new Window { Content = page == typeof(StartPage) ? new StartPage() : new OpeningPage() };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var backdrop = window.GetVisualDescendants().OfType<Backdrop>().Single();
            Assert.True(backdrop.Outside);
            Assert.Contains(":outside", backdrop.Classes);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_sidebar_says_when_its_keys_show()
    {
        await using var f = await FolderFixture.OpenAsync(height: 720);
        var sidebar = ((LibraryPage)f.Window.Content!).FindControl<Border>("Sidebar")!;
        await f.UntilAsync(() => sidebar.Classes.Contains("keys"), "the keys");

        f.Window.Height = 400;
        f.Window.UpdateLayout();

        await f.UntilAsync(() => !sidebar.Classes.Contains("keys"), "no keys");
    }
}
