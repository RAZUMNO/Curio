using NetVips;
using TagSystem.Core.Import;

namespace TagSystem.Media.Imaging;

/// <summary>
/// Image analysis facade (spec §5 step 4): header probe, loader check, pixel hash, pHash. The decode marker is held
/// only while native code parses the file (the probe, then the two hash decodes), never while waiting for the memory
/// gate, so a file queued behind a crashing decode is not quarantined with it. Libvips and header errors become
/// <see cref="DecodeState.Unsupported"/>; cancellation propagates and is checked between the native steps.
/// <para>Memory (spec §5 step 3, §9.3): over the pixel limit nothing decodes a whole frame. There is no pixel hash, and
/// a pHash only from a shrink-on-load read whose memory stays bounded: a baseline JPEG, or WebP (whose format caps a
/// frame at 16383 x 16383). Every decode that holds a whole frame (<see cref="PixelHashReader.DecodeStreams"/> false)
/// first takes one <see cref="DecodeMemoryGate"/> lease weighted by the header's frame size, held across the
/// pixel-hash and pHash reads and released before returning. A frame heavier than the gate's whole budget waits until
/// the gate is empty and then runs alone, so it never waits forever.</para>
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
        // The pixel hash decodes nothing over the pixel limit; the pHash read is the only decode that may still run there.
        var readPHash = (long)header.Width * header.Height <= limits.PixelLimit || ShrinksOnLoadBounded(header);
        IDisposable? lease = null;
        try
        {
            if (readPHash && !PixelHashReader.DecodeStreams(header))
            {
                lease = await gate.EnterAsync(FrameBytes(header), ct);
            }

            TagSystem.Core.Hashing.Hash256? pixel;
            PHashResult? phash;
            using (marker.Enter(path))
            {
                pixel = PixelHashReader.Compute(path, header, limits.PixelLimit, limits.AnimationWorkCap);
                ct.ThrowIfCancellationRequested();
                phash = readPHash ? PHashReader.Compute(path) : null;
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

    /// <summary>
    /// Shrink-on-load keeps memory bounded whatever the claimed size: a baseline JPEG (libjpeg scales while decoding), or
    /// WebP (at most 16383 x 16383). A progressive JPEG buffers every coefficient of the full-size image, so it is not.
    /// </summary>
    private static bool ShrinksOnLoadBounded(ImageHeader h) =>
        (h.Loader.StartsWith("jpegload", StringComparison.Ordinal) && !h.Interlaced) || h.Loader.StartsWith("webpload", StringComparison.Ordinal);

    /// <summary>Bytes one decoded frame needs (width * height * bands * bytes per sample), saturating at long.MaxValue.</summary>
    private static long FrameBytes(ImageHeader h)
    {
        var bytes = (Int128)h.Width * h.Height * h.Bands * (h.BitDepth / 8);
        return bytes > long.MaxValue ? long.MaxValue : Math.Max(1, (long)bytes);
    }
}
