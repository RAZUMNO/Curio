using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.Themes;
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
/// get close to that budget. The tests that draw real tiles run once with each theme's painter.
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
    // decoded as in the app) are answered from memory. Playback is on: the videos in view play before the measured pass,
    // which then stops them, and every step tells the player what left and entered the view.
    [AvaloniaTheory]
    [MemberData(nameof(Steps))]
    public async Task Scroll_step_with_thumbnail_tiles_stays_under_budget(string key, double stepPx, double budgetMs,
        bool everySelected)
    {
        using var theme = Theme(key);
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var source = new FakeTileSource
        {
            // Named, so that a selected tile has its name to lay out.
            Info = id => new TileInfo(id, id % 3 == 0 ? "video/mp4" : "image/png", "png", 64, 48, 61_000, 1, DecodeState.Ok, "inbox",
                $"A file with a long name, number {id}.png"),
        };
        var clock = new ManualPlaybackClock();
        var loop = Loops.Webp(256, 192, 100, 100);
        var loops = new FakeLoopSource { Loop = _ => loop, Stored = _ => loop };
        var ui = SearchTestSupport.Ui(AvaloniaUiDispatcher.Instance, f.Tmp.Path) with { Playback = clock };
        var vm = new GridViewModel(host, ui, new FakeSearchEngine(), source, loops).WithAnimations();
        var view = new ResultsGrid { DataContext = vm };
        var window = new Window { Width = 1280, Height = 800, Content = view };
        window.Show();
        try
        {
            vm.Items.Append([.. Enumerable.Range(1, 100_000).Select(i => (long)i)]);
            Dispatcher.UIThread.RunJobs();
            if (everySelected)
            {
                vm.Selection.SelectAll();
                Dispatcher.UIThread.RunJobs();
                Assert.All(view.GetVisualDescendants().OfType<TileView>(), t => Assert.True(t.IsSelected));
            }

            var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().First();
            // A first pass, not measured, lets the JIT compile the load and draw paths (the shipped app is compiled ahead of
            // time); the measured pass then scrolls through files no tile has shown.
            var from = 0.0;
            void ScrollTo(double y)
            {
                scroll.Offset = new Avalonia.Vector(0, from + y);
                clock.Tick(16);
                Dispatcher.UIThread.RunJobs();
            }

            AverageStepMs(ScrollTo, stepPx);
            from = 130 * stepPx;
            ScrollTo(0);
            var start = Environment.TickCount64;
            while (vm.Player.DecodedBytes == 0)
            {
                Assert.True(Environment.TickCount64 - start < 30_000, "nothing started to play");
                clock.Tick();
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }

            var warmed = source.ThumbCalls.Count;
            var avg = AverageStepMs(ScrollTo, stepPx);
            Assert.True(source.ThumbCalls.Count > warmed, "the measured pass loaded no thumbnail");
            output.WriteLine($"{key}: thumbnail tiles{(everySelected ? ", all selected," : "")} {stepPx}px step: {avg:F2} ms ({source.InfoCalls.Count} info batches, {source.ThumbCalls.Count} thumbnails)");
            Assert.NotEmpty(source.ThumbCalls);
            Assert.True(avg < budgetMs, $"avg {avg:F2} ms per {stepPx}px step (budget {budgetMs} ms)");
        }
        finally
        {
            await vm.CloseAsync();
            window.Close();
        }
    }

    // Scrolling while the viewport is full of playing tiles. The offset goes back and forth by one step, so that tiles stay
    // in view and go on playing (of a page step, only the row the two pages share). Every step ticks the player, and a step
    // takes 16 ms of real time: decodes run on their worker threads meanwhile, and their frames are put on screen by the
    // next step, inside what it measures. With the setting off nothing may be decoded.
    // Timed against the budget: the UI thread's own work of a step (scroll, layout, the tick, what was posted to it). The
    // headless platform's software rendering of the tiles is reported apart, as for the tick below: it costs some 20 ms a
    // frame whether anything plays or not (the app draws with the GPU), and only lands in a step because of its real time.
    [AvaloniaTheory]
    [MemberData(nameof(PlayingSteps))]
    public async Task Scroll_step_over_playing_tiles_stays_under_budget(string key, double stepPx, double budgetMs,
        bool playWhileScrolling)
    {
        using var theme = Theme(key);
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var source = new FakeTileSource { Info = id => new TileInfo(id, "video/mp4", "mp4", 64, 48, 61_000, 100, DecodeState.Ok, "inbox") };
        var clock = new ManualPlaybackClock();
        var loop = Loops.Webp(256, 192, [.. Enumerable.Repeat(100, 10)]);
        var posted = new QueuedUiDispatcher();
        var ui = SearchTestSupport.Ui(posted, f.Tmp.Path) with { Playback = clock };
        var vm = new GridViewModel(host, ui, new FakeSearchEngine(), source, new FakeLoopSource { Loop = _ => loop, Stored = _ => loop }).WithAnimations();
        vm.Player.PlayWhileScrolling = playWhileScrolling;
        var view = new ResultsGrid { DataContext = vm };
        var window = new Window { Width = 1280, Height = 800, Content = view };
        window.Show();
        try
        {
            vm.Items.Append([.. Enumerable.Range(1, 100_000).Select(i => (long)i)]);
            Dispatcher.UIThread.RunJobs();
            var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().First();
            const double from = 4_000;
            scroll.Offset = new Avalonia.Vector(0, from);
            Dispatcher.UIThread.RunJobs();
            var start = Environment.TickCount64;
            while (vm.Player.InViewCount == 0 || PlayingInView() < vm.Player.InViewCount)
            {
                Assert.True(Environment.TickCount64 - start < 30_000, $"only {PlayingInView()} of {vm.Player.InViewCount} tiles play");
                clock.Tick();
                posted.RunAll();
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }

            var full = PlayingInView();
            var (sw, render) = (new Stopwatch(), new Stopwatch());

            // The thread sleeps between steps, so that what the workers post is run, and timed, by a step.
            double Step(int i)
            {
                sw.Restart();
                scroll.Offset = new Avalonia.Vector(0, from + (i % 2 * stepPx));
                window.UpdateLayout();
                clock.Tick(16);
                posted.RunAll();
                window.UpdateLayout();
                sw.Stop();
                var ms = sw.Elapsed.TotalMilliseconds;
                render.Start();
                Dispatcher.UIThread.RunJobs();   // the render, when one is due
                render.Stop();
                var left = 16 - (ms + 1);
                if (left > 0) Thread.Sleep(TimeSpan.FromMilliseconds(left));
                return ms;
            }

            for (var i = 1; i <= 30; i++) Step(i);   // warm-up
            var decoded = vm.Player.FramesDecoded;
            render.Reset();
            var times = new double[200];
            for (var i = 0; i < times.Length; i++) times[i] = Step(31 + i);
            decoded = vm.Player.FramesDecoded - decoded;
            var playing = PlayingInView();

            var avg = times.Average();
            Array.Sort(times);
            output.WriteLine($"{key}: playing tiles {stepPx}px step, play while scrolling {(playWhileScrolling ? "on" : "off")}: "
                + $"avg {avg:F2}, p50 {times[times.Length / 2]:F2}, p95 {times[times.Length * 95 / 100]:F2}, max {times[^1]:F2} ms "
                + $"({full} playing at rest, {playing} after the steps, {decoded} frames decoded); headless software render "
                + $"{render.Elapsed.TotalMilliseconds / times.Length:F2} ms per step on top");
            if (playWhileScrolling) Assert.True(decoded > 0, "nothing was decoded while scrolling");
            else Assert.Equal(0, decoded);
            Assert.True(playing > 0, "no playing tile stayed in view");
            Assert.True(avg < budgetMs, $"avg {avg:F2} ms per {stepPx}px step (budget {budgetMs} ms)");
        }
        finally
        {
            await vm.CloseAsync();
            window.Close();
        }

        int PlayingInView() => view.GetVisualDescendants().OfType<ListBoxItem>()
            .Count(c => c.DataContext is FileTile { PreviewFrame: not null });
    }

    // Scrolling on into new videos: a wheel notch every 100 ms (1,200 px/s), or a page every 500 ms, in frames of 16 ms of real
    // time. Tiles stay in view longer than the dwell time, so their loops are read, their buffers made and their first frames
    // decoded while the grid moves. A step's cost is the UI thread's time of all its frames: the scroll itself and what the
    // tiles that came in bring with them.
    [AvaloniaTheory]
    [MemberData(nameof(StartingSteps))]
    public async Task Scroll_step_with_tiles_starting_stays_under_budget(string key, double stepPx, int framesPerStep, int steps,
        double budgetMs)
    {
        using var theme = Theme(key);
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var source = new FakeTileSource { Info = id => new TileInfo(id, "video/mp4", "mp4", 64, 48, 61_000, 100, DecodeState.Ok, "inbox") };
        var clock = new ManualPlaybackClock();
        var loop = Loops.Webp(256, 192, [.. Enumerable.Repeat(100, 10)]);
        var loops = new FakeLoopSource { Loop = _ => loop, Stored = _ => loop };
        var posted = new QueuedUiDispatcher();
        var ui = SearchTestSupport.Ui(posted, f.Tmp.Path) with { Playback = clock };
        var vm = new GridViewModel(host, ui, new FakeSearchEngine(), source, loops).WithAnimations();
        var view = new ResultsGrid { DataContext = vm };
        var window = new Window { Width = 1280, Height = 800, Content = view };
        window.Show();
        try
        {
            vm.Items.Append([.. Enumerable.Range(1, 100_000).Select(i => (long)i)]);
            Dispatcher.UIThread.RunJobs();
            var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().First();
            var (sw, y, frames) = (new Stopwatch(), 0.0, new List<double>());

            // The timer of the player ticks every 100 ms: every sixth frame of 16 ms. The clock moves on every frame.
            var frame = 0;
            double Frame(double move)
            {
                sw.Restart();
                if (move > 0)
                {
                    scroll.Offset = new Avalonia.Vector(0, y += move);
                    window.UpdateLayout();
                }

                if (++frame % 6 == 0) clock.Tick(96);
                posted.RunAll();
                window.UpdateLayout();
                sw.Stop();
                var ms = sw.Elapsed.TotalMilliseconds;
                Dispatcher.UIThread.RunJobs();   // the render, when one is due: not timed (software, see above)
                var left = 16 - (ms + 1);
                if (left > 0) Thread.Sleep(TimeSpan.FromMilliseconds(left));
                return ms;
            }

            double Step()
            {
                var total = 0.0;
                for (var i = 0; i < framesPerStep; i++)
                {
                    var ms = Frame(i == 0 ? stepPx : 0);
                    frames.Add(ms);
                    total += ms;
                }

                return total;
            }

            for (var i = 0; i < 20; i++) Step();   // warm-up
            var (read, decoded) = (loops.Calls.Count + loops.StoredCalls.Count, vm.Player.FramesDecoded);
            frames.Clear();
            var times = new double[steps];
            for (var i = 0; i < times.Length; i++) times[i] = Step();
            (read, decoded) = (loops.Calls.Count + loops.StoredCalls.Count - read, vm.Player.FramesDecoded - decoded);
            var playing = view.GetVisualDescendants().OfType<ListBoxItem>().Count(c => c.DataContext is FileTile { PreviewFrame: not null });

            var avg = times.Average();
            Array.Sort(times);
            frames.Sort();
            output.WriteLine($"{key}: tiles starting, {stepPx}px every {framesPerStep} frames: step avg {avg:F2}, p95 {times[times.Length * 95 / 100]:F2}, "
                + $"max {times[^1]:F2} ms; frame p95 {frames[frames.Count * 95 / 100]:F2}, max {frames[^1]:F2} ms "
                + $"({read} loops read, {decoded} frames decoded, {playing} playing at the end, over {steps} steps)");
            Assert.True(read > 0, "no loop was read while scrolling");
            Assert.True(avg < budgetMs, $"avg {avg:F2} ms per {stepPx}px step (budget {budgetMs} ms)");
        }
        finally
        {
            await vm.CloseAsync();
            window.Close();
        }
    }

    // What playing costs the UI thread per tick of the shared timer: starting 40 decodes (which run elsewhere), then
    // copying the 40 frames, telling the tiles and drawing them.
    [AvaloniaTheory]
    [MemberData(nameof(PackData.Keys), MemberType = typeof(PackData))]
    public async Task A_tick_with_40_playing_tiles_stays_under_budget(string key)
    {
        using var theme = Theme(key);
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var source = new FakeTileSource { Info = id => new TileInfo(id, "image/gif", "gif", 256, 256, null, 2, DecodeState.Ok, "inbox") };
        var loop = Loops.Webp(256, 256, 100, 100);
        var clock = new ManualPlaybackClock();
        var ui = SearchTestSupport.Ui(AvaloniaUiDispatcher.Instance, f.Tmp.Path) with { Playback = clock };
        var vm = new GridViewModel(host, ui, new FakeSearchEngine(), source, new FakeLoopSource { Loop = _ => loop, Stored = _ => loop }).WithAnimations();
        var decodes = new List<Task>();
        vm.Player.Work = work =>
        {
            var task = Task.Run(work);
            decodes.Add(task);
            return task;
        };
        var view = new ResultsGrid { DataContext = vm };
        var window = new Window { Width = 1400, Height = 1100, Content = view };
        window.Show();
        try
        {
            vm.Items.Append([.. Enumerable.Range(1, 40).Select(i => (long)i)]);
            var start = Environment.TickCount64;
            while (vm.Player.DecodedBytes < 40L * 256 * 256 * 4 * 2)
            {
                Assert.True(Environment.TickCount64 - start < 30_000, $"only {vm.Player.DecodedBytes} bytes play");
                clock.Tick();
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }

            var (sw, render) = (new Stopwatch(), new Stopwatch());
            var (ticks, drawn) = (50, 0);
            foreach (var tile in Enumerable.Range(0, 40).Select(i => vm.Items[i]))
            {
                tile.PropertyChanged += (_, e) => drawn += e.PropertyName == nameof(FileTile.PreviewFrame) ? 1 : 0;
            }

            for (var i = -10; i < ticks; i++)
            {
                await Task.WhenAll(decodes);
                decodes.Clear();
                Dispatcher.UIThread.RunJobs();
                if (i == 0)
                {
                    sw.Reset();
                    render.Reset();
                    drawn = 0;
                }

                sw.Start();
                clock.Tick();
                sw.Stop();
                // Only a few decode at once: each one that ends starts the next, until all 40 had their turn.
                do
                {
                    var running = decodes.ToArray();
                    decodes.Clear();
                    await Task.WhenAll(running);   // on the worker threads: not the UI thread's time
                    sw.Start();
                    Dispatcher.UIThread.RunJobs();
                    sw.Stop();
                }
                while (decodes.Count > 0);
                render.Start();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                render.Stop();
            }

            var avg = sw.Elapsed.TotalMilliseconds / ticks;
            output.WriteLine($"{key}: 40 playing 256x256 tiles: {avg:F2} ms of UI thread per tick, and {render.Elapsed.TotalMilliseconds / ticks:F2} ms "
                + $"for the headless software render ({drawn} frames in {ticks} ticks)");
            Assert.Equal(40 * ticks, drawn);
            Assert.True(avg < 8, $"avg {avg:F2} ms per tick");
        }
        finally
        {
            await vm.CloseAsync();
            window.Close();
        }
    }

    // One mouse-wheel notch and one page, with each theme's tile; also with every tile selected.
    public static TheoryData<string, double, double, bool> Steps()
    {
        var data = new TheoryData<string, double, double, bool>();
        foreach (var theme in ThemeList.All)
        {
            foreach (var all in (bool[])[false, true])
            {
                data.Add(theme.Key, 120, 8, all);
                data.Add(theme.Key, 800, 16, all);
            }
        }

        return data;
    }

    public static TheoryData<string, double, double, bool> PlayingSteps()
    {
        var data = new TheoryData<string, double, double, bool>();
        foreach (var theme in ThemeList.All)
        {
            foreach (var playing in (bool[])[true, false])
            {
                data.Add(theme.Key, 120, 8, playing);
                data.Add(theme.Key, 800, 16, playing);
            }
        }

        return data;
    }

    public static TheoryData<string, double, int, int, double> StartingSteps()
    {
        var data = new TheoryData<string, double, int, int, double>();
        foreach (var theme in ThemeList.All)
        {
            data.Add(theme.Key, 120, 6, 100, 8);
            data.Add(theme.Key, 800, 31, 30, 16);
        }

        return data;
    }

    /// <summary>The theme while it is held; Curio again after.</summary>
    private static IDisposable Theme(string key)
    {
        App.Themes.Apply(key, ThemeMode.Dark);
        return new Restore();
    }

    private sealed class Restore : IDisposable
    {
        public void Dispose() => App.Themes.Apply("curio", ThemeMode.System);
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
