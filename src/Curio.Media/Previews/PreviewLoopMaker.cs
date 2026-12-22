using System.Diagnostics;
using System.Globalization;
using NetVips;
using Curio.Core.Import;
using Curio.Core.Library;
using Curio.Core.Thumbs;
using Curio.Media.Imaging;
using Curio.Media.Video;

namespace Curio.Media.Previews;

/// <summary>
/// Makes the grid preview loops (spec §7.3): animated WebP that repeats for ever, fit within 256 x 256 (never upscaled),
/// 10 frames a second, sRGB, no metadata.
/// <list type="bullet">
/// <item>GIF and animated WebP (libvips): only the frames that start within the first <see cref="MaxMs"/> ms, at most
/// <see cref="MaxSourceFrames"/>, within the animation work cap and the gate budget, then re-timed by timestamp (frames
/// dropped or repeated).</item>
/// <item>APNG (libvips reads only its default image): ffmpeg writes raw RGBA of the first 10 s.</item>
/// <item>Video: ffmpeg writes raw RGBA of up to four one-second moments (<see cref="Moments"/>).</item>
/// </list>
/// ffmpeg and ffprobe run under the rules of <see cref="VideoProbe"/> (full paths of hash-checked tools, argument list,
/// <c>file:</c> input, capped stdout, tree killed on timeout); ffmpeg is told the exact output size, so its frames cannot
/// be misread whatever the file claims. One loop at a time is made; its memory is taken from the
/// <see cref="DecodeMemoryGate"/> before anything is read, and libvips runs inside the decode marker. Null whenever the
/// file makes no loop; only cancellation throws.
/// </summary>
public sealed class PreviewLoopMaker(DecodeMemoryGate gate, IDecodeMarker marker, FfmpegTools? tools, IProcessRunner runner,
    Func<long>? pixelLimit = null, Func<long>? animationWorkCap = null) : IPreviewLoopMaker
{
    /// <summary>Frames of the loop are fit within this square.</summary>
    public const int Side = ThumbSpec.SmallSide;

    /// <summary>One loop frame's time: 10 frames a second.</summary>
    public const int FrameMs = 100;

    /// <summary>How much of an animation a loop shows.</summary>
    public const int MaxMs = 10_000;

    /// <summary>Most frames of a loop.</summary>
    public const int MaxFrames = MaxMs / FrameMs;

    /// <summary>Most frames read from an animation: 10 s at 60 frames a second.</summary>
    public const int MaxSourceFrames = 600;

    /// <summary>
    /// The most one loop's ffmpeg runs take together: it does not bind at 20 s a run; a video over 3840 x 2160 (60 s a run)
    /// gets what is left of it.
    /// </summary>
    internal static readonly TimeSpan LoopBudget = TimeSpan.FromSeconds(120);

    private const int WebpQuality = 70;
    private const int FramesPerMoment = 1000 / FrameMs;
    private const long StdoutCap = 64L << 20;

    private static readonly LibrarySettings Defaults = new();

    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly Func<long> _pixelLimit = pixelLimit ?? (() => Defaults.PixelLimit);
    private readonly Func<long> _workCap = animationWorkCap ?? (() => Defaults.AnimationWorkCap);

    /// <summary>The clock of <see cref="LoopBudget"/>; tests move their own.</summary>
    internal TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Test seam: gets the picture about to be encoded, inside the marker.</summary>
    internal Action<Image>? BeforeEncode { get; init; }

    /// <summary>Test seam: gets the animation about to be read, inside the marker.</summary>
    internal Action<Image>? BeforeRead { get; init; }

    public async Task<EncodedThumb?> MakeAsync(string path, FileType type, int? frameCount, long? durationMs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(type);
        ct.ThrowIfCancellationRequested();
        await _oneAtATime.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return type switch
            {
                { Kind: MediaKind.Video } => await VideoAsync(path, durationMs, ct).ConfigureAwait(false),
                { Kind: MediaKind.Image, Ext: "gif" or "webp" } => await AnimationAsync(path, type.Ext, ct).ConfigureAwait(false),
                { Kind: MediaKind.Image, Ext: "png" } => await ApngAsync(path, ct).ConfigureAwait(false),
                _ => null,
            };
        }
        // Win32Exception: ffmpeg was removed or blocked since it was checked.
        catch (Exception e) when (e is VipsException or InvalidDataException or IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception)
        {
            ct.ThrowIfCancellationRequested();   // a killed libvips read reports itself as a VipsException
            Trace.TraceWarning($"Preview loop: '{path}' makes none: {e.Message}");
            return null;
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    public bool LacksDecoder(string path, FileType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (tools is { Status: FfmpegStatus.Ready })
        {
            return false;
        }

        return type.Kind == MediaKind.Video || (type is { Kind: MediaKind.Image, Ext: "png" } && ImageProbe.MayBeApng(path));
    }

    // ---- GIF and animated WebP

    private async Task<EncodedThumb?> AnimationAsync(string path, string ext, CancellationToken ct)
    {
        ImageHeader header;
        using (marker.Enter(path))
        {
            header = ImageProbe.Read(path);
        }

        if (!header.IsAnimated || !VipsSetup.LoaderMatches(ext, header.Loader))
        {
            return null;
        }

        var (read, peak) = ImageReads.ImageReadPlan.Plan(header, _pixelLimit(), gate.BudgetBytes);
        if (!read)
        {
            return null;
        }

        // Besides the reads: the shrunk frames, the loop's frames and the encoder's copy of them. The work cap also keeps
        // the shrunk frames within what the budget has left.
        var spare = (gate.BudgetBytes - peak) / (4L * Side * Side) - 2 * MaxFrames;
        var framePixels = (long)header.Width * header.Height;
        var (frames, ticks) = Timing(header.DelaysMs, framePixels, Math.Min(_workCap(), Math.Max(1, spare) * framePixels));
        var weight = SaturatingAdd(peak, 4L * Side * Side * (frames + 2 * ticks.Length));
        if (weight > gate.BudgetBytes)
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();
        using var lease = await gate.EnterAsync(weight, ct).ConfigureAwait(false);
        using var _ = marker.Enter(path);
        // noRotate: libvips would turn the whole stack of frames; each frame is turned on its own below.
        using var lazy = Image.Thumbnail($"{path}[n={frames}]", Side, height: Side, size: Enums.Size.Down, noRotate: true,
            failOn: Enums.FailOn.Error);
        lazy.SetProgress(true);
        using var kill = ct.Register(() => lazy.SetKill(true));
        BeforeRead?.Invoke(lazy);
        using var stack = lazy.CopyMemory();
        ct.ThrowIfCancellationRequested();
        var frameHeight = stack.Contains("page-height") ? (int)stack.Get("page-height") : stack.Height;
        if (frameHeight <= 0 || stack.Height != (long)frameHeight * frames)
        {
            return null;
        }

        var pages = new Image[frames];   // only the frames the loop shows are filled
        try
        {
            foreach (var i in ticks.Distinct())
            {
                using var page = stack.ExtractArea(0, i * frameHeight, stack.Width, frameHeight);
                if (header.Orientation == 1)
                {
                    pages[i] = page.CopyMemory();
                    continue;
                }

                using var tagged = page.Mutate(m => m.Set(GValue.GIntType, "orientation", header.Orientation));
                using var turned = tagged.Autorot();
                pages[i] = turned.CopyMemory();
            }

            return Encode([.. ticks.Select(i => pages[i])], ct);
        }
        finally
        {
            foreach (var page in pages)
            {
                page?.Dispose();
            }
        }
    }

    /// <summary>
    /// How many source frames to read (those that start within <see cref="MaxMs"/>, at most <see cref="MaxSourceFrames"/> and
    /// within <paramref name="workCap"/> decoded pixels, at least one) and, for each tick of the loop, which of them is on
    /// screen then. Delays count as browsers show them (<see cref="AnimationTiming.EffectiveDelayMs"/>).
    /// </summary>
    internal static (int Frames, int[] Ticks) Timing(int[] delaysMs, long framePixels, long workCap)
    {
        var most = (int)Math.Clamp(workCap / Math.Max(1, framePixels), 1, MaxSourceFrames);
        var ends = new List<long>(most);
        long end = 0;
        foreach (var delay in delaysMs)
        {
            if (ends.Count == most || end >= MaxMs)
            {
                break;
            }

            end += AnimationTiming.EffectiveDelayMs(delay);
            ends.Add(end);
        }

        var ticks = new int[Math.Max(1, (int)((Math.Min(end, MaxMs) + FrameMs - 1) / FrameMs))];
        for (int i = 0, frame = 0; i < ticks.Length; i++)
        {
            while (frame < ends.Count - 1 && ends[frame] <= (long)i * FrameMs)
            {
                frame++;
            }

            ticks[i] = frame;
        }

        return (Math.Max(1, ends.Count), ticks);
    }

    // ---- ffmpeg

    private async Task<EncodedThumb?> ApngAsync(string path, CancellationToken ct)
    {
        if (tools is not { Status: FfmpegStatus.Ready } || !ImageProbe.MayBeApng(path))
        {
            return null;
        }

        ImageHeader header;
        using (marker.Enter(path))
        {
            header = ImageProbe.Read(path);
        }

        if (!VipsSetup.LoaderMatches("png", header.Loader) || (long)header.Width * header.Height > _pixelLimit())
        {
            return null;
        }

        var (width, height) = Fit(header.Width, header.Height);
        // One frame is a still, not a loop.
        // -default_fps: frames whose delay is zero (or too short to keep) play at 10 a second, as browsers show them.
        return await FfmpegLoopAsync(path, width, height, (header.Width, header.Height, header.BitDepth > 8 ? 8 : 4),
                ["-t", "10", "-f", "apng", "-default_fps", "10"],
                // The output too: one frame shown for hours would otherwise be written out past the timeout.
                ["-t", "10"], [null], MaxFrames, minFrames: 2, ct)
            .ConfigureAwait(false);
    }

    private async Task<EncodedThumb?> VideoAsync(string path, long? durationMs, CancellationToken ct)
    {
        if (tools is not { Status: FfmpegStatus.Ready } ready
            || await new VideoProbe(ready, runner).ProbeAsync(path, ct).ConfigureAwait(false) is not { Width: > 0, Height: > 0 } info
            || (long)info.Width.Value * info.Height.Value > _pixelLimit())
        {
            return null;
        }

        var (width, height) = Fit(info.Width.Value, info.Height.Value);
        var moments = Moments(durationMs ?? info.DurationMs);
        return await FfmpegLoopAsync(path, width, height, (info.Width.Value, info.Height.Value, 4), ["-t", "1"], [], [.. moments.Select(m => (long?)m)], FramesPerMoment, minFrames: 1, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The starts of a video's one-second moments: at 20, 40, 60 and 80% of its duration; at 20 and 60% under 10 s; the
    /// start alone under 2 s or with no known duration.
    /// </summary>
    internal static long[] Moments(long? durationMs) => durationMs switch
    {
        >= 10_000 and { } d => [d / 5, d / 5 * 2, d / 5 * 3, d / 5 * 4],
        >= 2_000 and { } d => [d / 5, d / 5 * 3],
        _ => [0],
    };

    /// <summary><paramref name="width"/> x <paramref name="height"/> fit within the loop's square, never upscaled.</summary>
    internal static (int Width, int Height) Fit(int width, int height)
    {
        var longest = Math.Max(width, height);
        if (longest <= Side)
        {
            return (width, height);
        }

        var scale = (double)Side / longest;
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>
    /// One ffmpeg run per start in <paramref name="starts"/> (null: no seek), each at most <paramref name="framesPerRun"/>
    /// frames, joined into one loop. A run that fails or writes no whole frames is left out; one that times out ends the runs,
    /// and the loop is made of what came before it.
    /// When every seek gave nothing (a duration that lies), the start of the file is read instead.
    /// </summary>
    private async Task<EncodedThumb?> FfmpegLoopAsync(string path, int width, int height,
        (int Width, int Height, int BytesPerPixel) source, string[] inputOptions, string[] outputOptions, IReadOnlyList<long?> starts,
        int framesPerRun, int minFrames, CancellationToken ct)
    {
        if (VideoProbe.FileInput(tools!, path, nameof(PreviewLoopMaker)) is not { } input)
        {
            return null;
        }

        var frameBytes = (long)width * height * 4;
        var runBytes = frameBytes * framesPerRun;
        // The frames arrive in this process: stdout's buffer (doubling, then copied out), the joined frames and the encoder's.
        // ffmpeg's own pictures count too, though they are in its process (FfmpegMemory bounds them).
        var frameCopies = 5 * runBytes * starts.Count;
        var weight = SaturatingAdd(frameCopies, FfmpegMemory.CanvasBytes(source.Width, source.Height, source.BytesPerPixel));
        if (weight > gate.BudgetBytes || runBytes >= StdoutCap)
        {
            return null;
        }

        // A file may change size midway: ffmpeg takes no picture the budget has no canvases for.
        var maxPixels = Math.Min(_pixelLimit(), (gate.BudgetBytes - frameCopies) / (FfmpegMemory.Canvases * (long)source.BytesPerPixel));
        using var lease = await gate.EnterAsync(weight, ct).ConfigureAwait(false);
        var frames = new MemoryStream();
        var perRun = VideoProbe.TimeoutFor((long)source.Width * source.Height);
        var started = Time.GetTimestamp();
        async Task<bool> RunAsync(long? at)
        {
            var left = LoopBudget - Time.GetElapsedTime(started);
            if (left <= TimeSpan.Zero)
            {
                Trace.TraceWarning($"Preview loop: '{path}' used up its time.");
                return false;
            }

            var args = new List<string> { "-v", "error", "-nostdin", "-hide_banner", "-protocol_whitelist", "file,pipe" };
            if (at is { } ms)
            {
                args.AddRange(["-ss", (ms / 1000.0).ToString("0.###", CultureInfo.InvariantCulture)]);
            }

            args.AddRange(inputOptions);
            args.AddRange(FfmpegMemory.InputLimits(maxPixels));
            args.AddRange(["-i", input, "-map", "0:V:0", "-an",
                "-vf", string.Create(CultureInfo.InvariantCulture, $"fps={FramesPerMoment},scale={width}:{height}")]);
            args.AddRange(outputOptions);
            args.AddRange(["-frames:v", framesPerRun.ToString(CultureInfo.InvariantCulture), "-f", "rawvideo", "-pix_fmt", "rgba", "-"]);
            var result = await runner.RunAsync(tools!.FfmpegPath, args, left < perRun ? left : perRun, runBytes + 1, ct).ConfigureAwait(false);
            if (result.TimedOut)
            {
                Trace.TraceWarning($"Preview loop: ffmpeg timed out on '{path}'.");
                return false;
            }

            if (result.ExitCode != 0 || result.Stdout.Length % frameBytes != 0 || result.Stdout.Length > runBytes)
            {
                Trace.TraceWarning($"Preview loop: ffmpeg gave no whole frames of '{path}' (exit {result.ExitCode}, " +
                    $"{result.Stdout.Length} bytes): {result.StderrTail}");
                return true;
            }

            frames.Write(result.Stdout);
            return true;
        }

        var timedOut = false;
        foreach (var start in starts)
        {
            if (!await RunAsync(start).ConfigureAwait(false))
            {
                timedOut = true;   // the moments before it still make a loop
                break;
            }
        }

        if (frames.Length == 0 && (timedOut || starts is [> 0, ..] && !await RunAsync(0).ConfigureAwait(false)))
        {
            return null;
        }

        var count = (int)(frames.Length / frameBytes);
        if (count < minFrames)
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();
        VipsSetup.EnsureInitialized();
        var rgba = frames.ToArray();
        using var _ = marker.Enter(path);
        using var raw = Image.NewFromMemory(rgba, width, height * count, 4, Enums.BandFormat.Uchar);
        using var bands = FfmpegImageDecoder.IsOpaque(rgba) ? raw.ExtractBand(0, n: 3) : raw.Copy();
        using var srgb = bands.Copy(interpretation: Enums.Interpretation.Srgb);
        return Save(srgb, height, count, ct);
    }

    // ---- encoding

    private EncodedThumb Encode(Image[] frames, CancellationToken ct)
    {
        var steps = new List<Image>();
        try
        {
            using var stack = Image.Arrayjoin(frames, across: 1);
            return Save(ThumbnailEncoder.ToSrgb(stack, steps), frames[0].Height, frames.Length, ct);
        }
        finally
        {
            foreach (var step in steps)
            {
                step.Dispose();
            }
        }
    }

    /// <summary>A stack of <paramref name="count"/> frames as the looping WebP. The thumb's size is one frame's.</summary>
    private EncodedThumb Save(Image stack, int frameHeight, int count, CancellationToken ct)
    {
        using var animated = stack.Mutate(m =>
        {
            m.Set(GValue.GIntType, "page-height", frameHeight);
            m.Set(GValue.ArrayIntType, "delay", Enumerable.Repeat(FrameMs, count).ToArray());
            m.Set(GValue.GIntType, "loop", 0);
        });
        // The encode is the slow part of a large loop: a cancel stops it too.
        // Saved through a copy: libvips checks for the kill as it evaluates, which it does not for a picture already in memory.
        using var lazy = animated.Copy();
        lazy.SetProgress(true);
        using var kill = ct.Register(() => lazy.SetKill(true));
        BeforeEncode?.Invoke(lazy);
        return new EncodedThumb(lazy.WebpsaveBuffer(q: WebpQuality, keep: Enums.ForeignKeep.None), animated.Width, frameHeight);
    }

    private static long SaturatingAdd(long a, long b) => a > long.MaxValue - b ? long.MaxValue : a + b;
}
