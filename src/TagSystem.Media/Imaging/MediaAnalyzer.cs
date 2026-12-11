using NetVips;
using TagSystem.Core.Import;

namespace TagSystem.Media.Imaging;

/// <summary>
/// Image analysis facade (spec §5 step 4): header probe, loader check, pixel hash, pHash. The decode marker is held
/// only while native code parses the file (the probe, then the two hash decodes), never while waiting for the memory
/// gate, so a file queued behind a crashing decode is not quarantined with it. Libvips and header errors become
/// <see cref="DecodeState.Unsupported"/>; cancellation propagates and is checked between the native steps.
/// </summary>
public sealed class MediaAnalyzer(DecodeMemoryGate gate, IDecodeMarker marker) : IMediaAnalyzer
{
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
        var framePixels = (long)header.Width * header.Height;
        // Over a limit the pixel hash is skipped without decoding, so there is nothing for the gate to bound.
        var willDecode = PixelHashReader.IsWithinLimits(header, limits.PixelLimit, limits.AnimationWorkCap);
        IDisposable? lease = null;
        try
        {
            if (header.Orientation != 1 && willDecode)
            {
                lease = await gate.EnterAsync(FrameBytes(header), ct);
            }

            TagSystem.Core.Hashing.Hash256? pixel;
            PHashResult? phash;
            using (marker.Enter(path))
            {
                pixel = PixelHashReader.Compute(path, header, limits.PixelLimit, limits.AnimationWorkCap);
                lease?.Dispose();
                lease = null;

                ct.ThrowIfCancellationRequested();
                // Over the pixel limit only formats libvips shrinks on load can still be thumbnailed cheaply.
                var canShrinkOnLoad = header.Loader.StartsWith("jpegload", StringComparison.Ordinal)
                    || header.Loader.StartsWith("webpload", StringComparison.Ordinal);
                phash = framePixels <= limits.PixelLimit || canShrinkOnLoad ? PHashReader.Compute(path) : null;
            }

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
