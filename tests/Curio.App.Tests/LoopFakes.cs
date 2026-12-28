using System.Collections.Concurrent;
using Curio.App.Services;
using Curio.App.ViewModels;
using NetVips;

namespace Curio.App.Tests;

internal static class PlaybackAnswers
{
    /// <summary>
    /// The grid plays whatever the machine says: a Windows Server, CI's too, has animation effects off, and then nothing
    /// plays.
    /// </summary>
    public static GridViewModel WithAnimations(this GridViewModel vm)
    {
        vm.SystemAnimations = () => true;
        vm.ApplyPlayMode();
        return vm;
    }
}

/// <summary>Small generated WebP animations: every frame is one grey level, so a frame is told by any of its pixels.</summary>
internal static class Loops
{
    /// <summary>Grey level of frame <paramref name="i"/>.</summary>
    public static byte Level(int i) => (byte)(20 + (i * 30));

    /// <summary>
    /// A lossless animated WebP (a still for one delay). Each frame also has a small marker square in a place of its own, so
    /// later frames cannot be drawn without the earlier ones when the encoder stores only what changed.
    /// </summary>
    public static byte[] Webp(int width, int height, params int[] delays)
    {
        var frames = new Image[delays.Length];
        for (var i = 0; i < delays.Length; i++)
        {
            using var black = Image.Black(width, height, bands: 3);
            using var grey = black.Linear([1, 1, 1], [(double)Level(0), Level(0), Level(0)]).Cast(Enums.BandFormat.Uchar);
            var size = Math.Max(2, height / 8);
            using var mark = Image.Black(size, size, bands: 3).Linear([1, 1, 1], [(double)Level(i), Level(i), Level(i)])
                .Cast(Enums.BandFormat.Uchar);
            var frame = grey.CopyMemory();
            // The top left pixel block tells the frame; the others keep what earlier frames left.
            for (var k = 0; k <= i; k++)
            {
                using var at = Image.Black(size, size, bands: 3).Linear([1, 1, 1], [(double)Level(k), Level(k), Level(k)])
                    .Cast(Enums.BandFormat.Uchar);
                var next = frame.Insert(at, (k * size) % (width - size), height - size);
                frame.Dispose();
                frame = next;
            }

            frames[i] = frame.Insert(mark, 0, 0);
            frame.Dispose();
        }

        using var stack = Image.Arrayjoin(frames, across: 1);
        using var srgb = stack.Copy(interpretation: Enums.Interpretation.Srgb);
        var bytes = delays.Length == 1
            ? srgb.WebpsaveBuffer(lossless: true)
            : Save(srgb, height, delays);
        foreach (var f in frames) f.Dispose();
        return bytes;
    }

    /// <summary>The loop with the picture data of one frame overwritten: its container still lists every frame.</summary>
    public static byte[] Damaged(byte[] webp, int frame)
    {
        var damaged = webp.ToArray();
        var seen = 0;
        // RIFF: a 12 byte header, then chunks of a name, a length and that many bytes (padded to an even count).
        for (var at = 12; at + 8 <= damaged.Length;)
        {
            var length = BitConverter.ToInt32(damaged, at + 4);
            if (System.Text.Encoding.ASCII.GetString(damaged, at, 4) == "ANMF" && seen++ == frame)
            {
                // 16 bytes of frame header, the inner chunk's 8, then the start of the lossless data.
                damaged.AsSpan(at + 8 + 16 + 8 + 5, length - 16 - 8 - 6).Fill(0xFF);
                return damaged;
            }

            at += 8 + length + (length & 1);
        }

        throw new ArgumentOutOfRangeException(nameof(frame));
    }

    private static byte[] Save(Image stack, int height, int[] delays)
    {
        using var animated = stack.Mutate(m =>
        {
            m.Set(GValue.GIntType, "page-height", height);
            m.Set(GValue.ArrayIntType, "delay", delays);
            m.Set(GValue.GIntType, "loop", 0);
        });
        return animated.WebpsaveBuffer(lossless: true);
    }
}

/// <summary>Answers loop requests from memory, records them and can hold them back.</summary>
internal sealed class FakeLoopSource : ILoopSource
{
    public ConcurrentQueue<(long Id, CancellationToken Token)> Calls { get; } = new();

    public Func<long, byte[]?> Loop { get; set; } = _ => null;

    /// <summary>The stored loops; null: the file's loop is not made yet.</summary>
    public Func<long, byte[]?> Stored { get; set; } = _ => null;

    public ConcurrentQueue<long> StoredCalls { get; } = new();

    public Task<byte[]?> GetStoredLoopAsync(long fileId, CancellationToken ct)
    {
        StoredCalls.Enqueue(fileId);
        return Task.FromResult(Stored(fileId));
    }

    /// <summary>When set, answers wait for it, and give up when their token is cancelled.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public ConcurrentQueue<long> Discarded { get; } = new();

    public Task DiscardAsync(long fileId, CancellationToken ct)
    {
        Discarded.Enqueue(fileId);
        return Task.CompletedTask;
    }

    public async Task<byte[]?> GetLoopAsync(long fileId, CancellationToken ct)
    {
        Calls.Enqueue((fileId, ct));
        if (Gate is { } gate) await gate.Task.WaitAsync(ct).ConfigureAwait(false);
        return Loop(fileId);
    }
}

/// <summary>A playback clock the test moves by hand.</summary>
internal sealed class ManualPlaybackClock : IPlaybackClock
{
    private readonly List<Timer> _timers = [];

    public DateTime UtcNow { get; private set; } = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public int Running => _timers.Count;

    public int Started { get; private set; }

    public IDisposable Every(TimeSpan period, Action tick)
    {
        var timer = new Timer(this, tick);
        _timers.Add(timer);
        Started++;
        return timer;
    }

    /// <summary>Lets one period pass and ticks.</summary>
    public void Tick(int ms = 100)
    {
        UtcNow = UtcNow.AddMilliseconds(ms);
        foreach (var t in _timers.ToArray()) t.Action();
    }

    private sealed class Timer(ManualPlaybackClock owner, Action action) : IDisposable
    {
        public Action Action { get; } = action;

        public void Dispose() => owner._timers.Remove(this);
    }
}
