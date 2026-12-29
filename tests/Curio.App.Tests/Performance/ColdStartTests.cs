using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Tests.Performance;

namespace Curio.App.Tests.Performance;

/// <summary>
/// Cold start to first grid paint on 500,000 files with a daily backup due (spec §12: under 1 s;
/// docs/benchmarks/m1-library.md): open the library, show the first chunk, decode the first screen of <c>t256</c>. The
/// backup must not be made before the paint.
/// </summary>
[Collection(AppBenchmarkCollection.Name)]
[Trait("Category", "Performance")]
public class ColdStartTests(AppBenchmarkLibrary library, ITestOutputHelper output)
{
    private const double BudgetMs = 1_000;
    private const int Runs = 5;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// The window in the test process (headless, Skia, JIT). The first run compiles the app's methods as it goes, as the
    /// first start of a JIT build would; runs 2 to 6 are warm. Every run drops the databases from the OS cache first.
    /// </summary>
    [AvaloniaFact]
    public async Task First_grid_paint_headless()
    {
        output.WriteLine($"commit {Measure.Commit()}, {Environment.ProcessorCount} cores, {AppBenchmarkLibrary.Files:N0} files generated in {library.GeneratedSeconds:F1} s");
        var times = new List<double>();
        App.Themes.Apply(RealApp.Theme, ThemeMode.Dark);
        try
        {
            for (var run = 0; run <= Runs; run++) times.Add(await PaintAsync(run));
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }

        output.WriteLine($"theme {RealApp.Theme}");
        var (median, worst) = Measure.Summary(times.Skip(1).ToList());
        output.WriteLine($"first (JIT-cold) {times[0]:F0} ms; warm median {median:F0} ms, worst {worst:F0} ms");

        Assert.True(times[0] < BudgetMs, $"first start {times[0]:F0} ms, budget {BudgetMs} ms");
    }

    private async Task<double> PaintAsync(int run)
    {
        library.MakeBackupDue();
        var backups = library.Backups().Length;
        using var tmp = new Curio.Data.Tests.TempDir();
        var platform = PlatformFactory.CreateDefault();
        var shell = new ShellViewModel(AvaloniaUiDispatcher.Instance, new FakeDialogService(),
            new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), platform);
        var steps = new ConcurrentQueue<(string Name, double At)>();
        var sw = new Stopwatch();
        shell.OpenForTests = (request, progress, ct) => LibraryHost.OpenAsync(request, platform, progress, ct,
            new HostOptions { Step = name => steps.Enqueue((name, sw.Elapsed.TotalMilliseconds)) });
        var window = new MainWindow { DataContext = shell, Width = 1280, Height = 800 };
        window.Show();
        library.DropFromCache();

        sw.Start();
        var open = shell.OpenLibraryAsync(new HostOpenRequest(library.Root, Create: false));
        double? opened = null;
        int tiles;
        while (true)
        {
            Dispatcher.UIThread.RunJobs();
            if (open.IsCompleted) opened ??= sw.Elapsed.TotalMilliseconds;
            var shown = window.GetVisualDescendants().OfType<TileView>().Where(t => t.IsEffectivelyVisible).Select(t => t.DataContext as FileTile).ToList();
            tiles = shown.Count;
            if (tiles > 0 && shown.All(t => t?.Thumbnail is not null)) break;
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), "no first paint");
            await Task.Delay(1, Ct);
        }

        using var frame = window.CaptureRenderedFrame();
        var painted = sw.Elapsed.TotalMilliseconds;
        Assert.Equal(backups, library.Backups().Length);   // the backup waits until after the paint

        output.WriteLine($"run {run}: host open {opened ?? painted:F0} ms, painted {painted:F0} ms ({tiles} tiles) | " +
                         string.Join(", ", steps.Select(s => $"{s.Name} {s.At:F0}")));
        if (run == Runs)
        {
            // The due backup is then made, by maintenance, some seconds later.
            while (library.Backups().Length == backups)
            {
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(90), "the due backup was never made");
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(100, Ct);
            }

            output.WriteLine($"backup file appeared {sw.Elapsed.TotalMilliseconds - painted:F0} ms after the paint");
        }

        var closing = shell.CloseLibraryAsync();
        while (!closing.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5, Ct);
        }

        await closing;
        window.Close();
        return painted;
    }

    /// <summary>The built app as a new process: from start to the first screen of thumbnails on a virtual X server.</summary>
    [Fact]
    public async Task First_grid_paint_of_the_app()
    {
        var app = RealApp.Require();
        var cold = new List<double>();
        var warm = new List<double>();
        foreach (var (drop, times) in new[] { (true, cold), (false, warm) })
        {
            for (var run = 0; run < Runs; run++) times.Add(await StartAsync(app, drop));
            var (median, worst) = Measure.Summary(times);
            output.WriteLine($"{RealApp.Theme}: {Path.GetFileName(app)}, {(drop ? "cold" : "warm")} file cache: median {median:F0} ms, worst {worst:F0} ms of {Runs} " +
                             $"({string.Join(", ", times.Select(t => t.ToString("F0")))})");
        }

        var (coldMedian, _) = Measure.Summary(cold);
        Assert.True(coldMedian < BudgetMs, $"cold start {coldMedian:F0} ms, budget {BudgetMs} ms");
    }

    // Start of the process to the first screen being full of thumbnails (the last time their count grew).
    private async Task<double> StartAsync(string app, bool dropCache)
    {
        library.MakeBackupDue();
        var backups = library.Backups().Length;
        using var real = await RealApp.CreateAsync(Directory.CreateTempSubdirectory("curio-bench-x-").FullName, library.Root, Ct);
        if (dropCache)
        {
            library.DropFromCache();
            Measure.DropFromCache(Directory.GetFiles(Path.GetDirectoryName(app)!));
        }

        var sw = Stopwatch.StartNew();
        real.Start(app);
        var (most, at) = (0, 0.0);
        while (most == 0 || sw.Elapsed.TotalMilliseconds - at < 1_000)
        {
            var pixels = real.ThumbnailPixels();
            if (pixels > most)
            {
                (most, at) = (pixels, sw.Elapsed.TotalMilliseconds);
                Assert.Equal(backups, library.Backups().Length);   // the backup waits until after the paint
            }

            Assert.True(real.Running && sw.Elapsed < TimeSpan.FromSeconds(60), "the app showed no thumbnail");
            await Task.Delay(10, Ct);
        }

        return at;
    }
}
