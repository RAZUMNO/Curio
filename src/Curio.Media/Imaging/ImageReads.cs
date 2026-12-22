using System.Diagnostics;
using NetVips;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Media.Video;

namespace Curio.Media.Imaging;

/// <summary>
/// The native reads that <see cref="MediaAnalyzer"/> and <see cref="ThumbnailMaker"/> share, and the memory rules around
/// them: whether an image's read may run and what it weighs (<see cref="ImageReadPlan"/>, <see cref="DecodePeakBytes"/>),
/// the shrink-on-load read (<see cref="ShrinkRead"/>), the decode of a video frame (<see cref="DecodeFrameAsync{T}"/>) and the
/// ffmpeg image decode fallback's read (<see cref="FallbackReadAsync{T}"/>).
/// </summary>
internal static class ImageReads
{
    /// <summary>
    /// Rows of the decoded width that libvips holds during the reads, whatever the image's height: its line caches and
    /// the pHash thumbnail pipeline (measured up to about 1,170 with one libvips thread; see <see cref="VipsSetup"/>).
    /// </summary>
    internal const int RowsHeld = 1280;

    /// <summary>
    /// One shrink-on-load read of <paramref name="path"/> (page <paramref name="page"/> of an animation), fit within
    /// <paramref name="maxSide"/> x <paramref name="maxSide"/>, never upscaled, EXIF orientation applied, copied to memory
    /// so that its users do not decode it again. Null when the file's samples are not 8 or 16-bit unsigned (float, signed,
    /// complex: the thumbnailer would convert them, so the file's own format is looked at first). Corrupt or truncated
    /// files throw <see cref="VipsException"/> (fail-on error). The caller holds the gate and the marker.
    /// </summary>
    internal static Image? ShrinkRead(string path, int maxSide, int page = 0)
    {
        VipsSetup.EnsureInitialized();
        using (var source = Image.NewFromFile(path, access: Enums.Access.Sequential, failOn: Enums.FailOn.Error))
        {
            if (source.Format is not (Enums.BandFormat.Uchar or Enums.BandFormat.Ushort)) return null;
        }

        var name = page > 0 ? $"{path}[page={page}]" : path;
        using var lazy = Image.Thumbnail(name, maxSide, height: maxSide, size: Enums.Size.Down, failOn: Enums.FailOn.Error);
        return lazy.CopyMemory();
    }

    /// <summary>The eight bytes every PNG starts with.</summary>
    private static ReadOnlySpan<byte> PngSignature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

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
        // The PNG loader by name, never libvips' sniffing: sniffed bytes could reach another reader (librsvg, since SVG
        // rendering is on).
        if (!png.AsSpan().StartsWith(PngSignature))
        {
            return null;
        }

        int width, height;
        using (marker.Enter(markerKey))
        using (var header = Image.PngloadBuffer(png, failOn: Enums.FailOn.Error))
        {
            (width, height) = (header.Width, header.Height);
        }

        using var lease = await gate.EnterAsync(Math.Max(1, (long)width * 4 * RowsHeld + (long)width * height * 4), ct).ConfigureAwait(false);
        using (marker.Enter(markerKey))
        using (var frame = Image.PngloadBuffer(png, failOn: Enums.FailOn.Error))
        {
            return use(frame);
        }
    }

    /// <summary>How the ffmpeg fallback's read of an image ended (<see cref="FallbackReadAsync{T}"/>).</summary>
    internal enum FallbackStatus
    {
        /// <summary>ffprobe could not read the file (or nothing may run on it): unsupported, nothing known.</summary>
        Unreadable,
        /// <summary>Probed, but over the pixel limit or the gate's whole budget: not decoded, as libvips' reads.</summary>
        NotRead,
        /// <summary>Probed, but ffmpeg's decode or libvips' read of its frame failed: unsupported, the size known.</summary>
        Failed,
        /// <summary>Decoded and read.</summary>
        Read,
    }

    /// <summary>
    /// What <see cref="FallbackReadAsync{T}"/> learned and made: when read, <see cref="Value"/>, the <see cref="PixelHash"/> (when
    /// asked for and the frame has one) and the frame's <see cref="DecoderId"/>. The frame itself is not kept: its memory is
    /// only counted while the lease is held.
    /// </summary>
    internal sealed record FallbackResult<T>(FallbackStatus Status, FfmpegImageInfo? Info, T? Value = null, Hash256? PixelHash = null,
        string? DecoderId = null) where T : class;

    /// <summary>
    /// The ffmpeg image decode fallback's read (spec §7.5), shared by <see cref="MediaAnalyzer"/> and <see cref="ThumbnailMaker"/>.
    /// The size the file's header claims (<see cref="FallbackHeader"/>) is checked first: over <paramref name="pixelLimit"/> or
    /// the gate's budget, nothing runs. Then ffprobe's header check (the codec must be one <paramref name="sniffedExt"/> may
    /// hold) under a lease of <see cref="FfmpegImageDecoder.ProbeGateBytes"/>, released before the next, and (within the limit
    /// and <see cref="FfmpegImageDecoder.DecodePeakBytes"/>) one gate lease of <see cref="FfmpegImageDecoder.GateBytes"/>,
    /// taken before ffmpeg runs, and held until everything that reads the frame is done. ffprobe and ffmpeg run out of process, outside the marker;
    /// the frame is handed to <paramref name="use"/> as a libvips image (sRGB, 8-bit, alpha dropped when opaque, carrying
    /// <paramref name="headerIcc"/> as its <c>icc-profile-data</c> so that thumbnails are converted to sRGB as libvips' own
    /// reads are) inside the marker; then, still under the lease, <paramref name="pixelHash"/> reads the whole frame.
    /// <paramref name="headerIcc"/>: the ICC profile libvips read from the header, when it could.
    /// </summary>
    internal static async Task<FallbackResult<T>> FallbackReadAsync<T>(FfmpegImageDecoder fallback, string path, string sniffedExt, byte[]? headerIcc,
        long pixelLimit, DecodeMemoryGate gate, IDecodeMarker marker, Func<Image, T?> use, Func<DecodedFrame, Hash256?>? pixelHash,
        CancellationToken ct) where T : class
    {
        if (!FfmpegImageDecoder.ExpectedCodecs.ContainsKey(sniffedExt))
        {
            return new(FallbackStatus.Unreadable, null);
        }

        bool TooLarge(int width, int height) =>
            (long)width * height > pixelLimit || FfmpegImageDecoder.DecodePeakBytes(width, height) > gate.BudgetBytes;

        var claimed = FallbackHeader.Read(path, sniffedExt);
        if (claimed is var (cw, ch) && TooLarge(cw, ch))
        {
            return new(FallbackStatus.NotRead, new FfmpegImageInfo(cw, ch, "", null, false, false, ""));
        }

        var cap = claimed is var (w, h) ? FfmpegMemory.CapFor(w, h) : FfmpegImageDecoder.DefaultProbeCap(pixelLimit, gate.BudgetBytes);
        FfmpegImageInfo? probed;
        using (await gate.EnterAsync(FfmpegImageDecoder.ProbeGateBytes(cap), ct).ConfigureAwait(false))
        {
            probed = await fallback.ProbeAsync(path, sniffedExt, cap, ct).ConfigureAwait(false);
        }

        if (probed is not { } info)
        {
            return new(FallbackStatus.Unreadable, null);
        }

        if (TooLarge(info.Width, info.Height))
        {
            return new(FallbackStatus.NotRead, info);
        }

        ct.ThrowIfCancellationRequested();
        using var lease = await gate.EnterAsync(FfmpegImageDecoder.GateBytes(info.Width, info.Height), ct).ConfigureAwait(false);
        if (await fallback.DecodeAsync(path, info, pixelLimit, headerIcc, ct).ConfigureAwait(false) is not { } frame)
        {
            return new(FallbackStatus.Failed, info);
        }

        ct.ThrowIfCancellationRequested();
        T? value;
        try
        {
            VipsSetup.EnsureInitialized();
            using (marker.Enter(path))
            using (var raw = Image.NewFromMemory(frame.Rgba, frame.Width, frame.Height, 4, Enums.BandFormat.Uchar))
            using (var bands = frame.OpaqueAlpha ? raw.ExtractBand(0, n: 3) : raw.Copy())
            using (var srgb = bands.Copy(interpretation: Enums.Interpretation.Srgb))
            using (var tagged = frame.IccProfile is { } icc ? srgb.Mutate(m => m.Set(GValue.BlobType, "icc-profile-data", icc)) : srgb.Copy())
            {
                value = use(tagged);
            }
        }
        catch (VipsException e)
        {
            Trace.TraceWarning($"Fallback: libvips could not read ffmpeg's frame of '{path}': {e.Message}");
            return new(FallbackStatus.Failed, info);
        }

        return new(FallbackStatus.Read, info, value, pixelHash?.Invoke(frame), frame.DecoderId);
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
