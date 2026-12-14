using System.Diagnostics;
using TagSystem.Media.Video;

namespace TagSystem.Media.Tests.Video;

public class ProcessRunnerTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(60);
    private readonly ProcessRunner _runner = new();

    [Fact]
    public async Task Captures_stdout_and_exit_code()
    {
        var result = await _runner.RunAsync("dotnet", ["--version"], Long, 1 << 20, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.True(char.IsAsciiDigit((char)result.Stdout[0]), "stdout starts with the SDK version");
    }

    [Fact]
    public async Task Arguments_are_passed_as_a_list_without_a_shell()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "uses /bin/sh to echo its arguments back");
        // A shell would split the first argument and expand $HOME; a list passes both through untouched.
        var result = await _runner.RunAsync("/bin/sh", ["-c", "printf '%s|' \"$@\"", "sh", "two words", "$HOME"],
            Long, 1 << 20, TestContext.Current.CancellationToken);

        Assert.Equal("two words|$HOME|", System.Text.Encoding.UTF8.GetString(result.Stdout));
    }

    [Fact]
    public async Task Kills_on_timeout()
    {
        var marker = SleepMarker();
        var (exe, args) = SleepTree(marker);
        var clock = Stopwatch.StartNew();

        var result = await _runner.RunAsync(exe, args, TimeSpan.FromMilliseconds(500), 1 << 20, TestContext.Current.CancellationToken);

        Assert.True(result.TimedOut);
        Assert.NotEqual(0, result.ExitCode);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"returned after {clock.Elapsed}");
        await AssertNoSleepLeftAsync(marker);
    }

    [Fact]
    public async Task Stops_at_the_stdout_cap()
    {
        var result = await _runner.RunAsync("dotnet", ["--info"], Long, 16, TestContext.Current.CancellationToken);

        Assert.True(result.Stdout.Length <= 16, $"kept {result.Stdout.Length} bytes");
        Assert.NotEqual(0, result.ExitCode);
        Assert.False(result.TimedOut);
    }

    [Fact]
    public async Task Output_of_exactly_the_cap_is_kept_whole()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "uses /bin/sh");
        var result = await _runner.RunAsync("/bin/sh", ["-c", "printf 0123456789"], Long, 10, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("0123456789", System.Text.Encoding.ASCII.GetString(result.Stdout));
    }

    [Fact]
    public async Task Output_past_the_cap_is_never_reported_as_a_clean_exit()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "uses /bin/sh");
        // The process writes one byte too many and exits at once, usually before the kill lands: the result must still
        // say the output is incomplete.
        for (var i = 0; i < 20; i++)
        {
            var result = await _runner.RunAsync("/bin/sh", ["-c", "printf 0123456789X"], Long, 10, TestContext.Current.CancellationToken);

            Assert.Equal(-1, result.ExitCode);
            Assert.Equal("0123456789", System.Text.Encoding.ASCII.GetString(result.Stdout));
            Assert.False(result.TimedOut);
        }
    }

    [Fact]
    public async Task Cancellation_throws_and_kills()
    {
        var marker = SleepMarker();
        var (exe, args) = SleepTree(marker);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _runner.RunAsync(exe, args, Long, 1 << 20, cts.Token));

        await AssertNoSleepLeftAsync(marker);
    }

    [Fact]
    public async Task Nonzero_exit_is_returned()
    {
        var result = await _runner.RunAsync("dotnet", ["nosuchcommand"], Long, 1 << 20, TestContext.Current.CancellationToken);

        Assert.NotEqual(0, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.NotEmpty(result.StderrTail + System.Text.Encoding.UTF8.GetString(result.Stdout));
    }

    [Fact]
    public async Task Keeps_only_the_last_4_KB_of_stderr()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "uses /bin/sh");
        // 10,000 'a's then a known tail: only the end survives.
        var result = await _runner.RunAsync("/bin/sh", ["-c", "head -c 10000 /dev/zero | tr '\\0' a >&2; printf END >&2"],
            Long, 1 << 20, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(ProcessRunner.StderrTailBytes, result.StderrTail.Length);
        Assert.EndsWith("aaaEND", result.StderrTail);
    }

    // A sleep duration unique to this test run, so /proc can be searched for exactly its processes.
    private static string SleepMarker() => $"30.{Random.Shared.Next(100_000, 999_999)}";

    // A shell that starts a background child and a foreground child: killing only the shell would leave both.
    private static (string Exe, string[] Args) SleepTree(string marker) => OperatingSystem.IsWindows()
        ? ("powershell", ["-NoProfile", "-Command", "Start-Sleep 30"])
        : ("/bin/sh", ["-c", $"sleep {marker} & sleep {marker}; wait"]);

    private static async Task AssertNoSleepLeftAsync(string marker)
    {
        if (OperatingSystem.IsWindows())
            return;
        // SIGKILL is delivered at once, but give the kernel a moment to tear the processes down.
        for (var i = 0; i < 40 && SleepsAlive(marker) > 0; i++)
            await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(0, SleepsAlive(marker));
    }

    private static int SleepsAlive(string marker)
    {
        var count = 0;
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            string cmdline;
            try { cmdline = File.ReadAllText(Path.Combine(dir, "cmdline")); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            // A zombie has an empty cmdline; only live sleeps carry the marker.
            if (cmdline == $"sleep\0{marker}\0")
                count++;
        }
        return count;
    }
}
