using System.Diagnostics;
using NetVips;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Media.Video;

namespace Curio.Media.Imaging;

/// <summary>
/// Image analysis facade (spec §5 step 4): header probe, loader check, pixel hash, then one shrink-on-load read at
/// <see cref="ThumbSpec.SmallSide"/> that gives both the pHash and the <c>t256</c> (<see cref="ImageAnalysis.Thumb"/>).
/// The decode marker is held only while native code parses the file (the probe, then the decodes), never while waiting
/// for the memory gate, so a file queued behind a crashing decode is not quarantined with it. Libvips and header errors
/// become <see cref="DecodeState.Unsupported"/>; cancellation propagates and is checked between the native steps.
/// <para>Memory (spec §5 step 3, §9.3): every decode takes one <see cref="DecodeMemoryGate"/> lease weighted by its
/// estimated peak (<see cref="ImageReads.DecodePeakBytes"/>), held across the pixel-hash and small reads and released before
/// returning. A decode whose estimate is over the gate's whole budget does not run: the image gets no pixel hash, no
/// pHash and no <c>t256</c>, as over the pixel limit (<see cref="ImageReads.ImageReadPlan"/>). Over the pixel limit there is no
/// pixel hash, and the pHash and <c>t256</c> come only from a shrink-on-load read that does not hold the full-size image:
/// a baseline JPEG (libjpeg scales while decoding) or WebP (it holds one RGBA canvas of at most 16383 x 16383, which the
/// estimate counts).</para>
/// <para>Fallback (spec §7.5): with an <see cref="FfmpegImageDecoder"/>, a file of one of its
/// <see cref="FfmpegImageDecoder.FallbackExts"/> that libvips cannot open or decode (BMP, JPEG XL, HEIC; AVIF when libvips
/// fails) is decoded by ffmpeg instead (<see cref="ImageReads.FallbackReadAsync{T}"/>); its pixel hash carries the decoder id
/// <c>ffmpeg/&lt;version&gt;/&lt;codec&gt;</c>.</para>
/// </summary>
public sealed class MediaAnalyzer(DecodeMemoryGate gate, IDecodeMarker marker, IVideoProbe? video = null,
    FfmpegImageDecoder? fallback = null) : IMediaAnalyzer
{
    private string? _capability;

    /// <summary>
    /// What this analyzer can read (plan Task 6b), as
    /// <c>&lt;ThumbSpec.GeneratorVersion&gt;|libvips/&lt;version&gt;|ffmpeg/&lt;DecoderVersion or none&gt;|video/&lt;on|off&gt;|fallback/&lt;on|off&gt;|svg/&lt;on|off&gt;/&lt;SvgPreScan.RulesVersion&gt;</c>:
    /// the libvips version, the ffmpeg build (<see cref="FfmpegTools.DecoderVersion"/> of the Ready tools the fallback or the
    /// <see cref="VideoProbe"/> runs, so a new recipe under the same release counts; <c>none</c> without them), whether videos
    /// are probed, whether the ffmpeg image decode fallback is there (BMP, JPEG XL and HEIC), whether SVGs are rendered
    /// (<see cref="VipsSetup.SvgRendering"/>) and under which pre-scan rules. Worked out when first read (it loads libvips),
    /// not when the analyzer is built.
    /// </summary>
    public string Capability => _capability ??= string.Join('|',
        ThumbSpec.GeneratorVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
        $"libvips/{LibvipsVersionOf()}",
        $"ffmpeg/{((fallback?.Tools ?? (video as VideoProbe)?.Tools) is { Status: FfmpegStatus.Ready } tools ? tools.DecoderVersion : "none")}",
        $"video/{(video is null ? "off" : "on")}",
        $"fallback/{(fallback is null ? "off" : "on")}",
        $"svg/{(VipsSetup.SvgRendering ? "on" : "off")}/{SvgPreScan.RulesVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)}");

    /// <summary>Test seam: the libvips version <see cref="Capability"/> names (<see cref="VipsSetup.LibvipsVersion"/>).</summary>
    internal Func<string> LibvipsVersionOf { get; init; } = () => VipsSetup.LibvipsVersion;

    /// <summary>Test seam: encodes the <c>t256</c> (<see cref="ThumbnailEncoder.Encode"/>).</summary>
    internal Func<Image, EncodedThumb> EncodeThumb { get; init; } = ThumbnailEncoder.Encode;

    /// <summary>Test seam: how long an SVG render (and the wait for its slot) may take (<see cref="SvgRenderer.Timeout"/>).</summary>
    internal TimeSpan SvgTimeout { get; init; } = SvgRenderer.Timeout;

    /// <summary>Test seam: the SVG pre-scan's caps (<see cref="SvgScanLimits.Default"/>).</summary>
    internal SvgScanLimits SvgLimits { get; init; } = SvgScanLimits.Default;

    /// <summary>Test seam: the SVG render slots (<see cref="SvgRenderer.SharedSlots"/>).</summary>
    internal SemaphoreSlim SvgSlots { get; init; } = SvgRenderer.SharedSlots;

    /// <summary>Test seam: the font warm-up SVG renders wait for (<see cref="SvgFontWarmUp.Shared"/>).</summary>
    internal SvgFontWarmUp SvgWarmUp { get; init; } = SvgFontWarmUp.Shared;

    /// <summary>Test seam: the fallback's pixel hash (<see cref="DecodedFrame.ComputePixelHash"/>).</summary>
    internal Func<DecodedFrame, Curio.Core.Hashing.Hash256?> PixelHashOf { get; init; } = frame => frame.ComputePixelHash();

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
            TraceFallback(path, sniffedExt, "cannot open it", e);
            return await FallbackOrUnsupportedAsync(path, sniffedExt, null, limits, ct).ConfigureAwait(false);
        }

        if (!VipsSetup.LoaderMatches(sniffedExt, header.Loader))
        {
            return await FallbackOrUnsupportedAsync(path, sniffedExt, null, limits, ct).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        // libvips sees only an APNG's default image: how many frames it has is what its acTL says.
        var count = header.MayBeApng ? ImageProbe.ApngFrames(path) ?? header.Frames : header.Frames;
        var (read, peak) = ImageReads.ImageReadPlan.Plan(header, limits.PixelLimit, gate.BudgetBytes);
        if (!read)
        {
            return new ImageAnalysis(header.Width, header.Height, count, null, null, null, false, DecodeState.Ok);
        }

        using (await gate.EnterAsync(peak, ct).ConfigureAwait(false))
        {
            try
            {
                Curio.Core.Hashing.Hash256? pixel;
                SmallRead? small;
                using (marker.Enter(path))
                {
                    pixel = PixelHashReader.Compute(path, header, limits.PixelLimit, limits.AnimationWorkCap);
                    ct.ThrowIfCancellationRequested();
                    using var thumb = ImageReads.ShrinkRead(path, ThumbSpec.SmallSide);
                    small = thumb is null ? null : SmallRead.From(thumb, EncodeThumb, path);
                }

                return new ImageAnalysis(header.Width, header.Height, count, pixel,
                    pixel is null ? null : PixelHashReader.DecoderId(header.Loader),
                    small?.PHash?.Hash, small?.PHash is { } p && p.Detail < limits.LowDetailFloor, DecodeState.Ok, Thumb: small?.Thumb);
            }
            catch (Exception e) when ((e is VipsException or InvalidDataException) && !CanFallBack(sniffedExt))
            {
                return new ImageAnalysis(header.Width, header.Height, count, null, null, null, false, DecodeState.Unsupported);
            }
            catch (Exception e) when (e is VipsException or InvalidDataException)
            {
                // libvips read the header but not the pixels (HEIC: no HEVC decoder): the fallback, once this lease is released.
                TraceFallback(path, sniffedExt, "read its header but cannot decode it", e);
            }
        }

        return await FallbackOrUnsupportedAsync(path, sniffedExt, header, limits, ct).ConfigureAwait(false);
    }

    private bool CanFallBack(string sniffedExt) => fallback is not null && FfmpegImageDecoder.FallbackExts.Contains(sniffedExt);

    /// <summary>Leaves the reason libvips failed in the trace when the fallback is tried, so a double failure keeps both.</summary>
    private void TraceFallback(string path, string sniffedExt, string what, Exception e)
    {
        if (CanFallBack(sniffedExt))
        {
            Trace.TraceWarning($"Analysis: libvips {what} '{path}', trying the ffmpeg fallback: {e.Message}");
        }
    }

    /// <summary>
    /// The ffmpeg image decode fallback (spec §7.5) for a file libvips cannot open, whose loader does not match, or whose
    /// pixels libvips cannot decode, when its sniffed type is one of <see cref="FfmpegImageDecoder.FallbackExts"/>; anything
    /// else is <see cref="DecodeState.Unsupported"/>. Over the pixel limit or the gate's budget the file keeps its size and
    /// gets no hashes, as on the libvips path; the pixel hash follows <see cref="DecodedFrame.ComputePixelHash"/>, with the
    /// ICC profile libvips read from the header when it could (<paramref name="header"/> is libvips' header when it read
    /// one and the loader matched); the pHash and the <c>t256</c> come from one shrink of the decoded frame, carrying that
    /// profile. When ffprobe cannot read the file, the size libvips' header gave is kept.
    /// </summary>
    private async Task<ImageAnalysis> FallbackOrUnsupportedAsync(string path, string sniffedExt, ImageHeader? header, AnalysisLimits limits,
        CancellationToken ct)
    {
        if (!CanFallBack(sniffedExt))
        {
            return new ImageAnalysis(null, null, null, null, null, null, false, DecodeState.Unsupported);
        }

        byte[]? icc = null;
        if (header is not null)
        {
            using var _ = marker.Enter(path);
            icc = ImageProbe.ReadIcc(path);
        }

        var r = await ImageReads.FallbackReadAsync(fallback!, path, sniffedExt, icc, limits.PixelLimit, gate, marker, frame =>
        {
            using var thumb = frame.ThumbnailImage(ThumbSpec.SmallSide, height: ThumbSpec.SmallSide, size: Enums.Size.Down,
                failOn: Enums.FailOn.Error);
            using var inMemory = thumb.CopyMemory();
            return SmallRead.From(inMemory, EncodeThumb, path);
        }, PixelHashOf, ct).ConfigureAwait(false);
        if (r.Info is not { } info)
        {
            return new ImageAnalysis(header?.Width, header?.Height, header?.Frames, null, null, null, false, DecodeState.Unsupported);
        }

        var (w, h, frames) = (info.Width, info.Height, info.FrameCount);
        switch (r.Status)
        {
            case ImageReads.FallbackStatus.NotRead:
                return new ImageAnalysis(w, h, frames, null, null, null, false, DecodeState.Ok);
            case ImageReads.FallbackStatus.Read when r.Value is { } small:
                var pixel = r.PixelHash;
                return new ImageAnalysis(w, h, frames, pixel, pixel is null ? null : r.DecoderId, small.PHash?.Hash,
                    small.PHash is { } p && p.Detail < limits.LowDetailFloor, DecodeState.Ok, Thumb: small.Thumb);
            default:
                return new ImageAnalysis(w, h, frames, null, null, null, false, DecodeState.Unsupported);
        }
    }

    /// <summary>Longest side of the frame the video pHash is taken from (ffmpeg scales it down, never up).</summary>
    internal const int VideoFrameSide = 1024;

    /// <summary>
    /// Video analysis (spec §5 step 4, §7.2): ffprobe, then the automatic frame as PNG from ffmpeg, then the pHash and the
    /// <c>t256</c> from that frame (<see cref="ImageReads.DecodeFrameAsync{T}"/>: inside the marker, under the gate). ffprobe and
    /// ffmpeg run out of process, so they hold no marker; the frame grab holds a gate lease for ffmpeg's canvases, released
    /// before the decode. A video over the pixel limit, or whose canvases are over the gate's budget, gets no frame and is
    /// stored <see cref="DecodeState.Ok"/> without pHash or <c>t256</c>, as such an image is. No video gets a pixel hash. When
    /// the probe or the frame fails, the video is <see cref="DecodeState.Unsupported"/>, keeping what the probe learned.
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
        // Too large to take a frame of: stored like an image over the limit, without a thumbnail.
        if (FfmpegMemory.GrabBytes(info.Width, info.Height, limits.PixelLimit, gate.BudgetBytes) is not { } grabBytes)
        {
            return unsupported with { State = DecodeState.Ok };
        }

        byte[]? png;
        using (await gate.EnterAsync(grabBytes, ct).ConfigureAwait(false))
        {
            png = await video.GrabFramePngAsync(path, VideoFrames.AutomaticFrameMs(info.DurationMs), VideoFrameSide, ct).ConfigureAwait(false);
        }

        if (png is null)
        {
            return unsupported;
        }

        ct.ThrowIfCancellationRequested();
        try
        {
            var small = await ImageReads.DecodeFrameAsync(png, path, gate, marker, frame =>
            {
                using var thumb = frame.ThumbnailImage(ThumbSpec.SmallSide, height: ThumbSpec.SmallSide, size: Enums.Size.Down,
                    failOn: Enums.FailOn.Error);
                using var inMemory = thumb.CopyMemory();
                return SmallRead.From(inMemory, EncodeThumb, path);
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

    /// <summary>
    /// Starts the process' SVG font warm-up (<see cref="SvgFontWarmUp"/>) with this analyzer's gate and render slots, if no
    /// SVG render has started it yet, and completes when it is done or past its cap (ts-ahp.31). For the App to call in the
    /// background at library open, so the first imported SVG with text does not wait for the font cache. Cancelling stops the
    /// wait, not the warm-up. Nothing to do while <see cref="VipsSetup.SvgRendering"/> is off.
    /// </summary>
    public Task WarmUpSvgFontsAsync(CancellationToken ct) =>
        VipsSetup.SvgRendering ? SvgWarmUp.WhenReady(gate, SvgSlots).WaitAsync(ct) : Task.CompletedTask;

    /// <summary>
    /// Vector analysis (spec §7.6): once it has a render slot, an SVG of at most <see cref="SvgRenderer.MaxBytes"/> is read
    /// into memory, pre-scanned (<see cref="SvgPreScan"/>) and rendered once, longest side <see cref="SvgRenderer.RenderSide"/>
    /// px on white, under the gate and inside the marker (<see cref="SvgRenderer.RenderGuardedAsync{T}(Func{byte[]?}, string, DecodeMemoryGate, IDecodeMarker, SemaphoreSlim, TimeSpan, SvgScanLimits, SvgFontWarmUp, Func{SvgRenderer.SvgRendering, T?}, CancellationToken)"/>);
    /// the pHash (low-detail rule) and the <c>t256</c> come from one shrink of that render. No pixel hash. The size is the
    /// SVG's own (libvips' header at scale 1: its width and height, else its viewBox, else the extent of what it draws). Too
    /// big, refused by the pre-scan, broken, over the gate's budget or not rendered within the timeout (abandoned):
    /// <see cref="DecodeState.Unsupported"/>. No render slot free within the timeout: unsupported with
    /// <see cref="ImageAnalysis.Busy"/>, to be analysed again later.
    /// <para>Before all that, the first call in a process may wait for the font warm-up (<see cref="SvgFontWarmUp"/>, up to its
    /// <see cref="SvgFontWarmUp.Cap"/>) before its render clock (slot wait and timeout) starts; the caller keeps whatever it
    /// holds meanwhile (the import pipeline: a CPU-gate slot). The App starts the warm-up at library open
    /// (<see cref="WarmUpSvgFontsAsync"/>), so imports do not stall on it.</para>
    /// </summary>
    public async Task<ImageAnalysis> AnalyzeVectorAsync(string path, AnalysisLimits limits, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var unsupported = new ImageAnalysis(null, null, null, null, null, null, false, DecodeState.Unsupported);
        if (!VipsSetup.SvgRendering)
        {
            return unsupported;
        }

        try
        {
            var r = await SvgRenderer.RenderGuardedAsync(() => SvgRenderer.ReadCapped(path), path, gate, marker, SvgSlots, SvgTimeout,
                SvgLimits with { MaxImagePixels = limits.PixelLimit }, SvgWarmUp, rendering =>
            {
                using var thumb = rendering.Image.ThumbnailImage(ThumbSpec.SmallSide, height: ThumbSpec.SmallSide, size: Enums.Size.Down,
                    failOn: Enums.FailOn.Error);
                using var inMemory = thumb.CopyMemory();
                var small = SmallRead.From(inMemory, EncodeThumb, path);
                return new ImageAnalysis(rendering.Width, rendering.Height, 1, null, null, small.PHash?.Hash,
                    small.PHash is { } p && p.Detail < limits.LowDetailFloor, DecodeState.Ok, Thumb: small.Thumb);
            }, ct).ConfigureAwait(false);
            return r.Value ?? unsupported with { Busy = r.Busy };
        }
        catch (VipsException)
        {
            return unsupported;
        }
    }

    /// <summary>
    /// The pHash and the <c>t256</c>, both from one small rendition already in memory. A <c>t256</c> that fails to encode
    /// is left out (and traced) on its own: the pHash, and the pixel hash read before it, stay; the thumbnail service
    /// renders the missing <c>t256</c> when it is asked for.
    /// </summary>
    private sealed record SmallRead(PHashResult? PHash, EncodedThumb? Thumb)
    {
        public static SmallRead From(Image small, Func<Image, EncodedThumb> encode, string path)
        {
            var phash = PHashReader.FromThumbnail(small);
            try
            {
                return new(phash, encode(small));
            }
            catch (VipsException e)
            {
                Trace.TraceWarning($"Analysis: '{path}' gets no t256, its encode failed: {e.Message}");
                return new(phash, null);
            }
        }
    }
}
