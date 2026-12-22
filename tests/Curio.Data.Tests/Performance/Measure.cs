using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Curio.Data.Tests.Performance;

/// <summary>Timing helpers of the M1 benchmarks.</summary>
public static class Measure
{
    /// <summary>Median and worst of the runs, in milliseconds.</summary>
    public static (double Median, double Worst) Summary(IReadOnlyList<double> ms)
    {
        var sorted = ms.Order().ToArray();
        return (sorted[sorted.Length / 2], sorted[^1]);
    }

    public static string Format(double ms) => ms.ToString(ms < 10 ? "F2" : "F1", CultureInfo.InvariantCulture);

    /// <summary>
    /// Asks the kernel to drop the cached pages of these files (Linux; elsewhere nothing), so that the next read of them
    /// comes from the disk. Only clean pages of closed or idle files are dropped. A virtual machine's host may still cache.
    /// </summary>
    public static void DropFromCache(params string[] paths)
    {
        if (!OperatingSystem.IsLinux()) return;
        foreach (var path in paths)
        {
            if (!File.Exists(path)) continue;
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            RandomAccess.FlushToDisk(handle);
            var error = posix_fadvise((int)handle.DangerousGetHandle(), 0, 0, 4 /* POSIX_FADV_DONTNEED */);
            Debug.Assert(error == 0);
        }
    }

    [DllImport("libc")]
    private static extern int posix_fadvise(int fd, long offset, long length, int advice);

    /// <summary>The commit the benchmark ran at, or "unknown".</summary>
    public static string Commit()
    {
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git", "rev-parse --short HEAD")
                { RedirectStandardOutput = true, WorkingDirectory = AppContext.BaseDirectory })!;
            return git.StandardOutput.ReadToEnd().Trim() is { Length: > 0 } commit ? commit : "unknown";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "unknown";
        }
    }
}
