using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Import;
using Curio.Data.Queries;
using Xunit;

namespace Curio.App.Tests;

/// <summary>
/// Layout cost per scroll step with 500k items (spec §7, ST-10). Headless timings are a proxy;
/// real 60 fps is confirmed by the Windows smoke checklist. Measured on a 4-core cloud VM,
/// Debug build, quiet machine (docs/benchmarks/m0-grid.md): wheel step 0.85–1.18 ms against
/// the 8 ms budget (about 7× headroom); page step 7.0–11.1 ms against 16 ms (only about 1.4×
/// headroom, because ~40 containers are re-prepared per page step), so a loaded machine can
/// get close to that budget.
/// </summary>
[Trait("Category", "Performance")]
public class GridPerformanceTests(ITestOutputHelper output)
{
    [AvaloniaTheory]
    [InlineData(120.0, 8.0)]   // one mouse-wheel notch
    [InlineData(800.0, 16.0)]  // one page
    public void Scroll_step_layout_stays_under_budget(double stepPx, double budgetMs)
    {
        var host = GridHost.Show(500_000);
        var avg = AverageStepMs(host.ScrollTo, stepPx);
        output.WriteLine($"VirtualizingUniformGrid {stepPx}px step: {avg:F2} ms");
        Assert.True(avg < budgetMs, $"avg {avg:F2} ms per {stepPx}px step (budget {budgetMs} ms)");
    }

    // The grid of search results with its real tile template and loader; the tiles' information and thumbnails (small WebPs,
    // decoded as in the app) are answered from memory.
    [AvaloniaTheory]
    [InlineData(120.0, 8.0)]
    [InlineData(800.0, 16.0)]
    public async Task Scroll_step_with_thumbnail_tiles_stays_under_budget(double stepPx, double budgetMs)
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var source = new FakeTileSource
        {
            Info = id => new TileInfo(id, id % 3 == 0 ? "video/mp4" : "image/png", "png", 64, 48, 61_000, 1, DecodeState.Ok, "inbox"),
        };
        var vm = new GridViewModel(host, SearchTestSupport.Ui(AvaloniaUiDispatcher.Instance, f.Tmp.Path), new FakeSearchEngine(), source);
        var view = new ResultsGrid { DataContext = vm };
        var window = new Window { Width = 1280, Height = 800, Content = view };
        window.Show();
        try
        {
            vm.Items.Append([.. Enumerable.Range(1, 100_000).Select(i => (long)i)]);
            Dispatcher.UIThread.RunJobs();
            var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().First();
            // A first pass, not measured, lets the JIT compile the load and draw paths (the shipped app is compiled ahead of
            // time); the measured pass then scrolls through files no tile has shown.
            var from = 0.0;
            void ScrollTo(double y)
            {
                scroll.Offset = new Avalonia.Vector(0, from + y);
                Dispatcher.UIThread.RunJobs();
            }

            AverageStepMs(ScrollTo, stepPx);
            from = 130 * stepPx;
            var warmed = source.ThumbCalls.Count;
            var avg = AverageStepMs(ScrollTo, stepPx);
            Assert.True(source.ThumbCalls.Count > warmed, "the measured pass loaded no thumbnail");
            output.WriteLine($"Thumbnail tiles {stepPx}px step: {avg:F2} ms ({source.InfoCalls.Count} info batches, {source.ThumbCalls.Count} thumbnails)");
            Assert.NotEmpty(source.ThumbCalls);
            Assert.True(avg < budgetMs, $"avg {avg:F2} ms per {stepPx}px step (budget {budgetMs} ms)");
        }
        finally
        {
            await vm.CloseAsync();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ItemsRepeater_baseline_is_reported()
    {
        var repeater = new ItemsRepeater
        {
            ItemsSource = Enumerable.Range(0, 500_000).ToArray(),
            Layout = new UniformGridLayout { MinItemWidth = 160, MinItemHeight = 160 },
            ItemTemplate = GridHost.TileTemplate,
        };
        var scroll = new ScrollViewer { Content = repeater };
        var window = new Window { Width = 1280, Height = 800, Content = scroll };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var avg = AverageStepMs(y => { scroll.Offset = new Avalonia.Vector(0, y); Dispatcher.UIThread.RunJobs(); }, 120.0);
        output.WriteLine($"ItemsRepeater baseline 120px step: {avg:F2} ms");
        Assert.True(avg > 0);
    }

    private static double AverageStepMs(Action<double> scrollTo, double stepPx)
    {
        for (var i = 1; i <= 30; i++)
        {
            scrollTo(i * stepPx);                       // warm-up (JIT, pools)
        }

        var sw = Stopwatch.StartNew();
        for (var i = 31; i <= 130; i++)
        {
            scrollTo(i * stepPx);
        }

        return sw.Elapsed.TotalMilliseconds / 100;
    }
}
