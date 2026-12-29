using System.Buffers.Binary;
using System.Diagnostics;
using Curio.App.Services;
using Curio.App.Themes;

namespace Curio.App.Tests.Performance;

/// <summary>
/// The built app, run as a process of its own on a virtual X server (Xvfb, Linux), opening the benchmark library as the
/// last used one. <c>CURIO_BENCH_APP</c> names what to run: a published NativeAOT executable, or <c>Curio.dll</c>
/// (run with <c>dotnet</c>, so JIT). Without it, or without Xvfb, the benchmarks that need the app are skipped. The screen
/// <c>CURIO_BENCH_THEME</c> is the key of the theme to start with (Curio without it). The screen
/// is read from Xvfb's framebuffer file: the benchmark thumbnails are magenta, which nothing else in the app is.
/// </summary>
internal sealed class RealApp : IDisposable
{
    public const string Variable = "CURIO_BENCH_APP";

    public static string Theme { get; } = ThemeList.Find(Environment.GetEnvironmentVariable("CURIO_BENCH_THEME")).Key;

    private const string Xvfb = "/usr/bin/Xvfb";
    private readonly string _folder;
    private readonly Process _server;
    private Process? _app;

    private RealApp(string folder, Process server)
    {
        _folder = folder;
        _server = server;
    }

    public static string Require()
    {
        var app = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrEmpty(app) || !File.Exists(app)) Assert.Skip($"set {Variable} to a published Curio or its .dll");
        if (!OperatingSystem.IsLinux() || !File.Exists(Xvfb)) Assert.Skip("needs Xvfb (Linux)");
        return app!;
    }

    /// <summary>Starts a new X server; the app is started by <see cref="Start"/>.</summary>
    public static async Task<RealApp> CreateAsync(string folder, string libraryRoot, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.Combine(folder, "screen"));
        new AppSettingsStore(Path.Combine(folder, "data", "Curio", "settings.json"))
            .Save(new AppSettings { LastLibraryPath = libraryRoot, PlayInGrid = PlayInGrid.Off, Theme = Theme });
        var display = 90 + Environment.ProcessId % 100;
        var server = Process.Start(new ProcessStartInfo(Xvfb,
            [$":{display}", "-screen", "0", "1280x800x24", "-fbdir", Path.Combine(folder, "screen")]) { RedirectStandardError = true })!;
        var real = new RealApp(folder, server) { Display = $":{display}" };
        var sw = Stopwatch.StartNew();
        while (!File.Exists(real.Screen) || !File.Exists($"/tmp/.X11-unix/X{display}"))
        {
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10) && !server.HasExited, "Xvfb did not start");
            await Task.Delay(20, ct);
        }

        await Task.Delay(200, ct);
        return real;
    }

    private string Display { get; init; } = "";

    private string Screen => Path.Combine(_folder, "screen", "Xvfb_screen0");

    public void Start(string app)
    {
        var start = app.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? new ProcessStartInfo("dotnet", [app])
            : new ProcessStartInfo(app);
        start.Environment["DISPLAY"] = Display;
        start.Environment["XDG_DATA_HOME"] = Path.Combine(_folder, "data");
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        _app = Process.Start(start)!;
        _app.BeginOutputReadLine();
        _app.BeginErrorReadLine();
    }

    public bool Running => _app is { HasExited: false };

    /// <summary>How many of the sampled screen pixels (every 8th in both directions) are the thumbnails' magenta.</summary>
    public int ThumbnailPixels()
    {
        byte[] data;
        using (var stream = new FileStream(Screen, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            data = new byte[stream.Length];
            stream.ReadExactly(data);
        }

        // XWD: 25 big-endian words, the colour map (12 bytes an entry), then 32-bit BGRX rows.
        int Word(int i) => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(4 * i));
        var (offset, width, height, stride) = (Word(0) + Word(19) * 12, Word(4), Word(5), Word(12));
        var count = 0;
        for (var y = 0; y < height; y += 8)
        for (var x = 0; x < width; x += 8)
        {
            var at = offset + y * stride + x * 4;
            if (data[at + 2] > 150 && data[at] > 120 && data[at + 1] < 100) count++;
        }

        return count;
    }

    /// <summary>A line of <c>/proc/pid/status</c> in MB, e.g. <c>VmRSS</c> (the working set).</summary>
    public double MemoryMb(string field)
    {
        var line = File.ReadLines($"/proc/{_app!.Id}/status").Single(l => l.StartsWith(field + ":", StringComparison.Ordinal));
        return long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^2], System.Globalization.CultureInfo.InvariantCulture) / 1024.0;
    }

    /// <summary>The libraries and files mapped into the app that take the most of its working set.</summary>
    public IEnumerable<string> LargestMappings(int count)
    {
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        var name = "";
        foreach (var line in File.ReadLines($"/proc/{_app!.Id}/smaps"))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts[0].Contains('-', StringComparison.Ordinal)) name = parts.Length > 5 ? Path.GetFileName(parts[5]) : "(anonymous)";
            else if (parts[0] == "Rss:") sizes[name] = sizes.GetValueOrDefault(name) + long.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
        }

        return sizes.OrderByDescending(p => p.Value).Take(count).Select(p => $"{p.Value / 1024.0,6:F1} MB {p.Key}");
    }

    public void Dispose()
    {
        foreach (var process in new[] { _app, _server })
        {
            if (process is null) continue;
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.WaitForExit();
            process.Dispose();
        }

        Directory.Delete(_folder, recursive: true);
    }
}
