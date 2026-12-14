using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace TagSystem.Media.Video;

/// <summary>
/// The outcome of one child process. <see cref="ExitCode"/> is -1 when the runner killed it (timeout or an over-long
/// stdout); <see cref="Stdout"/> then holds at most the cap. <see cref="StderrTail"/> is the last 4 KB of stderr.
/// </summary>
public sealed record ProcessResult(int ExitCode, byte[] Stdout, string StderrTail, bool TimedOut);

public interface IProcessRunner
{
    /// <summary>
    /// Runs <paramref name="exe"/> (a full path) with <paramref name="args"/> as an argument list, never through a shell,
    /// with stdin closed. Returns for any exit code. Kills the whole process tree when <paramref name="timeout"/> passes
    /// (<see cref="ProcessResult.TimedOut"/>), when stdout grows past <paramref name="maxStdoutBytes"/>, and when
    /// <paramref name="ct"/> is cancelled (then throws <see cref="OperationCanceledException"/>).
    /// </summary>
    Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, long maxStdoutBytes, CancellationToken ct);
}

public sealed class ProcessRunner : IProcessRunner
{
    internal const int StderrTailBytes = 4096;

    /// <summary>How long to wait for the pipes to close after a kill (a process that escaped the kill could hold them).</summary>
    private static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(5);

    public async Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, long maxStdoutBytes,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxStdoutBytes);
        ct.ThrowIfCancellationRequested();

        var info = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = info };
        process.Start();
        process.StandardInput.Close();

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(timeout);
        var stdout = new CappedBuffer(maxStdoutBytes);
        var stderr = new TailBuffer(StderrTailBytes);
        var readOut = PumpAsync(process.StandardOutput.BaseStream, stdout.Write, onOverflow: () => CancelQuietly(stop));
        var readErr = PumpAsync(process.StandardError.BaseStream, stderr.Write, onOverflow: null);

        try
        {
            await process.WaitForExitAsync(stop.Token).ConfigureAwait(false);
            await Task.WhenAll(readOut, readErr).WaitAsync(stop.Token).ConfigureAwait(false);
            // A process that wrote past the cap and exited before the kill landed still has incomplete output.
            var exitCode = stdout.Overflowed ? -1 : process.ExitCode;
            return new ProcessResult(exitCode, stdout.ToArray(), stderr.ToText(), TimedOut: false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            KillTree(process);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await Task.WhenAll(readOut, readErr).WaitAsync(DrainGrace, CancellationToken.None).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // A descendant outside the tree still holds a pipe; what was read so far is returned.
            }
            ct.ThrowIfCancellationRequested();
            return new ProcessResult(-1, stdout.ToArray(), stderr.ToText(), TimedOut: !stdout.Overflowed);
        }
    }

    // A pump that outlives the call (a pipe held past the drain grace) may overflow after the source is disposed.
    private static void CancelQuietly(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The run already returned.
        }
    }

    private static void KillTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
        catch (Win32Exception)
        {
            // Exiting at the same moment, or not ours to kill; WaitForExit below still settles it.
        }
    }

    private static async Task PumpAsync(Stream source, Func<ReadOnlyMemory<byte>, bool> sink, Action? onOverflow)
    {
        var buffer = new byte[16 * 1024];
        var overflowSignalled = false;
        int read;
        while ((read = await source.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false)) > 0)
        {
            if (!sink(buffer.AsMemory(0, read)) && !overflowSignalled)
            {
                overflowSignalled = true;
                onOverflow?.Invoke();
            }
        }
    }

    /// <summary>Keeps up to a cap; past it, keeps nothing more and reports the overflow.</summary>
    private sealed class CappedBuffer(long cap)
    {
        private readonly MemoryStream _data = new();

        public bool Overflowed { get; private set; }

        public bool Write(ReadOnlyMemory<byte> chunk)
        {
            if (Overflowed)
                return false;
            var room = cap - _data.Length;
            if (chunk.Length > room)
            {
                _data.Write(chunk.Span[..(int)room]);
                Overflowed = true;
                return false;
            }
            _data.Write(chunk.Span);
            return true;
        }

        public byte[] ToArray() => _data.ToArray();
    }

    /// <summary>Keeps the last <c>size</c> bytes written.</summary>
    private sealed class TailBuffer(int size)
    {
        private readonly byte[] _ring = new byte[size];
        private long _written;

        public bool Write(ReadOnlyMemory<byte> chunk)
        {
            var span = chunk.Span;
            if (span.Length > _ring.Length)
            {
                _written += span.Length - _ring.Length;
                span = span[^_ring.Length..];
            }
            foreach (var b in span)
                _ring[_written++ % _ring.Length] = b;
            return true;
        }

        public string ToText()
        {
            if (_written <= _ring.Length)
                return Encoding.UTF8.GetString(_ring, 0, (int)_written);
            var start = (int)(_written % _ring.Length);
            var ordered = new byte[_ring.Length];
            _ring.AsSpan(start).CopyTo(ordered);
            _ring.AsSpan(0, start).CopyTo(ordered.AsSpan(_ring.Length - start));
            return Encoding.UTF8.GetString(ordered);
        }
    }
}
