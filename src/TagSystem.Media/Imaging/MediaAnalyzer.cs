using NetVips;
using TagSystem.Core.Import;
using TagSystem.Core.Thumbs;

namespace TagSystem.Media.Imaging;

/// <summary>
/// Image analysis facade (spec §5 step 4): header probe, loader check, pixel hash, then one shrink-on-load read at
/// <see cref="ThumbSpec.SmallSide"/> that gives both the pHash and the <c>t256</c> (<see cref="ImageAnalysis.Thumb"/>).
/// The decode marker is held only while native code parses the file (the probe, then the decodes), never while waiting
/// for the memory gate, so a file queued behind a crashing decode is not quarantined with it. Libvips and header errors
/// become <see cref="DecodeState.Unsupported"/>; cancellation propagates and is checked between the native steps.
/// <para>Memory (spec §5 step 3, §9.3): every decode takes one <see cref="DecodeMemoryGate"/> lease weighted by its
/// estimated peak (<see cref="DecodePeakBytes"/>), held across the pixel-hash and small reads and released before
/// returning. A decode whose estimate is over the gate's whole budget does not run: the image gets no pixel hash, no
/// pHash and no <c>t256</c>, as over the pixel limit (<see cref="ImageReadPlan"/>). Over the pixel limit there is no
/// pixel hash, and the pHash and <c>t256</c> come only from a shrink-on-load read that does not hold the full-size image:
/// a baseline JPEG (libjpeg scales while decoding) or WebP (it holds one RGBA canvas of at most 16383 x 16383, which the
/// estimate counts).</para>
/// </summary>
public sealed class MediaAnalyzer(DecodeMemoryGate gate, IDecodeMarker marker, IVideoProbe? video = null) : IMediaAnalyzer
{
    /// <summary>
    /// Rows of the decoded width that libvips holds during the reads, whatever the image's height: its line caches and
    /// the pHash thumbnail pipeline (measured up to about 1,170 with one libvips thread; see <see cref="VipsSetup"/>).
    /// </summary>
    private const int RowsHeld = 1280;

    public async Task<ImageAnalysis> AnalyzeImageAsync(string path, string sniffedExt, AnalysisLimits limits, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ImageHeader header;
        try
        {
            using var _ = marker.Enter(path);
            header = ImageProbe.Read(path);
        }
        catch (Exception e) when (e is VipsException or InvalidDataException)
        {
            return new ImageAnalysis(null, null, null, null, null, null, false, DecodeState.Unsupported);
        }

        if (!VipsSetup.LoaderMatches(sniffedExt, header.Loader))
        {
            return new ImageAnalysis(null, null, null, null, null, null, false, DecodeState.Unsupported);
        }

        ct.ThrowIfCancellationRequested();
        var (read, peak) = ImageReadPlan.Plan(header, limits.PixelLimit, gate.BudgetBytes);
        if (!read)
        {
            return new ImageAnalysis(header.Width, header.Height, header.Frames, null, null, null, false, DecodeState.Ok);
        }

        using var lease = await gate.EnterAsync(peak, ct);
        try
        {
            TagSystem.Core.Hashing.Hash256? pixel;
            SmallRead? small;
            using (marker.Enter(path))
            {
                pixel = PixelHashReader.Compute(path, header, limits.PixelLimit, limits.AnimationWorkCap);
                ct.ThrowIfCancellationRequested();
                using var thumb = ThumbnailMaker.ShrinkRead(path, ThumbSpec.SmallSide);
                small = thumb is null ? null : SmallRead.From(thumb);
            }

            return new ImageAnalysis(header.Width, header.Height, header.Frames, pixel,
                pixel is null ? null : PixelHashReader.DecoderId(header.Loader),
                small?.PHash?.Hash, small?.PHash is { } p && p.Detail < limits.LowDetailFloor, DecodeState.Ok, Thumb: small?.Thumb);
        }
        catch (Exception e) when (e is VipsException or InvalidDataException)
        {
            return new ImageAnalysis(header.Width, header.Height, header.Frames, null, null, null, false, DecodeState.Unsupported);
        }
    }

    /// <summary>Longest side of the frame the video pHash is taken from (ffmpeg scales it down, never up).</summary>
    internal const int VideoFrameSide = 1024;

    /// <summary>
    /// Video analysis (spec §5 step 4, §7.2): ffprobe, then the automatic frame as PNG from ffmpeg, then the pHash and the
    /// <c>t256</c> from that frame (<see cref="DecodeFrameAsync{T}"/>: inside the marker, under the gate). ffprobe and
    /// ffmpeg run out of process, so they hold neither the gate nor the marker. No video gets a pixel hash. When the probe
    /// or the frame fails, the video is <see cref="DecodeState.Unsupported"/>, keeping what the probe learned.
    /// </summary>
    public async Task<ImageAnalysis> AnalyzeVideoAsync(string path, AnalysisLimits limits, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // No probe, or a null from it, also means ffmpeg is missing or changed, not only that the file is unreadable. The
        // video is still stored unsupported (like M1a's unreadable formats); plan Task 6b re-analyses unsupported files
        // when the analyzer can read more (ffmpeg back, a new version).
        if (video is null || await video.ProbeAsync(path, ct).ConfigureAwait(false) is not { } info)
        {
            return new ImageAnalysis(null, null, null, null, null, null, false, DecodeState.Unsupported);
        }

        var unsupported = new ImageAnalysis(info.Width, info.Height, info.FrameCount, null, null, null, false, DecodeState.Unsupported,
            info.DurationMs, info.HasAudio);
        var png = await video.GrabFramePngAsync(path, VideoFrames.AutomaticFrameMs(info.DurationMs), VideoFrameSide, ct).ConfigureAwait(false);
        if (png is null)
        {
            return unsupported;
        }

        ct.ThrowIfCancellationRequested();
        try
        {
            var small = await DecodeFrameAsync(png, path, gate, marker, frame =>
            {
                using var thumb = frame.ThumbnailImage(ThumbSpec.SmallSide, height: ThumbSpec.SmallSide, size: Enums.Size.Down,
                    failOn: Enums.FailOn.Error);
                using var inMemory = thumb.CopyMemory();
                return SmallRead.From(inMemory);
            }, ct).ConfigureAwait(false);
            if (small is null)
            {
                return unsupported;
            }

            return unsupported with
            {
                PHash = small.PHash?.Hash,
                LowDetail = small.PHash is { } p && p.Detail < limits.LowDetailFloor,
                State = DecodeState.Ok,
                Thumb = small.Thumb,
            };
        }
        catch (VipsException)
        {
            return unsupported;
        }
    }

    /// <summary>The pHash and the <c>t256</c>, both from one small rendition already in memory.</summary>
    private sealed record SmallRead(PHashResult? PHash, EncodedThumb Thumb)
    {
        public static SmallRead From(Image small) => new(PHashReader.FromThumbnail(small), ThumbnailEncoder.Encode(small));
    }

    /// <summary>
    /// Decodes a frame ffmpeg wrote as PNG (a video frame) and hands it to <paramref name="use"/>, which runs inside the
    /// marker and under a gate lease weighted like a streaming PNG (<see cref="RowsHeld"/> rows of 4 bytes a pixel) plus one
    /// RGBA frame. The PNG header is read first, inside the marker but before the gate. Null when the bytes are not a PNG;
    /// a corrupt PNG throws <see cref="VipsException"/>.
    /// </summary>
    internal static async Task<T?> DecodeFrameAsync<T>(byte[] png, string markerKey, DecodeMemoryGate gate, IDecodeMarker marker,
        Func<Image, T> use, CancellationToken ct) where T : class
    {
        VipsSetup.EnsureInitialized();
        int width, height;
        using (marker.Enter(markerKey))
        using (var header = Image.NewFromBuffer(png, failOn: Enums.FailOn.Error))
        {
            if (header.Get("vips-loader") is not "pngload_buffer")
            {
                return null;
            }

            (width, height) = (header.Width, header.Height);
        }

        using var lease = await gate.EnterAsync(Math.Max(1, (long)width * 4 * RowsHeld + (long)width * height * 4), ct).ConfigureAwait(false);
        using (marker.Enter(markerKey))
        using (var frame = Image.NewFromBuffer(png, failOn: Enums.FailOn.Error))
        {
            return use(frame);
        }
    }

    /// <summary>
    /// Whether an image's analysis read may run, and the gate weight it takes; <see cref="ThumbnailMaker"/> applies the same
    /// rules. Over the pixel limit only a shrink-on-load read that does not hold the full-size image runs
    /// (<see cref="ShrinksOnLoadBounded"/>; the pixel hash decodes nothing there); a read whose estimate
    /// (<see cref="DecodePeakBytes"/>) is over the gate's whole budget never runs.
    /// </summary>
    internal static class ImageReadPlan
    {
        public static (bool Read, long PeakBytes) Plan(ImageHeader h, long pixelLimit, long budgetBytes)
        {
            var peak = DecodePeakBytes(h);
            var read = ((long)h.Width * h.Height <= pixelLimit || ShrinksOnLoadBounded(h)) && peak <= budgetBytes;
            return (read, peak);
        }
    }

    /// <summary>
    /// Shrink-on-load that does not hold the full-size image: a baseline JPEG (libjpeg scales while decoding), or WebP (one
    /// canvas of at most 16383 x 16383). A progressive JPEG buffers every coefficient of the full-size image, so it is not.
    /// </summary>
    private static bool ShrinksOnLoadBounded(ImageHeader h) =>
        (h.Loader.StartsWith("jpegload", StringComparison.Ordinal) && !h.Interlaced) || h.Loader.StartsWith("webpload", StringComparison.Ordinal);

    /// <summary>
    /// Estimated peak memory of the analysis reads (the pixel hash, then the pHash), from measurements with libvips 8.18
    /// and one libvips thread (spec Build amendments, M1a final review round 2). It is <see cref="RowsHeld"/> rows of
    /// <c>Width * Bands * BitDepth / 8</c> bytes, plus what the decoder holds besides, where a frame is
    /// <c>Width * Height * Bands * BitDepth / 8</c> bytes:
    /// <list type="bullet">
    /// <item>baseline JPEG, non-interlaced PNG: nothing (they stream);</item>
    /// <item>progressive or other multi-scan JPEG: 3 frames (libjpeg keeps every coefficient, 2 bytes a sample, and the
    /// output);</item>
    /// <item>interlaced PNG, TIFF (a strip or tile may be the whole frame): 1 frame;</item>
    /// <item>GIF: 8 bytes a pixel (nsgif's RGBA canvases);</item>
    /// <item>WebP: 16 bytes a pixel, 24 for an animation (RGBA canvases, libwebp's animation decoder);</item>
    /// <item>HEIF/AVIF: 6 frames (measured 16 bytes a pixel for 8-bit RGB AVIF); JPEG XL and any other loader the same
    /// (no JPEG XL in the bundled libvips to measure);</item>
    /// <item>any EXIF rotation: 1 frame more (a still loads for random access; an animation copies a frame).</item>
    /// </list>
    /// An animation decodes one frame at a time, so frames count once. Not counted: a per-worker constant of up to about
    /// 64 MB measured (library state, managed copies of fetched rows that the GC reclaims), the same for any image, and
    /// file-backed pages (the mapped input file, libvips' temporary files), which the OS can evict.
    /// Saturates at <see cref="long.MaxValue"/>.
    /// </summary>
    internal static long DecodePeakBytes(ImageHeader h)
    {
        var pixels = (Int128)h.Width * h.Height;
        var pixelBytes = (Int128)h.Bands * Math.Max(1, h.BitDepth / 8);
        var frame = pixels * pixelBytes;
        var held = h.Loader switch
        {
            var l when l.StartsWith("jpegload", StringComparison.Ordinal) => h.Interlaced ? 3 * frame : 0,
            var l when l.StartsWith("pngload", StringComparison.Ordinal) => h.Interlaced ? frame : 0,
            var l when l.StartsWith("tiffload", StringComparison.Ordinal) => frame,
            var l when l.StartsWith("gifload", StringComparison.Ordinal) => 8 * pixels,
            var l when l.StartsWith("webpload", StringComparison.Ordinal) => (h.IsAnimated ? 24 : 16) * pixels,
            _ => 6 * frame,
        };
        if (h.Orientation != 1)
        {
            held += frame;
        }

        var total = h.Width * pixelBytes * RowsHeld + held;
        return total > long.MaxValue ? long.MaxValue : Math.Max(1, (long)total);
    }
}
