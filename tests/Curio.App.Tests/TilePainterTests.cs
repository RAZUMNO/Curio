using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Import;
using Curio.Data.Queries;

namespace Curio.App.Tests;

public class TilePainterTests
{
    private static TileInfo Info(long id, string? name = null) =>
        new(id, "image/png", "png", 64, 48, null, 1, DecodeState.Ok, "inbox", name);

    [AvaloniaTheory]
    [InlineData(156, 204, true)]
    [InlineData(300, 200, false)]
    [InlineData(200, 200, true)]
    [InlineData(0, 10, false)]
    public void A_picture_fills_only_when_little_is_cut(int width, int height, bool fills) =>
        Assert.Equal(fills, TileView.Fills(new Size(width, height), new Size(156, 204)));

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task Selected_hovered_and_focused_look_different_in_grey(string variant)
    {
        await using var grid = await Grid.ShowAsync(new FakeTileSource { HasThumb = _ => false }, 8,
            theme: variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light);
        var tile = grid.Tiles[1];
        var container = tile.FindAncestorOfType<ListBoxItem>()!;
        // The tile and the 4 px round it, where frames and outlines go.
        byte[] Look()
        {
            Dispatcher.UIThread.RunJobs();
            var frame = Snapshots.Capture(grid.Window, $"mda-tile-states-{variant}");
            var at = tile.TranslatePoint(default, grid.Window)!.Value;
            var (x0, y0, w, h) = ((int)at.X - 4, (int)at.Y - 4, (int)tile.Bounds.Width + 8, (int)tile.Bounds.Height + 8);
            var grey = new byte[w * h];
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var p = Snapshots.PixelAt(frame, x0 + x, y0 + y);
                    grey[(y * w) + x] = (byte)((0.2126 * (p & 255)) + (0.7152 * ((p >> 8) & 255)) + (0.0722 * ((p >> 16) & 255)));
                }
            }

            return grey;
        }

        var looks = new Dictionary<string, byte[]> { ["plain"] = Look() };
        var middle = tile.TranslatePoint(new Point(tile.Bounds.Width / 2, tile.Bounds.Height / 2), grid.Window)!.Value;
        grid.Window.MouseMove(middle);
        looks["hovered"] = Look();
        grid.Window.MouseMove(new Point(grid.Window.Width - 2, grid.Window.Height - 2));
        container.Focus(NavigationMethod.Tab);
        looks["focused"] = Look();
        grid.Vm.Selection.Select(1);
        looks["selected and focused"] = Look();
        grid.Window.FocusManager!.Focus(null);
        looks["selected"] = Look();

        foreach (var (a, first) in looks)
        {
            foreach (var (b, second) in looks)
            {
                if (a == b) continue;
                var differ = first.Zip(second).Count(p => Math.Abs(p.First - p.Second) > 24);
                Assert.True(differ > 300, $"{a} and {b} differ in {differ} pixels only");
            }
        }
    }

    [AvaloniaFact]
    public async Task A_file_without_a_picture_shows_its_icon()
    {
        await using var grid = await Grid.ShowAsync(new FakeTileSource { HasThumb = _ => false }, 1);
        var tile = grid.Tiles[0];

        Assert.NotNull(tile.Icon);
        var frame = Snapshots.Capture(grid.Window, "mda-tile-no-picture");
        var centre = tile.TranslatePoint(new Point(tile.Bounds.Width / 2, tile.Bounds.Height / 2), grid.Window)!.Value;
        var colours = new HashSet<uint>();
        for (var x = -16; x <= 16; x++)
        {
            for (var y = -16; y <= 16; y++) colours.Add(Snapshots.PixelAt(frame, (int)centre.X + x, (int)centre.Y + y));
        }

        Assert.True(colours.Count > 1, "only the mat");
    }

    [AvaloniaFact]
    public async Task The_first_tile_stands_16_from_the_left_and_4_below_the_top()
    {
        await using var grid = await Grid.ShowAsync(new FakeTileSource(), 1);

        Assert.Equal(new Point(16, 4), grid.Tiles[0].TranslatePoint(default, grid.View)!.Value);
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    public async Task Gaps_are_equal_at_every_scale(double scale)
    {
        await using var grid = await Grid.ShowAsync(new FakeTileSource(), 60, scale: scale);
        foreach (var width in new[] { 640.0, 700, 863, 904, 1001 })
        {
            grid.Window.Width = width;
            Dispatcher.UIThread.RunJobs();
            var boxes = grid.View.GetVisualDescendants().OfType<TileView>().Where(t => t.IsEffectivelyVisible)
                .Select(t => new Rect(t.TranslatePoint(default, grid.Window)!.Value * scale, t.Bounds.Size * scale))
                .ToList();
            var rows = boxes.GroupBy(b => Math.Round(b.Y, 3)).OrderBy(g => g.Key).Select(g => g.OrderBy(b => b.X).ToList()).ToList();
            var gap = Math.Round(8 * scale);
            Assert.All(boxes, b =>
            {
                Assert.Equal(Math.Round(b.X), b.X, 0.001);
                Assert.Equal(Math.Round(b.Width), b.Width, 0.001);
                Assert.True(b.Width >= (156 * scale) - 1 && b.Height >= (204 * scale) - 1, $"{b} at {width}");
            });
            Assert.True(boxes.Max(b => b.Width) - boxes.Min(b => b.Width) <= 1.001, $"widths differ at {width}");
            foreach (var row in rows)
            {
                Assert.All(row.Zip(row.Skip(1)), p => Assert.Equal(gap, p.Second.X - p.First.Right, 0.001));
            }

            Assert.All(rows.Zip(rows.Skip(1)), p => Assert.Equal(gap, p.Second[0].Y - p.First[0].Bottom, 0.001));
        }
    }

    [AvaloniaFact]
    public async Task A_tile_is_named_after_its_file()
    {
        string?[] names = ["rousseau_tiger_buffalo.png", ".gitignore", "a\u202Egnp.exe", null, "two.tar.gz"];
        await using var grid = await Grid.ShowAsync(new FakeTileSource { Info = id => Info(id, names[id - 1]) }, names.Length);
        var containers = grid.Tiles.Select(t => t.FindAncestorOfType<ListBoxItem>()!).ToList();

        Assert.Equal(["rousseau_tiger_buffalo", ".gitignore", "agnp", "Image", "two.tar"], containers.Select(AutomationProperties.GetName));
        // What the file is stays said, after the name.
        Assert.Equal("Image", AutomationProperties.GetHelpText(containers[0]));
    }

    /// <summary>The grid of results over answered-from-memory tiles.</summary>
    private sealed record Grid(HostFixture Fixture, LibraryHost Host, GridViewModel Vm, ResultsGrid View, Window Window)
        : IAsyncDisposable
    {
        public List<TileView> Tiles => [.. View.GetVisualDescendants().OfType<TileView>()
            .Where(t => t.IsEffectivelyVisible).OrderBy(t => ((FileTile)t.DataContext!).Id)];

        public static async Task<Grid> ShowAsync(FakeTileSource source, int files, double scale = 1, ThemeVariant? theme = null)
        {
            var f = new HostFixture();
            var host = await f.OpenAsync(create: true);
            var vm = new GridViewModel(host, SearchTestSupport.Ui(AvaloniaUiDispatcher.Instance, f.Tmp.Path), new FakeSearchEngine(), source);
            var view = new ResultsGrid { DataContext = vm };
            var window = new Window { Width = 904, Height = 600, Content = view, RequestedThemeVariant = theme };
            window.Show();
            window.SetRenderScaling(scale);
            vm.Items.Append([.. Enumerable.Range(1, files).Select(i => (long)i)]);
            var grid = new Grid(f, host, vm, view, window);
            await SearchTestSupport.UntilAsync(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return grid.Tiles.Count > 0 && grid.Tiles.All(t => ((FileTile)t.DataContext!).Info is not null);
            }, "the tiles");
            return grid;
        }

        public async ValueTask DisposeAsync()
        {
            Window.Close();
            await Vm.CloseAsync();
            await Host.DisposeAsync();
            Fixture.Dispose();
        }
    }
}
