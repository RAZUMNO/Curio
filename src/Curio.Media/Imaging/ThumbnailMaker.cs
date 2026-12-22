using System.Diagnostics;
using NetVips;
using Curio.Core.Import;
using Curio.Core.Library;
using Curio.Core.Thumbs;
using Curio.Media.Video;

namespace Curio.Media.Imaging;

/// <summary>
/// Renders thumbnails of stored files at any size (spec §7.1: <c>t256</c> when the analysis made none, <c>t768</c>, "Make
/// a thumbnail"), fit within <c>maxSide</c> x <c>maxSide</c>, never upscaled, orientation applied, encoded by
/// <see cref="ThumbnailEncoder"/>. Null whenever the file cannot be rendered; only cancellation throws.
/// <para>Images follow the analysis' rules (<see cref="MediaAnalyzer"/>): the header probe inside the marker, the loader
/// must match the sniffed type, <see cref="ImageReads.ImageReadPlan"/> decides whether the read may run (pixel limit,
/// bounded shrink-on-load, gate budget) and weighs its gate lease, 8 or 16-bit unsigned samples only, and the decode runs
/// inside the marker without holding it while waiting for the gate. An animation shows the frame on screen at
/// <c>atMs</c> (<see cref="FrameAt"/>), or the last frame within the animation work cap when decoding up to that frame
/// would exceed it (<see cref="WithinWorkCap"/>). A video's frame at <c>atMs</c> (or <see cref="VideoFrames.AutomaticFrameMs"/>)
/// comes from ffmpeg as PNG and is decoded like the analysis' frame (<see cref="ImageReads.DecodeFrameAsync{T}"/>).
/// An SVG is rendered from memory as the analysis renders it (<see cref="SvgRenderer"/>: pre-scanned, longest side
/// <see cref="SvgRenderer.RenderSide"/> px on white, under the gate and inside the marker), then fit in <c>maxSide</c>; when no
/// render slot frees within the timeout there is no thumbnail now (null), and nothing remembers that, so the next request
/// renders it.
/// Files libvips cannot open or decode render through the ffmpeg fallback when one is given (<see cref="FallbackAsync"/>),
/// first frame only.</para>
/// </summary>
public sealed class ThumbnailMaker : IThumbnailMaker
{
    private static readonly LibrarySettings Defaults = new();

    private readonly DecodeMemoryGate _gate;
    private readonly IDecodeMarker _marker;
    private readonly IVideoProbe? _video;
    private readonly FfmpegImageDecoder? _fallback;
    private readonly Func<long> _pixelLimit;
    private readonly Func<long> _animationWorkCap;

    /// <summary>Test seam: the SVG render slots (<see cref="SvgRenderer.SharedSlots"/>).</summary>
    internal SemaphoreSlim SvgSlots { get; init; } = SvgRenderer.SharedSlots;

    /// <summary>Test seam: the font warm-up SVG renders wait for (<see cref="SvgFontWarmUp.Shared"/>).</summary>
    internal SvgFontWarmUp SvgWarmUp { get; init; } = SvgFontWarmUp.Shared;

    /// <summary>Test seam: how long an SVG render (and the wait for its slot) may take (<see cref="SvgRenderer.Timeout"/>).</summary>
    internal TimeSpan SvgTimeout { get; init; } = SvgRenderer.Timeout;

    /// <param name="fallback">The ffmpeg image decode fallback (<see cref="FfmpegImageDecoder"/>); none renders nothing for the
    /// files only it can decode.</param>
    /// <param name="pixelLimit">The library's current pixel limit (<see cref="LibrarySettings.PixelLimit"/>), read for every
    /// image; the default limit when null.</param>
    /// <param name="animationWorkCap">The library's current animation work cap (<see cref="LibrarySettings.AnimationWorkCap"/>),
    /// read for every animation; the default cap when null.</param>
    public ThumbnailMaker(DecodeMemoryGate gate, IDecodeMarker marker, IVideoProbe? video = null, FfmpegImageDecoder? fallback = null,
        Func<long>? pixelLimit = null, Func<long>? animationWorkCap = null)
    {
        _gate = gate;
        _marker = marker;
        _video = video;
        _fallback = fallback;
        _pixelLimit = pixelLimit ?? (() => Defaults.PixelLimit);
        _animationWorkCap = animationWorkCap ?? (() => Defaults.AnimationWorkCap);
    }

    public async Task<EncodedThumb?> MakeAsync(string path, FileType type, int maxSide, long? atMs, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSide);
        ct.ThrowIfCancellationRequested();
        return type.Kind switch
        {
            MediaKind.Image => await MakeImageAsync(path, type.Ext, maxSide, atMs, ct).ConfigureAwait(false),
            MediaKind.Video => await MakeVideoAsync(path, maxSide, atMs, exact: false, ct).ConfigureAwait(false),
            MediaKind.Vector => await MakeVectorAsync(path, maxSide, ct).ConfigureAwait(false),
            _ => null,
        };
    }

    public Task<EncodedThumb?> MakePreviewAsync(string path, FileType type, int maxSide, long atMs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSide);
        ct.ThrowIfCancellationRequested();
        return type.Kind == MediaKind.Video ? MakeVideoAsync(path, maxSide, atMs, exact: true, ct) : MakeAsync(path, type, maxSide, atMs, ct);
    }

    /// <summary>
    /// Only the header is read, inside the marker. The frames past the animation work cap are left out: <see cref="MakeAsync"/>
    /// would show an earlier one for them.
    /// </summary>
    public Task<IReadOnlyList<int>?> ReadFrameDelaysAsync(string path, FileType type, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(type);
        ct.ThrowIfCancellationRequested();
        if (type.Kind != MediaKind.Image) return Task.FromResult<IReadOnlyList<int>?>(null);
        ImageHeader header;
        try
        {
            using var _ = _marker.Enter(path);
            header = ImageProbe.Read(path);
        }
        catch (Exception e) when (e is VipsException or InvalidDataException)
        {
            Trace.TraceWarning($"Thumbnail: the frames of '{path}' cannot be read: {e.Message}");
            return Task.FromResult<IReadOnlyList<int>?>(null);
        }

        if (!header.IsAnimated || !VipsSetup.LoaderMatches(type.Ext, header.Loader))
        {
            return Task.FromResult<IReadOnlyList<int>?>(null);
        }

        var last = WithinWorkCap(header.DelaysMs.Length - 1, (long)header.Width * header.Height, _animationWorkCap());
        return Task.FromResult<IReadOnlyList<int>?>(header.DelaysMs[..(last + 1)]);
    }

    private async Task<EncodedThumb?> MakeImageAsync(string path, string ext, int maxSide, long? atMs, CancellationToken ct)
    {
        ImageHeader header;
        try
        {
            using var _ = _marker.Enter(path);
            header = ImageProbe.Read(path);
        }
        catch (Exception e) when (e is VipsException or InvalidDataException)
        {
            TraceFallback(path, ext, "cannot open it", e);
            return await FallbackAsync(path, ext, maxSide, headerRead: false, ct).ConfigureAwait(false);
        }

        if (!VipsSetup.LoaderMatches(ext, header.Loader))
        {
            return await FallbackAsync(path, ext, maxSide, headerRead: false, ct).ConfigureAwait(false);
        }

        var (read, peak) = ImageReads.ImageReadPlan.Plan(header, _pixelLimit(), _gate.BudgetBytes);
        if (!read)
        {
            return null;
        }

        var page = header.IsAnimated
            ? WithinWorkCap(FrameAt(header.DelaysMs, atMs), (long)header.Width * header.Height, _animationWorkCap())
            : 0;
        ct.ThrowIfCancellationRequested();
        using (await _gate.EnterAsync(peak, ct).ConfigureAwait(false))
        {
            try
            {
                using (_marker.Enter(path))
                {
                    using var small = ImageReads.ShrinkRead(path, maxSide, page);
                    return small is null ? null : ThumbnailEncoder.Encode(small);
                }
            }
            catch (Exception e) when (e is VipsException or InvalidDataException)
            {
                // libvips read the header but not the pixels (HEIC): the fallback may, once this lease is released.
                TraceFallback(path, ext, "read its header but cannot decode it", e);
            }
        }

        return await FallbackAsync(path, ext, maxSide, headerRead: true, ct).ConfigureAwait(false);
    }

    private bool CanFallBack(string ext) => _fallback is not null && FfmpegImageDecoder.FallbackExts.Contains(ext);

    /// <summary>Leaves the reason libvips failed in the trace when the fallback is tried, so a double failure keeps both.</summary>
    private void TraceFallback(string path, string ext, string what, Exception e)
    {
        if (CanFallBack(ext))
        {
            Trace.TraceWarning($"Thumbnail: libvips {what} '{path}', trying the ffmpeg fallback: {e.Message}");
        }
    }

    /// <summary>
    /// The ffmpeg image decode fallback, under the analysis' rules (<see cref="ImageReads.FallbackReadAsync{T}"/>): only for its
    /// <see cref="FfmpegImageDecoder.FallbackExts"/>, the first frame, nothing over the pixel limit or the gate's budget. When
    /// libvips read the header (<paramref name="headerRead"/>: HEIC), its ICC profile is read inside the marker, as the
    /// analysis does, so the thumbnail is converted to sRGB with it (spec §7.1).
    /// </summary>
    private async Task<EncodedThumb?> FallbackAsync(string path, string ext, int maxSide, bool headerRead, CancellationToken ct)
    {
        if (!CanFallBack(ext))
        {
            return null;
        }

        byte[]? icc = null;
        if (headerRead)
        {
            using var _ = _marker.Enter(path);
            icc = ImageProbe.ReadIcc(path);
        }

        var r = await ImageReads.FallbackReadAsync(_fallback!, path, ext, icc, _pixelLimit(), _gate, _marker, frame =>
        {
            using var fit = frame.ThumbnailImage(maxSide, height: maxSide, size: Enums.Size.Down, failOn: Enums.FailOn.Error);
            return ThumbnailEncoder.Encode(fit);
        }, null, ct).ConfigureAwait(false);
        return r.Value;
    }

    private async Task<EncodedThumb?> MakeVectorAsync(string path, int maxSide, CancellationToken ct)
    {
        if (!VipsSetup.SvgRendering)
        {
            return null;
        }

        try
        {
            var r = await SvgRenderer.RenderGuardedAsync(() => SvgRenderer.ReadCapped(path), path, _gate, _marker, SvgSlots, SvgTimeout,
                SvgScanLimits.Default, SvgWarmUp, rendering =>
                {
                    using var fit = rendering.Image.ThumbnailImage(maxSide, height: maxSide, size: Enums.Size.Down, failOn: Enums.FailOn.Error);
                    return ThumbnailEncoder.Encode(fit);
                }, ct).ConfigureAwait(false);
            return r.Value;   // busy: no thumbnail now; the caller stores nothing, so a later request renders it
        }
        catch (VipsException)
        {
            return null;
        }
    }

    private async Task<EncodedThumb?> MakeVideoAsync(string path, int maxSide, long? atMs, bool exact, CancellationToken ct)
    {
        if (_video is null)
        {
            return null;
        }

        long at;
        VideoInfo? probed = null;
        if (atMs is { } chosen)
        {
            at = chosen;
        }
        else if (await _video.ProbeAsync(path, ct).ConfigureAwait(false) is { } info)
        {
            at = VideoFrames.AutomaticFrameMs(info.DurationMs);
            probed = info;
        }
        else
        {
            return null;
        }

        // Weighed when the size is known (the automatic frame); a chosen time is bounded by ffmpeg's own pixel cap.
        long? weight = null;
        if (probed is not null)
        {
            weight = FfmpegMemory.GrabBytes(probed.Width, probed.Height, _pixelLimit(), _gate.BudgetBytes);
            if (weight is null)
            {
                return null;
            }
        }

        byte[]? grabbed;
        using (weight is { } bytes ? await _gate.EnterAsync(bytes, ct).ConfigureAwait(false) : null)
        {
            var grab = exact
                ? _video.GrabExactFramePngAsync(path, at, maxSide, ct)
                : _video.GrabFramePngAsync(path, at, maxSide, ct);
            grabbed = await grab.ConfigureAwait(false);
        }

        if (grabbed is not { } png)
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();
        try
        {
            return await ImageReads.DecodeFrameAsync(png, path, _gate, _marker, frame =>
            {
                using var fit = frame.ThumbnailImage(maxSide, height: maxSide, size: Enums.Size.Down, failOn: Enums.FailOn.Error);
                return ThumbnailEncoder.Encode(fit);
            }, ct).ConfigureAwait(false);
        }
        catch (VipsException)
        {
            return null;
        }
    }

    /// <summary>
    /// The frame of an animation on screen at <paramref name="atMs"/>: the first whose cumulative delay ends after it, each
    /// delay as browsers show it (<see cref="AnimationTiming.EffectiveDelayMs"/>); the first frame for a null or
    /// non-positive time, the last past the end.
    /// </summary>
    internal static int FrameAt(int[] delaysMs, long? atMs)
    {
        if (atMs is not { } at || at <= 0 || delaysMs.Length == 0)
        {
            return 0;
        }

        long end = 0;
        for (var i = 0; i < delaysMs.Length; i++)
        {
            end += AnimationTiming.EffectiveDelayMs(delaysMs[i]);
            if (end > at)
            {
                return i;
            }
        }

        return delaysMs.Length - 1;
    }

    /// <summary>
    /// Clamps <paramref name="page"/> to the animation work cap (spec §15): showing page N decodes frames 0 to N, so
    /// (N + 1) x <paramref name="framePixels"/> must stay within <paramref name="workCap"/>. Over it, the last page within
    /// the cap is shown instead; the first page always is (one frame is bounded by the pixel limit, as for a still).
    /// </summary>
    internal static int WithinWorkCap(int page, long framePixels, long workCap)
    {
        var last = Math.Max(0, workCap / Math.Max(1, framePixels) - 1);
        return (int)Math.Min(page, last);
    }
}
