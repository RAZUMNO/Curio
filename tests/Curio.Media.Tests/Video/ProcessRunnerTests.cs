using System.Diagnostics;
using System.Text;
using Curio.Media.Video;

namespace Curio.Media.Tests.Video;

// Each test runs on Linux and on Windows: /bin/sh there, cmd or PowerShell here (Windows CI runs them).
public class ProcessRunnerTests
{
    // Only ends a run that hangs. PowerShell once gave no answer within a minute on GitHub's Windows machine, beside three
    // other test programs.
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(5);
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
        // A shell would split the first argument and expand $HOME (and %PATH% in cmd); a list passes them through untouched.
        string[] passed = ["two words", "$HOME", "%PATH%"];
        ProcessResult result;
        if (OperatingSystem.IsWindows())
        {
            // -File hands the remaining arguments to the script as literal strings.
            var script = Path.Combine(Path.GetTempPath(), $"ts-echo-{Guid.NewGuid():N}.ps1");
            await File.WriteAllTextAsync(script, "foreach ($a in $args) { [Console]::Out.Write($a + '|') }",
                TestContext.Current.CancellationToken);
            try
            {
                result = await _runner.RunAsync("powershell",
                    ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, .. passed],
                    Long, 1 << 20, TestContext.Current.CancellationToken);
            }
            finally
            {
                File.Delete(script);
            }
        }
        else
        {
            result = await _runner.RunAsync("/bin/sh", ["-c", "printf '%s|' \"$@\"", "sh", .. passed],
                Long, 1 << 20, TestContext.Current.CancellationToken);
        }

        Assert.False(result.TimedOut);
        Assert.True(result.ExitCode == 0, $"exit code {result.ExitCode}: {result.StderrTail}");
        Assert.Equal("two words|$HOME|%PATH%|", Encoding.UTF8.GetString(result.Stdout));
    }

    [Fact]
    public async Task Kills_on_timeout()
    {
        using var child = new ChildOfParent();
        var (exe, args) = child.Parent(linuxTail: $"sleep {child.LinuxMarker}; wait", windowsTail: "Start-Sleep 30");
        // PowerShell takes a while to start its child; the 500 ms timeout of the Linux run would kill it first.
        var timeout = OperatingSystem.IsWindows() ? TimeSpan.FromSeconds(10) : TimeSpan.FromMilliseconds(500);
        var clock = Stopwatch.StartNew();

        var result = await _runner.RunAsync(exe, args, timeout, 1 << 20, TestContext.Current.CancellationToken);

        Assert.True(result.TimedOut);
        Assert.NotEqual(0, result.ExitCode);
        Assert.True(clock.Elapsed < timeout + TimeSpan.FromSeconds(5), $"returned after {clock.Elapsed}");
        Assert.True(child.WasStarted(), "the parent started its child before the timeout");
        await child.AssertGoneAsync();
    }

    [Fact]
    public async Task Cancellation_throws_and_kills()
    {
        using var child = new ChildOfParent();
        var (exe, args) = child.Parent(linuxTail: $"sleep {child.LinuxMarker}; wait", windowsTail: "Start-Sleep 30");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var run = _runner.RunAsync(exe, args, Long, 1 << 20, cts.Token);
        await child.WaitStartedAsync();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await child.AssertGoneAsync();
    }

    [Fact]
    public async Task A_failing_output_reader_kills_the_tree_and_throws_at_once()
    {
        using var child = new ChildOfParent();
        var (exe, args) = child.Parent(linuxTail: $"sleep {child.LinuxMarker}; wait", windowsTail: "Start-Sleep 30");
        var runner = new ProcessRunner(wrapStdout: stdout => new FailingStream(stdout));
        var clock = Stopwatch.StartNew();

        await Assert.ThrowsAsync<IOException>(() => runner.RunAsync(exe, args, Long, 1 << 20, TestContext.Current.CancellationToken));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"returned after {clock.Elapsed}");
        await child.AssertGoneAsync();
    }

    [Fact]
    public async Task Any_exception_after_the_start_kills_the_tree()
    {
        using var child = new ChildOfParent();
        var (exe, args) = child.Parent(linuxTail: $"sleep {child.LinuxMarker}; wait", windowsTail: "Start-Sleep 30");
        // Fails while setting up the readers, after the process has started: the run must not leave it behind.
        var runner = new ProcessRunner(wrapStdout: _ =>
        {
            child.WaitStartedAsync().GetAwaiter().GetResult();
            throw new InvalidOperationException("setup failed (test)");
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(exe, args, Long, 1 << 20, TestContext.Current.CancellationToken));

        await child.AssertGoneAsync();
    }

    [Fact]
    public async Task Returns_soon_after_exit_when_a_leftover_child_holds_the_output_open()
    {
        using var child = new ChildOfParent();
        // The child inherits stdout and outlives the parent, so the pipe stays open after the parent exits.
        var (exe, args) = child.Parent(linuxTail: "printf hi", windowsTail: "[Console]::Out.Write('hi')");
        var clock = Stopwatch.StartNew();

        var result = await _runner.RunAsync(exe, args, Long, 1 << 20, TestContext.Current.CancellationToken);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"returned after {clock.Elapsed}");
        Assert.False(result.TimedOut);
        Assert.Contains("hi", Encoding.UTF8.GetString(result.Stdout));
        // Whether a Windows child inherits the console pipe depends on how PowerShell starts it; on Linux it always does,
        // and output that may still grow is never reported as a clean exit.
        if (!OperatingSystem.IsWindows())
            Assert.Equal(-1, result.ExitCode);
    }

    [Fact]
    public async Task Rejects_a_stdout_cap_larger_than_an_array_can_hold()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _runner.RunAsync("dotnet", ["--version"], Long, Array.MaxLength + 1L, TestContext.Current.CancellationToken));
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
        // cmd's echo ends the line with CRLF: "01234567\r\n" is ten bytes, like the Linux "0123456789".
        var (exe, args, expected) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/d", "/c", "echo", "01234567" }, "01234567\r\n")
            : ("/bin/sh", new[] { "-c", "printf 0123456789" }, "0123456789");

        var result = await _runner.RunAsync(exe, args, Long, 10, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, Encoding.ASCII.GetString(result.Stdout));
    }

    [Fact]
    public async Task Output_past_the_cap_is_never_reported_as_a_clean_exit()
    {
        var (exe, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/d", "/c", "echo", "0123456789X" })
            : ("/bin/sh", new[] { "-c", "printf 0123456789X" });
        // The process writes past the cap and exits at once, usually before the kill lands: the result must still say
        // the output is incomplete.
        for (var i = 0; i < 20; i++)
        {
            var result = await _runner.RunAsync(exe, args, Long, 10, TestContext.Current.CancellationToken);

            Assert.Equal(-1, result.ExitCode);
            Assert.Equal("0123456789", Encoding.ASCII.GetString(result.Stdout));
            Assert.False(result.TimedOut);
        }
    }

    [Fact]
    public async Task Nonzero_exit_is_returned()
    {
        var result = await _runner.RunAsync("dotnet", ["nosuchcommand"], Long, 1 << 20, TestContext.Current.CancellationToken);

        Assert.NotEqual(0, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.NotEmpty(result.StderrTail + Encoding.UTF8.GetString(result.Stdout));
    }

    [Fact]
    public async Task Keeps_only_the_last_4_KB_of_stderr()
    {
        // 10,000 'a's then a known tail: only the end survives.
        var (exe, args) = OperatingSystem.IsWindows()
            ? ("powershell", new[] { "-NoProfile", "-NonInteractive", "-Command",
                "[Console]::Error.Write('a' * 10000); [Console]::Error.Write('END')" })
            : ("/bin/sh", new[] { "-c", "head -c 10000 /dev/zero | tr '\\0' a >&2; printf END >&2" });

        var result = await _runner.RunAsync(exe, args, Long, 1 << 20, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(ProcessRunner.StderrTailBytes, result.StderrTail.Length);
        Assert.EndsWith("aaaEND", result.StderrTail);
    }

    /// <summary>
    /// A parent process that starts a long-lived child, writes the child's PID to a file, then runs a tail command. On
    /// Linux the child is a <c>sleep</c> with a duration unique to the test and is looked up in /proc by that marker
    /// (immune to PID reuse); on Windows by its PID. Disposing kills any child a failed test left behind.
    /// </summary>
    private sealed class ChildOfParent : IDisposable
    {
        private readonly string _pidFile = Path.Combine(Path.GetTempPath(), $"ts-runner-{Guid.NewGuid():N}.pid");

        public string LinuxMarker { get; } = $"30.{Random.Shared.Next(100_000, 999_999)}";

        public (string Exe, string[] Args) Parent(string linuxTail, string windowsTail) => OperatingSystem.IsWindows()
            ? ("powershell", ["-NoProfile", "-NonInteractive", "-Command",
                "$c = Start-Process -FilePath ping.exe -ArgumentList '-n','60','127.0.0.1' -NoNewWindow -PassThru; " +
                $"Set-Content -LiteralPath '{_pidFile.Replace("'", "''", StringComparison.Ordinal)}' -Value $c.Id; " +
                windowsTail])
            : ("/bin/sh", ["-c", $"sleep {LinuxMarker} & echo $! > '{_pidFile}'; {linuxTail}"]);

        public bool WasStarted() => ReadPid() is not null;

        public async Task WaitStartedAsync()
        {
            for (var i = 0; i < 300 && !WasStarted(); i++)
                await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.True(WasStarted(), "the parent started its child");
        }

        public async Task AssertGoneAsync()
        {
            // A kill is delivered at once, but give the system a moment to tear the processes down.
            for (var i = 0; i < 40 && AnyAlive(); i++)
                await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.False(AnyAlive(), "the child outlived the run");
        }

        public void Dispose()
        {
            var pids = OperatingSystem.IsWindows() ? new List<int>() : LinuxPids();
            if (OperatingSystem.IsWindows() && ReadPid() is { } windowsPid)
                pids.Add(windowsPid);
            foreach (var pid in pids)
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    process.Kill();
                }
                catch (ArgumentException)
                {
                    // Already gone.
                }
                catch (InvalidOperationException)
                {
                    // Exited meanwhile.
                }
            }
            File.Delete(_pidFile);
        }

        private bool AnyAlive()
        {
            if (!OperatingSystem.IsWindows())
                return LinuxPids().Count > 0;
            if (ReadPid() is not { } pid)
                return false;
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        private int? ReadPid()
        {
            try
            {
                return int.TryParse(File.ReadAllText(_pidFile).Trim(), out var pid) ? pid : null;
            }
            catch (IOException)
            {
                return null; // Not written yet (or being written).
            }
        }

        private List<int> LinuxPids()
        {
            var pids = new List<int>();
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(dir), out var pid))
                    continue;
                string cmdline;
                try { cmdline = File.ReadAllText(Path.Combine(dir, "cmdline")); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                // A zombie has an empty cmdline; only live sleeps carry the marker.
                if (cmdline == $"sleep\0{LinuxMarker}\0")
                    pids.Add(pid);
            }
            return pids;
        }
    }

    /// <summary>Stands for a broken output pipe: every read fails.</summary>
    private sealed class FailingStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("broken pipe (test)");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("broken pipe (test)"));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
