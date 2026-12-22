using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Curio.Core.Import;

namespace Curio.Media.Video;

/// <summary>
/// Probes videos and grabs frames with the bundled ffprobe and ffmpeg (spec §7.2, §9.3): started by the full paths of
/// <see cref="FfmpegTools"/> (nothing runs unless they are <see cref="FfmpegStatus.Ready"/>), arguments as a list, the input
/// as <c>file:&lt;full path&gt;</c> with only the <c>file</c> and <c>pipe</c> protocols allowed, stdin closed, stdout capped,
/// and the process tree killed on timeout. A path containing <c>%</c> is refused: the image2 demuxer (kept in the build for
/// image sequences) reads it as a pattern and would open sibling files. The library only passes staged and stored paths,
/// which are named by their hash.
/// </summary>
public sealed class VideoProbe(FfmpegTools tools, IProcessRunner runner, Func<long>? pixelLimit = null) : IVideoProbe
{
    /// <summary>The tools this probe runs (<see cref="Imaging.MediaAnalyzer.Capability"/> names their build).</summary>
    internal FfmpegTools Tools => tools;

    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(20);

    /// <summary>The frame timeout above <see cref="LargeFramePixels"/>: an 8K long-GOP grab takes close to 20 s.</summary>
    public static readonly TimeSpan LargeFrameTimeout = TimeSpan.FromSeconds(60);

    /// <summary>3840 x 2160.</summary>
    private const long LargeFramePixels = 3840L * 2160;

    private const int RememberedSizes = 256;

    // Pixels of the videos probed here, by full path: a grab's timeout goes by them. The library's paths are named by
    // content, so a size does not change under its path.
    private readonly ConcurrentDictionary<string, long> _sizes = new(StringComparer.Ordinal);

    /// <summary>How long one ffmpeg run over a video of this many pixels may take.</summary>
    internal static TimeSpan TimeoutFor(long pixels) => pixels > LargeFramePixels ? LargeFrameTimeout : FrameTimeout;

    private const long ProbeMaxPixels = 1L << 27;
    private const long ProbeStdoutCap = 4L << 20;
    private const long FrameStdoutCap = 64L << 20;

    public async Task<VideoInfo?> ProbeAsync(string path, CancellationToken ct)
    {
        if (Input(path) is not { } input)
            return null;
        var result = await runner.RunAsync(tools.FfprobePath,
            ["-v", "error", "-hide_banner", "-protocol_whitelist", "file,pipe", "-of", "json", "-show_format", "-show_streams",
             // ffprobe decodes a frame to learn what the container does not say. No frame is decoded (-skip_frame), so the
             // cap is the decoder's own only: the grab's cap here refused videos too large for a frame altogether.
             "-skip_frame", "all", .. FfmpegMemory.InputLimits(ProbeMaxPixels), input],
            ProbeTimeout, ProbeStdoutCap, ct).ConfigureAwait(false);
        if (result.TimedOut || result.ExitCode != 0)
            return null;

        FfprobeOutput? output;
        try
        {
            output = JsonSerializer.Deserialize(result.Stdout, FfprobeJsonContext.Default.FfprobeOutput);
        }
        catch (JsonException)
        {
            return null;
        }

        var info = output is null ? null : Parse(output);
        if (info is { Width: { } width, Height: { } height })
        {
            if (_sizes.Count >= RememberedSizes)
                _sizes.Clear();
            _sizes[input] = (long)width * height;
        }

        return info;
    }

    public async Task<byte[]?> GrabFramePngAsync(string path, long atMs, int maxSide, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSide);
        if (Input(path) is not { } input)
            return null;
        atMs = Math.Max(0, atMs);
        var result = await GrabAsync(input, atMs, maxSide, ct).ConfigureAwait(false);
        // Seeking past the last frame (a wrong duration) emits nothing: the first frame is better than none.
        if (atMs > 0 && !result.TimedOut && result.Stdout.Length == 0)
            result = await GrabAsync(input, 0, maxSide, ct).ConfigureAwait(false);
        return Frame(result);
    }

    public async Task<byte[]?> GrabExactFramePngAsync(string path, long atMs, int maxSide, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSide);
        return Input(path) is { } input ? Frame(await GrabAsync(input, Math.Max(0, atMs), maxSide, ct).ConfigureAwait(false)) : null;
    }

    private static byte[]? Frame(ProcessResult result) => result is { TimedOut: false, ExitCode: 0, Stdout.Length: > 0 } ? result.Stdout : null;

    /// <remarks><c>0:V:0</c> (capital V) is the first video stream that is not an attached picture: cover art is skipped
    /// here as in <see cref="Parse"/>, even when it comes before the video.</remarks>
    private Task<ProcessResult> GrabAsync(string input, long atMs, int maxSide, CancellationToken ct) =>
        runner.RunAsync(tools.FfmpegPath,
            ["-v", "error", "-nostdin", "-hide_banner", "-protocol_whitelist", "file,pipe",
             "-ss", (atMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture),
             // Not every caller knows the size beforehand: ffmpeg itself takes no picture whose canvases would not fit the
             // decode budget's default, nor one over the library's pixel limit.
             .. FfmpegMemory.InputLimits(Math.Min(pixelLimit?.Invoke() ?? long.MaxValue, FfmpegMemory.MostGrabPixels)), "-i", input,
             "-map", "0:V:0", "-frames:v", "1",
             "-vf", $"scale=w='min({maxSide},iw)':h='min({maxSide},ih)':force_original_aspect_ratio=decrease",
             "-f", "image2pipe", "-c:v", "png", "-"],
            TimeoutFor(_sizes.GetValueOrDefault(input)), FrameStdoutCap, ct);

    /// <summary>The <c>file:</c> input for <paramref name="path"/>, or null (with a trace line) when nothing may run on it.</summary>
    private string? Input(string path) => FileInput(tools, path, nameof(VideoProbe));

    /// <summary>
    /// The <c>file:&lt;full path&gt;</c> input for <paramref name="path"/>, or null when nothing may run on it: the tools are
    /// not <see cref="FfmpegStatus.Ready"/>, or the path contains <c>%</c> (traced as <paramref name="caller"/>), which the
    /// image2 demuxer reads as an image-sequence pattern. Shared with <see cref="Imaging.FfmpegImageDecoder"/>.
    /// </summary>
    internal static string? FileInput(FfmpegTools tools, string path, string caller)
    {
        if (tools.Status != FfmpegStatus.Ready)
            return null;
        var full = Path.GetFullPath(path);
        if (full.Contains('%', StringComparison.Ordinal))
        {
            Trace.TraceWarning($"{caller}: '{full}' is not passed to ffmpeg: a '%' in a path reads as an image-sequence pattern.");
            return null;
        }
        return "file:" + full;
    }

    internal static VideoInfo? Parse(FfprobeOutput output)
    {
        var streams = output.Streams ?? [];
        var video = streams.FirstOrDefault(s => s.CodecType == "video" && s.Disposition?.AttachedPic != 1);
        if (video is null)
            return null;

        int? width = video.Width, height = video.Height;
        if (QuarterTurns(video) % 2 == 1)
            (width, height) = (height, width);

        var duration = Milliseconds(video.Duration) ?? Milliseconds(output.Format?.Duration);
        int? frames = int.TryParse(video.NbFrames, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
        var audio = streams.Any(s => s.CodecType == "audio");
        return new VideoInfo(duration, width, height, audio, frames, video.CodecName);
    }

    /// <summary>The display rotation in quarter turns (0–3): the display matrix's, else an old <c>rotate</c> tag's.</summary>
    private static int QuarterTurns(FfprobeStream s) => QuarterTurns(s.SideDataList, s.Tags);

    /// <summary>
    /// The display rotation in quarter turns (0–3) of a stream or stream group: its display matrix's, else an old
    /// <c>rotate</c> tag's.
    /// </summary>
    internal static int QuarterTurns(IReadOnlyList<FfprobeSideData>? sideData, IReadOnlyDictionary<string, string>? tags)
    {
        var degrees = sideData?.FirstOrDefault(d => d.SideDataType == "Display Matrix")?.Rotation;
        if (degrees is null && tags?.GetValueOrDefault("rotate") is { } tag
            && double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            degrees = parsed;
        return QuarterTurns(degrees);
    }

    /// <summary>A display rotation in degrees (counter-clockwise) as quarter turns (0–3); 0 when unknown or not finite.</summary>
    internal static int QuarterTurns(double? degrees)
    {
        if (degrees is not { } d || !double.IsFinite(d))
            return 0;
        var turns = (long)Math.Round(d / 90.0) % 4;
        return (int)((turns + 4) % 4);
    }

    /// <summary>ffprobe's seconds ("1.000000"; "N/A" when unknown) in milliseconds; null when absent or not a duration.</summary>
    private static long? Milliseconds(string? seconds)
    {
        if (!double.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) || !double.IsFinite(s) || s < 0
            || s > long.MaxValue / 1000.0)
            return null;
        return (long)Math.Round(s * 1000);
    }
}
