using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

/// <summary>A selected row has the selected fill and heavier text, and no stripe at its edge.</summary>
public class SelectedRowTests
{
    private static ContentPresenter Fill(ListBoxItem item) =>
        item.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");

    private static Color Colour(string key, ThemeVariant variant)
    {
        Assert.True(Application.Current!.TryGetResource(key, variant, out var value), key);
        return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
    }

    private static double Contrast(Color a, Color b)
    {
        static double Linear(byte c) => c / 255.0 is var v && v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        static double Of(Color c) => (0.2126 * Linear(c.R)) + (0.7152 * Linear(c.G)) + (0.0722 * Linear(c.B));
        var (x, y) = (Of(a), Of(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void A_selected_row_is_filled_and_heavier_and_has_no_stripe(string mode)
    {
        var variant = mode == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        var list = new ListBox { ItemsSource = new[] { "one", "two", "three" } };
        var window = new Window { Width = 300, Height = 200, Content = list, RequestedThemeVariant = variant };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            list.SelectedIndex = 0;
            var rows = Enumerable.Range(0, 3).Select(i => (ListBoxItem)list.ContainerFromIndex(i)!).ToArray();
            var at = rows[1].TranslatePoint(new Point(20, rows[1].Bounds.Height / 2), window)!.Value;
            window.MouseMove(at);
            Dispatcher.UIThread.RunJobs();

            Assert.DoesNotContain(rows[0].GetVisualDescendants().OfType<Control>(), c => c.Name == "Mark");
            Assert.Equal(FontWeight.SemiBold, rows[0].GetVisualDescendants().OfType<TextBlock>().Single().FontWeight);
            Assert.Equal(FontWeight.Normal, rows[2].GetVisualDescendants().OfType<TextBlock>().Single().FontWeight);

            var selected = Assert.IsAssignableFrom<ISolidColorBrush>(Fill(rows[0]).Background).Color;
            var hovered = Assert.IsAssignableFrom<ISolidColorBrush>(Fill(rows[1]).Background).Color;
            Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(Fill(rows[2]).Background).Color);
            Assert.Equal(Colour("SelectedBrush", variant), selected);
            Assert.True(Contrast(selected, hovered) >= 1.15, $"selected on hovered: {Contrast(selected, hovered):F2}");
            foreach (var surface in (string[])["SurfaceBaseBrush", "SurfaceRaisedBrush"])
            {
                Assert.True(Contrast(selected, Colour(surface, variant)) >= 1.15, surface);
                Assert.NotEqual(Colour(surface, variant), hovered);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task The_selected_Review_entry_has_a_quieter_fill_and_keeps_its_comparison_plain(string mode)
    {
        var variant = mode == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        await using var f = await ReviewFixture.CreateAsync();
        await f.PreviouslyDeletedAsync("gone0.png", 21);
        await f.PreviouslyDeletedAsync("gone1.png", 22);
        var vm = await f.PanelAsync();
        var window = new Window
        {
            Width = 320, Height = 700, Content = new ImportReviewPanel { DataContext = vm }, RequestedThemeVariant = variant,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            vm.Selection.Select(0);
            Dispatcher.UIThread.RunJobs();
            var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ReviewList");
            var (first, second) = ((ListBoxItem)list.ContainerFromIndex(0)!, (ListBoxItem)list.ContainerFromIndex(1)!);

            Assert.Equal(Colour("HoverBrush", variant),
                Assert.IsAssignableFrom<ISolidColorBrush>(Fill(first).Background).Color);
            static TextBlock Title(ListBoxItem item) =>
                item.GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("entryTitle"));
            Assert.Equal(FontWeight.SemiBold, Title(first).FontWeight);
            Assert.Equal(FontWeight.Medium, Title(second).FontWeight);
            // Heavier text in the comparison means "differs", so selecting does not make the rest of the entry heavier.
            Assert.All(first.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("secondary")),
                t => Assert.Equal(FontWeight.Normal, t.FontWeight));
        }
        finally
        {
            window.Close();
        }
    }
}
