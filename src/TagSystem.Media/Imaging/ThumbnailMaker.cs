using NetVips;
using TagSystem.Core.Import;
using TagSystem.Core.Library;
using TagSystem.Core.Thumbs;

namespace TagSystem.Media.Imaging;

/// <summary>
/// Renders thumbnails of stored files at any size (spec §7.1: <c>t256</c> when the analysis made none, <c>t768</c>, "Make
/// a thumbnail"), fit within <c>maxSide</c> x <c>maxSide</c>, never upscaled, orientation applied, encoded by
/// <see cref="ThumbnailEncoder"/>. Null whenever the file cannot be rendered; only cancellation throws.
/// <para>Images follow the analysis' rules (<see cref="MediaAnalyzer"/>): the header probe inside the marker, the loader
/// must match the sniffed type, <see cref="MediaAnalyzer.ImageReadPlan"/> decides whether the read may run (pixel limit,
/// bounded shrink-on-load, gate budget) and weighs its gate lease, 8 or 16-bit unsigned samples only, and the decode runs
/// inside the marker without holding it while waiting for the gate. An animation shows the frame on screen at
/// <c>atMs</c> (<see cref="FrameAt"/>). A video's frame at <c>atMs</c> (or <see cref="VideoFrames.AutomaticFrameMs"/>)
/// comes from ffmpeg as PNG and is decoded like the analysis' frame (<see cref="MediaAnalyzer.DecodeFrameAsync{T}"/>).
/// Vectors render nothing yet (plan Task 6).</para>
/// </summary>
public sealed class ThumbnailMaker : IThumbnailMaker
{
    private static readonly long DefaultPixelLimit = new LibrarySettings().PixelLimit;

    private readonly DecodeMemoryGate _gate;
    private readonly IDecodeMarker _marker;
    private readonly IVideoProbe? _video;
    private readonly Func<long> _pixelLimit;

    /// <param name="fallback">The ffmpeg image decode fallback; plan Task 5 types and uses it. Ignored until then.</param>
    /// <param name="pixelLimit">The library's current pixel limit (<see cref="LibrarySettings.PixelLimit"/>), read for every
    /// image; the default limit when null.</param>
    public ThumbnailMaker(DecodeMemoryGate gate, IDecodeMarker marker, IVideoProbe? video = null, object? fallback = null,
        Func<long>? pixelLimit = null)
    {
        _ = fallback;
        _gate = gate;
        _marker = marker;
        _video = video;
        _pixelLimit = pixelLimit ?? (() => DefaultPixelLimit);
    }

    public async Task<EncodedThumb?> MakeAsync(string path, FileType type, int maxSide, long? atMs, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSide);
        ct.ThrowIfCancellationRequested();
        return type.Kind switch
        {
            MediaKind.Image => await MakeImageAsync(path, type.Ext, maxSide, atMs, ct).ConfigureAwait(false),
            MediaKind.Video => await MakeVideoAsync(path, maxSide, atMs, ct).ConfigureAwait(false),
            _ => null,
        };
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
            return null;
        }

        if (!VipsSetup.LoaderMatches(ext, header.Loader))
        {
            return null;
        }

        var (read, peak) = MediaAnalyzer.ImageReadPlan.Plan(header, _pixelLimit(), _gate.BudgetBytes);
        if (!read)
        {
            return null;
        }

        var page = header.IsAnimated ? FrameAt(header.DelaysMs, atMs) : 0;
        ct.ThrowIfCancellationRequested();
        using var lease = await _gate.EnterAsync(peak, ct).ConfigureAwait(false);
        try
        {
            using (_marker.Enter(path))
            {
                using var small = ShrinkRead(path, maxSide, page);
                return small is null ? null : ThumbnailEncoder.Encode(small);
            }
        }
        catch (Exception e) when (e is VipsException or InvalidDataException)
        {
            return null;
        }
    }

    private async Task<EncodedThumb?> MakeVideoAsync(string path, int maxSide, long? atMs, CancellationToken ct)
    {
        if (_video is null)
        {
            return null;
        }

        long at;
        if (atMs is { } chosen)
        {
            at = chosen;
        }
        else if (await _video.ProbeAsync(path, ct).ConfigureAwait(false) is { } info)
        {
            at = VideoFrames.AutomaticFrameMs(info.DurationMs);
        }
        else
        {
            return null;
        }

        if (await _video.GrabFramePngAsync(path, at, maxSide, ct).ConfigureAwait(false) is not { } png)
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();
        try
        {
            return await MediaAnalyzer.DecodeFrameAsync(png, path, _gate, _marker, frame =>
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
    /// The frame of an animation on screen at <paramref name="atMs"/>: the first whose cumulative delay ends after it; the
    /// first frame for a null or non-positive time, the last past the end.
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
            end += Math.Max(0, delaysMs[i]);
            if (end > at)
            {
                return i;
            }
        }

        return delaysMs.Length - 1;
    }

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
}
