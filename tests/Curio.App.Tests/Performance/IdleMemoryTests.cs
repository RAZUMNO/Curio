using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Import;
using Curio.Data.Queries;
using Curio.Data.Tests.Performance;

namespace Curio.App.Tests.Performance;

/// <summary>Memory budgets (spec §12; docs/benchmarks/m1-library.md).</summary>
[Collection(AppBenchmarkCollection.Name)]
[Trait("Category", "Performance")]
public class IdleMemoryTests(AppBenchmarkLibrary library, ITestOutputHelper output)
{
    private const double IdleBudgetMb = 150;
    private const long FrameBudgetBytes = 64L << 20;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// The app's working set with the library page open and playback off: 10 s after the first paint (start-up maintenance
    /// still runs then) and once maintenance is done, which is the budget. Run on the built app, so that nothing of a test
    /// runner is counted.
    /// </summary>
    [Fact]
    public async Task Idle_working_set_of_the_app()
    {
        var app = RealApp.Require();
        library.MakeBackupDue();
        using var real = await RealApp.CreateAsync(Directory.CreateTempSubdirectory("curio-bench-x-").FullName, library.Root, Ct);
        var sw = Stopwatch.StartNew();
        real.Start(app);
        while (real.ThumbnailPixels() == 0)
        {
            Assert.True(real.Running && sw.Elapsed < TimeSpan.FromSeconds(60), "the app showed no thumbnail");
            await Task.Delay(20, Ct);
        }

        var settled = 0.0;
        foreach (var seconds in new[] { 4, 10, 60, 90 })
        {
            var wait = TimeSpan.FromSeconds(seconds) - sw.Elapsed;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, Ct);
            settled = real.MemoryMb("VmRSS");
            output.WriteLine($"commit {Measure.Commit()}, {Path.GetFileName(app)}, {RealApp.Theme}, {seconds,3} s after start: working set {settled:F0} MB " +
                             $"(private {real.MemoryMb("RssAnon"):F0} MB, mapped files {real.MemoryMb("RssFile"):F0} MB), peak {real.MemoryMb("VmHWM"):F0} MB");
        }

        foreach (var line in real.LargestMappings(8)) output.WriteLine(line);
        Assert.True(settled < IdleBudgetMb, $"idle working set {settled:F0} MB, budget {IdleBudgetMb} MB");
    }

    /// <summary>A 3840×2160 window full of animations with the largest preview loops (256 px): the decoded frames stay under 64 MB.</summary>
    [AvaloniaFact]
    public async Task Preview_frames_of_a_full_viewport()
    {
        using var f = new HostFixture();
        var frames = Loops.Webp(256, 256, 100, 100, 100, 100);
        var loops = new FakeLoopSource { Loop = _ => frames, Stored = _ => frames };
        var tiles = new FakeTileSource { Info = id => new TileInfo(id, "image/gif", "gif", 256, 256, null, 4, DecodeState.Ok, "inbox") };
        var clock = new ManualPlaybackClock();
        await using var host = await f.OpenAsync(create: true);
        var ui = SearchTestSupport.Ui(AvaloniaUiDispatcher.Instance, f.Tmp.Path) with { Playback = clock };
        var vm = new GridViewModel(host, ui, new FakeSearchEngine(), tiles, loops);
        var window = new Window { Width = 3840, Height = 2160, Content = new ResultsGrid { DataContext = vm } };
        window.Show();
        vm.Items.Append([.. Enumerable.Range(1, 2_000).Select(i => (long)i)]);

        var (most, since) = (0L, Stopwatch.StartNew());
        var total = Stopwatch.StartNew();
        while (since.Elapsed < TimeSpan.FromSeconds(3))
        {
            clock.Tick();
            Dispatcher.UIThread.RunJobs();
            if (vm.Player.DecodedBytes > most)
            {
                most = vm.Player.DecodedBytes;
                since.Restart();
            }

            Assert.True(vm.Player.DecodedBytes <= FrameBudgetBytes, $"{vm.Player.DecodedBytes} bytes of frames");
            Assert.True(total.Elapsed < TimeSpan.FromSeconds(60), "playback never settled");
            await Task.Delay(5, Ct);
        }

        output.WriteLine($"preview frames: {most / 1048576.0:F1} MB at most, {loops.Calls.Count + loops.StoredCalls.Count} loops asked for, budget 64 MB");
        Assert.True(most > FrameBudgetBytes / 2, $"the viewport did not fill the budget: {most} bytes");   // else nothing was tested

        await vm.CloseAsync();
        window.Close();
    }
}
