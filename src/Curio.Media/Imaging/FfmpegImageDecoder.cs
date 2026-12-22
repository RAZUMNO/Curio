using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Media.Video;

namespace Curio.Media.Imaging;

/// <summary>
/// What ffprobe says about an image the fallback may decode: the size ffmpeg will output (after the container's crop and the
/// display rotation, which ffmpeg applies), the codec (ffprobe's <c>codec_name</c>), the frame count when known, whether the
/// file has more than one frame, whether an ICC profile was reported, and the <c>-map</c> argument that selects the primary
/// image (a stream, or a HEIF tile grid composed by ffmpeg).
/// </summary>
public sealed record FfmpegImageInfo(int Width, int Height, string Codec, int? FrameCount, bool MultiFrame, bool HasIccProfile, string Map)
{
    /// <summary>The <c>-max_pixels</c> the decode runs under; 0 gives the one for <see cref="Width"/> x <see cref="Height"/>.</summary>
    public long MaxPixels { get; init; }
}

/// <summary>
/// One frame decoded by ffmpeg: <see cref="Width"/> x <see cref="Height"/> RGBA, 8 bits a sample, orientation applied.
/// <see cref="OpaqueAlpha"/> is true when every alpha sample is 255. <see cref="ProfileKnown"/> is false when ffprobe reported
/// an ICC profile whose bytes could not be had (libvips could not read the header); then there is no pixel hash.
/// <see cref="IccProfile"/> holds the profile libvips read from the header, when it could. <see cref="MultiFrame"/>: the
/// file has more frames than this first one (no pixel hash either).
/// </summary>
public sealed record DecodedFrame(int Width, int Height, byte[] Rgba, bool OpaqueAlpha, string DecoderId, bool ProfileKnown,
    byte[]? IccProfile = null, bool MultiFrame = false)
{
    /// <summary>
    /// The pixel hash (spec §6.1) of this frame: 8-bit RGB with the alpha band dropped when fully opaque, the
    /// <see cref="IccProfile"/> digested (none, or standard sRGB, gives zeros), so an opaque frame without a profile hashes
    /// like the same pixels read by libvips from a PNG. Null when the profile is unknown or the file has several frames.
    /// </summary>
    public Hash256? ComputePixelHash()
    {
        if (!ProfileKnown || MultiFrame)
        {
            return null;
        }

        using var hasher = new PixelHasher(Width, Height, 1, [], 8, 3, hasAlpha: true);
        hasher.AppendRows(Rgba);
        return hasher.Finish(IccProfile ?? []);
    }
}

/// <summary>
/// The image decode fallback (spec §7.5): decodes with the bundled ffmpeg the images libvips cannot (BMP and JPEG XL have no
/// reader in the bundled libvips, HEIC has no HEVC decoder) or fails on (AVIF). An ffprobe header check first
/// (<see cref="ProbeAsync(string, string, CancellationToken)"/>), then one frame as raw RGBA on stdout (<see cref="DecodeAsync(string, FfmpegImageInfo, long, byte[], CancellationToken)"/>),
/// which must be exactly <c>width x height x 4</c> bytes. Both run under the rules of <see cref="VideoProbe"/>: full paths of
/// <see cref="FfmpegTools"/> (nothing runs unless they are <see cref="FfmpegStatus.Ready"/>), an argument list, a
/// <c>file:</c> input with only the <c>file</c> and <c>pipe</c> protocols, stdin closed, stdout capped, the process tree killed
/// on timeout, and no path containing <c>%</c>.
/// <para>ffprobe and ffmpeg run out of process, so they hold no decode marker. Their memory is bounded by
/// <c>-max_pixels</c> (from the size the file's header claims, <see cref="FallbackHeader"/>) and two threads, and counted in
/// the <see cref="DecodeMemoryGate"/>: a lease of <see cref="ProbeGateBytes"/> for the probe (which decodes a frame) and one
/// of <see cref="GateBytes"/> for the decode, whose frame also arrives in this process.</para>
/// </summary>
public sealed class FfmpegImageDecoder(FfmpegTools tools, IProcessRunner runner)
{
    /// <summary>The tools this decoder runs (<see cref="MediaAnalyzer.Capability"/> names their build).</summary>
    internal FfmpegTools Tools => tools;

    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DecodeTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The codecs (ffprobe's <c>codec_name</c>) each sniffed extension may hold. ffmpeg picks its decoder by content, so a probe
    /// that names any other codec (a JPEG or H.264 item in a HEIF, a PNG renamed .bmp) is not decoded: the decoder ids stay
    /// within the codecs <see cref="DecoderIds.IsLossyLoader"/> knows, and only these decoders see untrusted files.
    /// </summary>
    public static FrozenDictionary<string, FrozenSet<string>> ExpectedCodecs { get; } = new Dictionary<string, FrozenSet<string>>
    {
        ["bmp"] = FrozenSet.Create(StringComparer.Ordinal, "bmp"),
        ["jxl"] = FrozenSet.Create(StringComparer.Ordinal, "jpegxl", "jpegxl_anim"),
        ["heic"] = FrozenSet.Create(StringComparer.Ordinal, "hevc"),
        ["avif"] = FrozenSet.Create(StringComparer.Ordinal, "av1"),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Sniffed extensions the fallback is tried for (the keys of <see cref="ExpectedCodecs"/>).</summary>
    public static FrozenSet<string> FallbackExts { get; } = ExpectedCodecs.Keys.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Every codec of <see cref="ExpectedCodecs"/>, for a decode whose sniffed type is not given.</summary>
    private static readonly FrozenSet<string> AnyExpectedCodec = ExpectedCodecs.Values.SelectMany(c => c).ToFrozenSet(StringComparer.Ordinal);

    private const long ProbeStdoutCap = 4L << 20;

    /// <summary>
    /// The gate weight of a fallback decode of a <paramref name="width"/> x <paramref name="height"/> frame: 3 RGBA frames
    /// while stdout is read (<see cref="ProcessRunner"/>'s buffer grows by doubling, then is copied out), then the frame plus
    /// <see cref="ImageReads.RowsHeld"/> rows of it, which libvips holds while it shrinks the frame for the pHash and thumbnail. Saturates at
    /// <see cref="long.MaxValue"/>.
    /// </summary>
    public static long DecodePeakBytes(int width, int height)
    {
        var frame = (Int128)width * height * 4;
        var total = 3 * frame + (Int128)width * 4 * ImageReads.RowsHeld;
        return total > long.MaxValue ? long.MaxValue : Math.Max(1, (long)total);
    }

    /// <summary>
    /// The gate weight of the decode: <see cref="DecodePeakBytes"/>, which decides whether it may run at all, plus ffmpeg's
    /// own canvases (<see cref="FfmpegMemory.StillBytesPerPixel"/>). Over the whole budget, the gate lets it run alone.
    /// Saturates at <see cref="long.MaxValue"/>.
    /// </summary>
    public static long GateBytes(int width, int height)
    {
        var total = (Int128)DecodePeakBytes(width, height) + (Int128)width * height * FfmpegMemory.StillBytesPerPixel;
        return total > long.MaxValue ? long.MaxValue : (long)total;
    }

    /// <summary>The gate weight of a probe capped at <paramref name="maxPixels"/>.</summary>
    public static long ProbeGateBytes(long maxPixels) =>
        Math.Clamp(maxPixels, 1, long.MaxValue / FfmpegMemory.StillBytesPerPixel) * FfmpegMemory.StillBytesPerPixel;

    /// <summary>
    /// The pixel cap of a probe of a file whose header gives no size: the largest frame whose own copies here fit the budget,
    /// and no more than the pixel limit.
    /// </summary>
    internal static long DefaultProbeCap(long pixelLimit, long budgetBytes) => Math.Max(1 << 20, Math.Min(pixelLimit, budgetBytes / 12));

    /// <summary>
    /// The ffprobe header check of a file sniffed as <paramref name="sniffedExt"/>; null when that is not one of
    /// <see cref="FallbackExts"/>, when ffprobe cannot read the file, or when it has no picture of one of the
    /// <see cref="ExpectedCodecs"/> to decode.
    /// </summary>
    public Task<FfmpegImageInfo?> ProbeAsync(string path, string sniffedExt, CancellationToken ct) =>
        ProbeAsync(path, sniffedExt, HeaderCap(path, sniffedExt), ct);

    /// <summary><see cref="ProbeAsync(string, string, CancellationToken)"/> under a pixel cap the caller has counted.</summary>
    internal Task<FfmpegImageInfo?> ProbeAsync(string path, string sniffedExt, long maxPixels, CancellationToken ct) =>
        ExpectedCodecs.TryGetValue(sniffedExt, out var codecs) ? ProbeAsync(path, codecs, maxPixels, ct) : Task.FromResult<FfmpegImageInfo?>(null);

    private static long HeaderCap(string path, string sniffedExt)
    {
        var defaults = new Curio.Core.Library.LibrarySettings();
        return FallbackHeader.Read(path, sniffedExt) is var (w, h)
            ? Math.Min(FfmpegMemory.CapFor(w, h), FfmpegMemory.CapFor((int)Math.Sqrt(defaults.PixelLimit), (int)Math.Sqrt(defaults.PixelLimit)))
            : DefaultProbeCap(defaults.PixelLimit, 1L << 30);
    }

    private async Task<FfmpegImageInfo?> ProbeAsync(string path, FrozenSet<string> codecs, long maxPixels, CancellationToken ct)
    {
        if (VideoProbe.FileInput(tools, path, nameof(FfmpegImageDecoder)) is not { } input)
        {
            return null;
        }

        // Two packets: enough to tell a still from a multi-frame file, and the first frame's decoded size and side data.
        var result = await runner.RunAsync(tools.FfprobePath,
            ["-v", "error", "-hide_banner", "-protocol_whitelist", "file,pipe", "-of", "json", "-show_streams", "-show_stream_groups",
             "-show_frames", "-read_intervals", "%+#2", .. FfmpegMemory.InputLimits(maxPixels), input],
            FfmpegMemory.TimeoutFor(ProbeTimeout, maxPixels), ProbeStdoutCap, ct).ConfigureAwait(false);
        if (result.TimedOut || result.ExitCode != 0)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(result.Stdout, FfprobeJsonContext.Default.FfprobeOutput) is { } output
                && Parse(output, codecs) is { } info ? info with { MaxPixels = maxPixels } : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Probes, then decodes the first frame; null when unreadable, over <paramref name="pixelLimit"/> (not decoded) or failed.
    /// Without a sniffed type, any codec of <see cref="ExpectedCodecs"/> is accepted; the analysis and the thumbnails probe
    /// with theirs (<see cref="ProbeAsync(string, string, CancellationToken)"/>).
    /// </summary>
    public async Task<DecodedFrame?> DecodeAsync(string path, long pixelLimit, CancellationToken ct) =>
        await ProbeAsync(path, AnyExpectedCodec, DefaultProbeCap(pixelLimit, 1L << 30), ct).ConfigureAwait(false) is { } info
            ? await DecodeAsync(path, info, pixelLimit, null, ct).ConfigureAwait(false)
            : null;

    /// <summary>
    /// Decodes the first frame of the image <paramref name="info"/> (from <see cref="ProbeAsync(string, string, CancellationToken)"/>) describes. Null over
    /// <paramref name="pixelLimit"/> (nothing runs), and when ffmpeg fails, times out or outputs anything but exactly
    /// <c>width x height x 4</c> bytes. <paramref name="headerIcc"/> is the ICC profile libvips read from the header, when it
    /// could: it makes a reported profile known and enters the pixel hash.
    /// </summary>
    public async Task<DecodedFrame?> DecodeAsync(string path, FfmpegImageInfo info, long pixelLimit, byte[]? headerIcc, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (VideoProbe.FileInput(tools, path, nameof(FfmpegImageDecoder)) is not { } input)
        {
            return null;
        }

        var expected = (long)info.Width * info.Height * 4;
        if ((long)info.Width * info.Height > pixelLimit || expected >= Array.MaxLength)
        {
            return null;
        }

        var result = await runner.RunAsync(tools.FfmpegPath,
            ["-v", "error", "-nostdin", "-hide_banner", "-protocol_whitelist", "file,pipe",
             .. FfmpegMemory.InputLimits(info.MaxPixels > 0 ? info.MaxPixels : FfmpegMemory.CapFor(info.Width, info.Height)), "-i", input,
             "-filter_complex", ToRgba(info.Map), "-map", "[frame]", "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgba", "-"],
            FfmpegMemory.TimeoutFor(DecodeTimeout, (long)info.Width * info.Height), expected + 1, ct).ConfigureAwait(false);
        if (result.TimedOut || result.ExitCode != 0 || result.Stdout.LongLength != expected)
        {
            Trace.TraceWarning($"{nameof(FfmpegImageDecoder)}: '{path}' did not decode to {info.Width}x{info.Height} RGBA " +
                $"(exit {result.ExitCode}, timed out {result.TimedOut}, {result.Stdout.LongLength} bytes): {result.StderrTail}");
            return null;
        }

        return new DecodedFrame(info.Width, info.Height, result.Stdout, IsOpaque(result.Stdout), DecoderId(info.Codec),
            ProfileKnown: !info.HasIccProfile || headerIcc is not null, headerIcc, info.MultiFrame);
    }

    /// <summary>
    /// The filter graph from <paramref name="map"/> (a stream, or a tile grid's label) to the frame. It names the scaler for
    /// the YUV to RGB conversion and asks it to be exact, so that a frame (and with it the pixel hash) is the same on every
    /// CPU (final review K-3; <c>-sws_flags</c> does not reach a tile grid's scaler). The container's crop and the rotation
    /// are still applied by ffmpeg before it.
    /// </summary>
    internal static string ToRgba(string map) =>
        $"{(map.StartsWith('[') ? map : $"[{map}]")}scale=flags=bicubic+accurate_rnd+bitexact,format=rgba[frame]";

    private string DecoderId(string codec) => $"{DecoderIds.Ffmpeg}/{tools.DecoderVersion}/{codec}";

    /// <summary>
    /// The primary image: a HEIF tile grid marked default (composed by ffmpeg, mapped by its filter label), else the video
    /// stream marked default (a HEIF primary item), else the first video stream that is not cover art. Null unless its codec
    /// (every tile's, for a grid) is one of <paramref name="codecs"/>.
    /// </summary>
    internal static FfmpegImageInfo? Parse(FfprobeOutput output, IReadOnlySet<string> codecs)
    {
        var streams = output.Streams ?? [];
        var frames = output.Frames ?? [];
        var grid = output.StreamGroups?.FirstOrDefault(g => g is { Type: "Tile Grid", Index: not null, Disposition.Default: 1 }
            && g.Components is [{ NbTiles: > 1 }, ..]);
        if (grid is not null)
        {
            var component = grid.Components![0];
            var tiles = (component.Subcomponents ?? []).Select(t => t.StreamIndex).ToHashSet();
            var tileStreams = streams.Where(s => tiles.Contains(s.Index)).ToList();
            if (tileStreams.Count == 0 || tileStreams.Any(s => s.CodecName is not { } c || !codecs.Contains(c)))
            {
                return null;
            }

            var icc = HasIcc(grid.SideDataList) || tileStreams.Any(s => HasIcc(s.SideDataList))
                || frames.Any(f => tiles.Contains(f.StreamIndex) && HasIcc(f.SideDataList));
            return Info(component.Width ?? 0, component.Height ?? 0, VideoProbe.QuarterTurns(grid.SideDataList, null),
                tileStreams.FirstOrDefault()?.CodecName, 1, false, icc, $"[0:g:{grid.Index}]");
        }

        var pictures = streams.Where(s => s is { CodecType: "video", Index: not null } && s.Disposition?.AttachedPic != 1).ToList();
        if ((pictures.FirstOrDefault(s => s.Disposition?.Default == 1) ?? pictures.FirstOrDefault()) is not { } stream
            || stream.CodecName is not { } codec || !codecs.Contains(codec))
        {
            return null;
        }

        var own = frames.Where(f => f.StreamIndex == stream.Index).ToList();
        var (width, height) = own is [{ Width: > 0, Height: > 0 } first, ..] ? (first.Width!.Value, first.Height!.Value)
            : (stream.Width ?? 0, stream.Height ?? 0);
        if (stream.SideDataList?.FirstOrDefault(d => d.SideDataType == "Frame Cropping") is { } crop)
        {
            width -= (crop.CropLeft ?? 0) + (crop.CropRight ?? 0);
            height -= (crop.CropTop ?? 0) + (crop.CropBottom ?? 0);
        }

        int? nbFrames = int.TryParse(stream.NbFrames, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
        var multi = nbFrames > 1 || own.Count > 1;
        // Without nb_frames, a multi-frame file counts at least the frames seen (the probe reads two).
        var frameCount = nbFrames ?? (multi ? Math.Max(2, own.Count) : 1);
        var hasIcc = HasIcc(stream.SideDataList) || own.Any(f => HasIcc(f.SideDataList));
        // ffmpeg's autorotate turns by the decoded frame's display matrix: the container's, copied onto the frame, or the
        // codec's own (a HEVC display-orientation SEI), which replaces it. Only without one on the frame, the stream's.
        var turns = own.FirstOrDefault()?.SideDataList?.FirstOrDefault(d => d.SideDataType == FrameDisplayMatrix) is { } matrix
            ? VideoProbe.QuarterTurns(matrix.Rotation)
            : VideoProbe.QuarterTurns(stream.SideDataList, stream.Tags);
        return Info(width, height, turns, codec, frameCount, multi, hasIcc, $"0:{stream.Index}");
    }

    /// <summary>ffprobe's name for a frame's display matrix (a stream's is "Display Matrix").</summary>
    private const string FrameDisplayMatrix = "3x3 displaymatrix";

    private static FfmpegImageInfo? Info(int width, int height, int quarterTurns, string? codec, int? frames, bool multi, bool icc, string map)
    {
        if (width <= 0 || height <= 0 || string.IsNullOrEmpty(codec) || codec.Contains('/', StringComparison.Ordinal))
        {
            return null;
        }

        if (quarterTurns % 2 == 1)
        {
            (width, height) = (height, width);
        }

        return new FfmpegImageInfo(width, height, codec, frames, multi, icc, map);
    }

    /// <summary>ffprobe names it "ICC Profile" on a stream and "ICC profile" on a frame.</summary>
    private static bool HasIcc(IReadOnlyList<FfprobeSideData>? sideData) =>
        sideData?.Any(d => string.Equals(d.SideDataType, "ICC profile", StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>True when every 4th byte (alpha) of <paramref name="rgba"/> is 255; a vectorized scan.</summary>
    internal static bool IsOpaque(ReadOnlySpan<byte> rgba)
    {
        var pixels = MemoryMarshal.Cast<byte, uint>(rgba[..(rgba.Length / 4 * 4)]);
        var mask = BitConverter.IsLittleEndian ? 0xFF000000u : 0x000000FFu;
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var vectorMask = new Vector<uint>(mask);
            var vectors = MemoryMarshal.Cast<uint, Vector<uint>>(pixels);
            foreach (var v in vectors)
            {
                if ((v & vectorMask) != vectorMask)
                {
                    return false;
                }
            }

            i = vectors.Length * Vector<uint>.Count;
        }

        for (; i < pixels.Length; i++)
        {
            if ((pixels[i] & mask) != mask)
            {
                return false;
            }
        }

        return true;
    }
}
