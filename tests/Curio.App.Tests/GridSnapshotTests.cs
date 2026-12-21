using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Files;
using Curio.Core.Import;
using Curio.Data.Maintenance;
using Curio.Core.Search;
using Curio.Media.Files;
using Curio.Media.Imaging;
using Curio.TestSupport;
using NetVips;
using Image = NetVips.Image;

namespace Curio.App.Tests;

public class GridSnapshotTests
{
    private static byte[] Colour(int width, int height, double r, double g, double b, string format)
    {
        using var black = Image.Black(width, height, bands: 3);
        using var filled = (black + new[] { r, g, b }).Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Srgb);
        return filled.WriteToBuffer(format);
    }

    private static byte[] AnimatedGif()
    {
        using var first = Image.Black(200, 160, bands: 3);
        using var second = (first + new double[] { 210, 90, 60 }).Cast(Enums.BandFormat.Uchar);
        using var strip = first.Join(second, Enums.Direction.Vertical).Copy(interpretation: Enums.Interpretation.Srgb);
        using var paged = strip.Mutate(m => m.Set(GValue.GIntType, "page-height", 160));
        return paged.WriteToBuffer(".gif");
    }

    [AvaloniaFact]
    public async Task Grid_thumbnails()
    {
        using var f = new HostFixture();
        var frame = Colour(320, 180, 60, 120, 90, ".png");
        var options = new HostOptions
        {
            Ffmpeg = f.NoFfmpeg(),
            WrapAnalyzer = (session, _) => new MediaAnalyzer(new DecodeMemoryGate(), new QuarantineMarkers(session.Layout, new FileStore()),
                new FakeVideoProbe(new VideoInfo(83_000, 320, 180, true, 2000, "h264"), frame)),
        };
        await using var host = await f.OpenAsync(create: true, options);
        var source = Path.Combine(f.Tmp.Path, "src");
        Directory.CreateDirectory(source);
        // Newest first in the grid: written in the reverse of the order they are meant to show in.
        (string Name, byte[] Bytes)[] files =
        [
            ("a-unsupported.bmp", [.. "BM"u8, .. new byte[120]]),
            ("b-clip.mp4", [0, 0, 0, 0x18, .. "ftypisom"u8, 0, 0, 2, 0, .. "isomiso2mp41"u8]),
            ("c-moving.gif", AnimatedGif()),
            ("d-broken.png", Colour(120, 120, 200, 200, 40, ".png")),
            ("e-portrait.jpg", Colour(180, 300, 90, 90, 190, ".jpg")),
            ("f-landscape.png", Colour(400, 240, 190, 80, 90, ".png")),
        ];
        var imports = new ImportSources(host);
        foreach (var (name, bytes) in files)
        {
            var path = Path.Combine(source, name);
            await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);
            await imports.EnqueueAsync(new ImportScan([path], 0, 0, new Dictionary<RecycleVolumeState, int>()), deleteOriginals: false);
            await host.Scheduler.WhenIdleAsync();
            f.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        await host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE files SET decode_state = 'quarantined' WHERE width = 120";
            return cmd.ExecuteNonQuery();
        }, TestContext.Current.CancellationToken);

        var ui = SearchTestSupport.Ui(AvaloniaUiDispatcher.Instance, f.Tmp.Path);
        var vm = new GridViewModel(host, ui);
        var view = new ResultsGrid { DataContext = vm };
        var window = new Window { Width = 560, Height = 380, Content = view };
        window.Show();
        try
        {
            await vm.RunAsync(new SearchRequest(new AndNode([]), LibraryView.All, SortOrder.Default));
            FileTile[] Shown() => [.. view.GetVisualDescendants().OfType<ListBoxItem>().Select(i => i.DataContext).OfType<FileTile>()];
            var start = Environment.TickCount64;
            while (true)
            {
                Dispatcher.UIThread.RunJobs();
                var tiles = Shown();
                if (tiles.Length == 6 && tiles.All(t => t.Info is not null) && tiles.Count(t => t.Thumbnail is not null) == 4) break;
                Assert.True(Environment.TickCount64 - start < 30_000,
                    "timed out: " + string.Join(", ", tiles.Select(t => $"{t.Info?.Mime}/{t.State}/{t.Thumbnail is not null}")));
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            var shown = Shown().OrderByDescending(t => t.Id).ToArray();
            Assert.Equal([null, null, null, "GIF", "1:23", "BMP"], shown.Select(t => t.Badge));
            Assert.Equal(TilePlaceholder.Quarantined, shown[2].Placeholder);
            Assert.Equal(Strings.GridQuarantinedTooltip, shown[2].Tooltip);
            Assert.Equal(TilePlaceholder.Unsupported, shown[5].Placeholder);
            var drawn = view.GetVisualDescendants().OfType<TileView>().ToArray();
            Assert.Equal(Strings.GridQuarantinedTooltip, Assert.Single(drawn.Select(ToolTip.GetTip).OfType<string>()));
            Assert.Equal(2, drawn.Count(t => t.Icon is not null));   // the quarantined and the unsupported file
            var rendered = Snapshots.Capture(window, "grid-thumbnails");
            Assert.True(Snapshots.DistinctColors(rendered) >= 6);
        }
        finally
        {
            await vm.CloseAsync();
            window.Close();
        }
    }
}
