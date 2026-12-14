using System.Diagnostics;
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
/// estimated peak (<see cref="ImageReads.DecodePeakBytes"/>), held across the pixel-hash and small reads and released before
/// returning. A decode whose estimate is over the gate's whole budget does not run: the image gets no pixel hash, no
/// pHash and no <c>t256</c>, as over the pixel limit (<see cref="ImageReads.ImageReadPlan"/>). Over the pixel limit there is no
/// pixel hash, and the pHash and <c>t256</c> come only from a shrink-on-load read that does not hold the full-size image:
/// a baseline JPEG (libjpeg scales while decoding) or WebP (it holds one RGBA canvas of at most 16383 x 16383, which the
/// estimate counts).</para>
/// </summary>
public sealed class MediaAnalyzer(DecodeMemoryGate gate, IDecodeMarker marker, IVideoProbe? video = null) : IMediaAnalyzer
{
    /// <summary>Test seam: encodes the <c>t256</c> (<see cref="ThumbnailEncoder.Encode"/>).</summary>
    internal Func<Image, EncodedThumb> EncodeThumb { get; init; } = ThumbnailEncoder.Encode;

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
        var (read, peak) = ImageReads.ImageReadPlan.Plan(header, limits.PixelLimit, gate.BudgetBytes);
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
                using var thumb = ImageReads.ShrinkRead(path, ThumbSpec.SmallSide);
                small = thumb is null ? null : SmallRead.From(thumb, EncodeThumb, path);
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
    /// <c>t256</c> from that frame (<see cref="ImageReads.DecodeFrameAsync{T}"/>: inside the marker, under the gate). ffprobe and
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
