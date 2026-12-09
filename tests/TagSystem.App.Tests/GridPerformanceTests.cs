using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;
using Xunit;

namespace TagSystem.App.Tests;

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
