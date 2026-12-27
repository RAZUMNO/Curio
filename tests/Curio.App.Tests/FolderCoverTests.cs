using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;

namespace Curio.App.Tests;

public class FolderCoverTests
{
    /// <summary>The board's rise, 3 units of the icon's 46 x 40 grid, in device independent pixels.</summary>
    private const double Rise = 3 * 38.64 / 46;

    [AvaloniaTheory]
    [InlineData("dark", 1.0)]
    [InlineData("dark", 2.0)]
    [InlineData("light", 1.0)]
    [InlineData("light", 2.0)]
    public async Task A_cover_that_rises_under_the_pointer_is_not_cut_at_the_top(string variant, double scale)
    {
        await using var f = await FolderFixture.OpenAsync(3, variant);
        await f.FolderAsync("Art");
        await f.FolderAsync("Photos");
        f.Window.SetRenderScaling(scale);
        var red = new RenderTargetBitmap(new PixelSize(28, 29));
        using (var c = red.CreateDrawingContext()) c.FillRectangle(Brushes.Red, new Rect(0, 0, 28, 29));

        // The first row of the list and one below it.
        foreach (var name in new[] { "Art", "Photos" })
        {
            var item = f.Container(name);
            var icon = item.GetVisualDescendants().OfType<FolderIcon>().Single();
            icon.Cover = red;
            var rest = Tops(f.Window, item, icon, scale, hover: false, $"cover-{variant}-{scale}-{name}-rest");
            var hovered = Tops(f.Window, item, icon, scale, hover: true, $"cover-{variant}-{scale}-{name}-hover");

            // The whole edge moves up by the rise and keeps its tilt: a cut edge is flat and stops short. The outer
            // columns are the edge's ends, where the smoothing decides.
            var columns = rest.Keys.Order().Skip(1).SkipLast(1).ToArray();
            Assert.NotEmpty(columns);
            Assert.All(columns, x => Assert.InRange(rest[x] - hovered[x], (Rise * scale) - 1.01, (Rise * scale) + 1.01));
            Assert.InRange(columns.Average(x => rest[x] - hovered[x]), (Rise * scale) - 0.6, (Rise * scale) + 0.6);
        }
    }

    /// <summary>Per device column, the first row of the red cover.</summary>
    private static Dictionary<int, int> Tops(Window window, Control item, Control icon, double scale, bool hover, string name)
    {
        window.MouseMove(item.TranslatePoint(new Point(hover ? 100 : 600, 20), window)!.Value);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var frame = Snapshots.Capture(window, name);
        var origin = icon.TranslatePoint(default, window)!.Value * scale;
        var tops = new Dictionary<int, int>();
        for (var x = (int)origin.X; x < origin.X + (icon.Bounds.Width * scale); x++)
        {
            // Only the cover's own top edge: further down the folder's front covers it.
            for (var y = (int)(origin.Y - (6 * scale)); y < origin.Y + (8 * scale); y++)
            {
                var pixel = Snapshots.PixelAt(frame, x, y);
                var (a, green, b) = (pixel & 0xff, (pixel >> 8) & 0xff, (pixel >> 16) & 0xff);
                if (Math.Max(a, b) <= 160 || Math.Min(a, b) >= 90 || green >= 90) continue;
                tops[x] = y;
                break;
            }
        }

        return tops;
    }
}
