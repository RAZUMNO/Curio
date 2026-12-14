using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace TagSystem.Media.Video;

/// <summary>
/// The outcome of one child process. <see cref="ExitCode"/> is -1 when the output may be incomplete: the runner killed
/// the process (timeout or an over-long stdout; <see cref="Stdout"/> then holds at most the cap), or the process exited
/// while a descendant it left behind still held its output open. <see cref="StderrTail"/> is the last 4 KB of stderr.
/// </summary>
public sealed record ProcessResult(int ExitCode, byte[] Stdout, string StderrTail, bool TimedOut);

public interface IProcessRunner
{
    /// <summary>
    /// Runs <paramref name="exe"/> (a full path) with <paramref name="args"/> as an argument list, never through a shell,
    /// with stdin closed. Returns for any exit code. Kills the whole process tree when <paramref name="timeout"/> passes
    /// (<see cref="ProcessResult.TimedOut"/>), when stdout grows past <paramref name="maxStdoutBytes"/> (at most
    /// <see cref="Array.MaxLength"/>), when <paramref name="ct"/> is cancelled (then throws
    /// <see cref="OperationCanceledException"/>) and when reading its output fails (then rethrows that failure).
    /// </summary>
    Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, long maxStdoutBytes, CancellationToken ct);
}

public sealed class ProcessRunner : IProcessRunner
{
    internal const int StderrTailBytes = 4096;

    /// <summary>
    /// How long to wait for the pipes to close once the process has exited or been killed. A descendant that outlived
    /// it (or escaped the kill) can hold them open; past this the run returns what was read.
    /// </summary>
    private static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(5);

    private readonly Func<Stream, Stream>? _wrapStdout;

    public ProcessRunner()
    {
    }

    /// <summary>Tests only: wraps the child's stdout pipe, to stand in for a pipe that fails.</summary>
    internal ProcessRunner(Func<Stream, Stream> wrapStdout) => _wrapStdout = wrapStdout;

    public async Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, long maxStdoutBytes,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxStdoutBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxStdoutBytes, Array.MaxLength);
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
        try
        {
            return await WaitAsync(process, timeout, maxStdoutBytes, ct).ConfigureAwait(false);
        }
        finally
        {
            // However the wait ended, an exception included, no process of this run is left running.
            if (!HasExited(process))
                KillTree(process);
        }
    }

    private async Task<ProcessResult> WaitAsync(Process process, TimeSpan timeout, long maxStdoutBytes, CancellationToken ct)
    {
        process.StandardInput.Close();

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(timeout);
        var stdout = new CappedBuffer(maxStdoutBytes);
        var stderr = new TailBuffer(StderrTailBytes);
        var stdoutPipe = process.StandardOutput.BaseStream;
        // A reader that overflows or fails stops the wait at once; a failure is rethrown below.
        var readOut = PumpAsync(_wrapStdout?.Invoke(stdoutPipe) ?? stdoutPipe, stdout.Write, () => CancelQuietly(stop));
        var readErr = PumpAsync(process.StandardError.BaseStream, stderr.Write, () => CancelQuietly(stop));
        var pumps = Task.WhenAll(readOut, readErr);

        try
        {
            await process.WaitForExitAsync(stop.Token).ConfigureAwait(false);
            if (!await DrainedAsync(pumps, stop.Token).ConfigureAwait(false))
            {
                // The process exited but a descendant it left behind still holds a pipe, so the output could still
                // grow. Windows can still find that descendant through its parent; on Unix it can no longer be found.
                KillTree(process);
                return new ProcessResult(-1, stdout.ToArray(), stderr.ToText(), TimedOut: false);
            }
            // A process that wrote past the cap and exited before the kill landed still has incomplete output.
            var exitCode = stdout.Overflowed ? -1 : process.ExitCode;
            return new ProcessResult(exitCode, stdout.ToArray(), stderr.ToText(), TimedOut: false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            KillTree(process);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await DrainedAsync(pumps, CancellationToken.None).ConfigureAwait(false);
            if (readOut.IsFaulted)
                await readOut.ConfigureAwait(false);
            if (readErr.IsFaulted)
                await readErr.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new ProcessResult(-1, stdout.ToArray(), stderr.ToText(), TimedOut: !stdout.Overflowed);
        }
    }

    /// <summary>False when the pipes are still open after <see cref="DrainGrace"/>; rethrows a reader's failure.</summary>
    private static async Task<bool> DrainedAsync(Task pumps, CancellationToken ct)
    {
        try
        {
            await pumps.WaitAsync(DrainGrace, ct).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return false; // Unknown: the kill below is harmless either way.
        }
        catch (Win32Exception)
        {
            return false;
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
            // Exiting at the same moment, or not ours to kill; WaitForExit still settles it.
        }
        catch (AggregateException)
        {
            // Windows: part of the tree could not be killed (exited meanwhile, or not ours); the rest was.
        }
    }

    /// <summary>Copies <paramref name="source"/> into <paramref name="sink"/>; calls <paramref name="stop"/> when the
    /// sink refuses more (over its cap) or the read fails.</summary>
    private static async Task PumpAsync(Stream source, Func<ReadOnlyMemory<byte>, bool> sink, Action stop)
    {
        var buffer = new byte[16 * 1024];
        var stopped = false;
        try
        {
            int read;
            while ((read = await source.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false)) > 0)
            {
                if (!sink(buffer.AsMemory(0, read)) && !stopped)
                {
                    stopped = true;
                    stop();
                }
            }
        }
        catch
        {
            stop();
            throw;
        }
    }

    // Both buffers are locked: a reader still held open by a leftover descendant can write while the result is built.

    /// <summary>Keeps up to a cap; past it, keeps nothing more and reports the overflow.</summary>
    private sealed class CappedBuffer(long cap)
    {
        private readonly Lock _lock = new();
        private readonly MemoryStream _data = new();
        private bool _overflowed;

        public bool Overflowed
        {
            get
            {
                lock (_lock)
                    return _overflowed;
            }
        }

        public bool Write(ReadOnlyMemory<byte> chunk)
        {
            lock (_lock)
            {
                if (_overflowed)
                    return false;
                var room = cap - _data.Length;
                if (chunk.Length > room)
                {
                    _data.Write(chunk.Span[..(int)room]);
                    _overflowed = true;
                    return false;
                }
                _data.Write(chunk.Span);
                return true;
            }
        }

        public byte[] ToArray()
        {
            lock (_lock)
                return _data.ToArray();
        }
    }

    /// <summary>Keeps the last <c>size</c> bytes written.</summary>
    private sealed class TailBuffer(int size)
    {
        private readonly Lock _lock = new();
        private readonly byte[] _ring = new byte[size];
        private long _written;

        public bool Write(ReadOnlyMemory<byte> chunk)
        {
            lock (_lock)
                return WriteLocked(chunk);
        }

        public string ToText()
        {
            lock (_lock)
                return ToTextLocked();
        }

        private bool WriteLocked(ReadOnlyMemory<byte> chunk)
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

        private string ToTextLocked()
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
