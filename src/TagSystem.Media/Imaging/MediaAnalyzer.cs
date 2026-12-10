using NetVips;
using TagSystem.Core.Import;

namespace TagSystem.Media.Imaging;

/// <summary>
/// Image analysis facade (spec §5 step 4): header probe, loader check, pixel hash, pHash. The decode marker is held
/// for the whole call because the probe already parses untrusted bytes in native code. Libvips and header errors
/// become <see cref="DecodeState.Unsupported"/>; cancellation propagates.
/// </summary>
public sealed class MediaAnalyzer(DecodeMemoryGate gate, IDecodeMarker marker) : IMediaAnalyzer
{
    public async Task<ImageAnalysis> AnalyzeImageAsync(string path, string sniffedExt, AnalysisLimits limits, CancellationToken ct)
    {
        using var _ = marker.Enter(path);
        ImageHeader header;
        try
        {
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

        var framePixels = (long)header.Width * header.Height;
        // Over a limit the pixel hash is skipped without decoding, so there is nothing for the gate to bound.
        var willDecode = framePixels <= limits.PixelLimit && framePixels * header.Frames <= limits.AnimationWorkCap;
        IDisposable? lease = null;
        try
        {
            if (header.Orientation != 1 && willDecode)
            {
                lease = await gate.EnterAsync(FrameBytes(header), ct);
            }

            var pixel = PixelHashReader.Compute(path, header, limits.PixelLimit, limits.AnimationWorkCap);
            lease?.Dispose();
            lease = null;

            // Over the pixel limit only formats libvips shrinks on load can still be thumbnailed cheaply.
            var canShrinkOnLoad = header.Loader.StartsWith("jpegload", StringComparison.Ordinal)
                || header.Loader.StartsWith("webpload", StringComparison.Ordinal);
            var phash = framePixels <= limits.PixelLimit || canShrinkOnLoad ? PHashReader.Compute(path) : null;
            return new ImageAnalysis(header.Width, header.Height, header.Frames, pixel,
                pixel is null ? null : PixelHashReader.DecoderId(header.Loader),
                phash?.Hash, phash is { } p && p.Detail < limits.LowDetailFloor, DecodeState.Ok);
        }
        catch (Exception e) when (e is VipsException or InvalidDataException)
        {
            return new ImageAnalysis(header.Width, header.Height, header.Frames, null, null, null, false, DecodeState.Unsupported);
        }
        finally
        {
            lease?.Dispose();
        }
    }

    /// <summary>Bytes one decoded frame needs (width * height * bands * bytes per sample), saturating at long.MaxValue.</summary>
    private static long FrameBytes(ImageHeader h)
    {
        var bytes = (Int128)h.Width * h.Height * h.Bands * (h.BitDepth / 8);
        return bytes > long.MaxValue ? long.MaxValue : Math.Max(1, (long)bytes);
    }
}
