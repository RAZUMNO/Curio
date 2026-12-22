using System.Buffers.Binary;
using NetVips;

namespace Curio.Media.Imaging;

/// <summary>
/// Header facts about an image, read without decoding pixels.
/// <para>An image is animated (<see cref="IsAnimated"/>) only when the loader reports frame delays and more than one
/// page (GIF, WebP and JXL animations). Then <see cref="Frames"/> is the page count and <see cref="DelaysMs"/> holds one
/// delay per frame. Everything else is a still: <see cref="Frames"/> 1, no delays. A multi-page file without delays
/// (multi-page TIFF, multi-image HEIF/AVIF) is described, and its pHash taken, by the page libvips opens by default
/// (the first page; for HEIF the primary image), and it gets no pixel hash (<see cref="PixelHashReader"/>).</para>
/// <para><see cref="Width"/> and <see cref="Height"/> are one frame (or that page) as stored, before EXIF
/// orientation. <see cref="PageCount"/> is the file's page count (<c>n-pages</c>, 1 when absent).</para>
/// <para><see cref="Bands"/> and <see cref="BitDepth"/> describe the decode before the pixel hash's normalization: the
/// raw band count and bits per sample (8, 16, 32, 64 or 128), so <c>Width * Height * Bands * BitDepth / 8</c> is the
/// memory one decoded frame needs (a unit of the <see cref="DecodeMemoryGate"/> weight). The pixel hash covers 8 and 16-bit
/// unsigned samples only; see <see cref="PixelHashReader"/> for which decodes get none.</para>
/// <para><see cref="MayBeApng"/>: a PNG with an <c>acTL</c> chunk before its first <c>IDAT</c> (an APNG), or one whose
/// chunks cannot be walked that far (<see cref="ImageProbe.MayBeApng"/>). libvips reads only an APNG's default image (one
/// page, not animated), so its other frames are not described here; such a PNG gets no pixel hash
/// (<see cref="PixelHashReader"/>).</para>
/// <para><see cref="Interlaced"/>: the loader reported a progressive or other multi-scan JPEG, or an interlaced PNG
/// (libvips <c>interlaced</c> or <c>jpeg-multiscan</c>). Such a file cannot be decoded top to bottom: its decoder holds
/// the whole image (see <see cref="ImageReads.DecodePeakBytes"/>).</para>
/// </summary>
public sealed record ImageHeader(
    int Width, int Height, int Frames, int[] DelaysMs, int Orientation, string Loader, int BitDepth, bool IsAnimated, int PageCount, int Bands,
    bool Interlaced, bool MayBeApng);

public static class ImageProbe
{
    /// <summary>
    /// Reads dimensions and metadata without touching pixels. Throws <see cref="VipsException"/> when libvips
    /// cannot open the file and <see cref="InvalidDataException"/> when the header is inconsistent.
    /// </summary>
    public static ImageHeader Read(string path)
    {
        VipsSetup.EnsureInitialized();
        using var img = Image.NewFromFile(path, access: Enums.Access.Sequential, failOn: Enums.FailOn.None);
        var pages = Math.Max(1, img.Contains("n-pages") ? (int)img.Get("n-pages") : 1);
        var animated = pages > 1 && img.Contains("delay");
        var delays = animated ? (int[])img.Get("delay") : [];
        if (animated && delays.Length != pages)
        {
            throw new InvalidDataException($"Animation has {pages} frames but {delays.Length} delays.");
        }

        var orientation = img.Contains("orientation") ? (int)img.Get("orientation") : 1;
        var loader = img.Contains("vips-loader") ? (string)img.Get("vips-loader") : "unknown";
        var interlaced = Flag(img, "interlaced") || Flag(img, "jpeg-multiscan");
        // The default load opens one page, so the image height is the frame (or first page) height.
        return new ImageHeader(
            img.Width, img.Height, animated ? pages : 1, delays, orientation, loader, BitsPerSample(img.Format), animated, pages, img.Bands,
            interlaced, loader.StartsWith("pngload", StringComparison.Ordinal) && MayBeApng(path));
    }

    /// <summary>
    /// The ICC profile in the header of <paramref name="path"/> as libvips reads it (no pixels decoded); null when there is
    /// none or libvips cannot open the file. A HEIC whose HEVC pictures libvips cannot decode still has its profile read
    /// here, for the ffmpeg fallback's pixel hash and thumbnails (<see cref="FfmpegImageDecoder"/>). The caller holds the decode marker.
    /// </summary>
    public static byte[]? ReadIcc(string path)
    {
        VipsSetup.EnsureInitialized();
        try
        {
            using var img = Image.NewFromFile(path, access: Enums.Access.Sequential, failOn: Enums.FailOn.None);
            return img.Contains("icc-profile-data") ? (byte[])img.Get("icc-profile-data") : null;
        }
        catch (VipsException)
        {
            return null;
        }
    }

    /// <summary>Most chunks looked at before the first IDAT; real files have a few dozen.</summary>
    private const int MaxChunksBeforeImage = 4096;

    /// <summary>
    /// True when the PNG at <paramref name="path"/> has an <c>acTL</c> chunk before its first <c>IDAT</c> (an APNG), or
    /// when the walk cannot reach that IDAT (cut short, a chunk length past the end of the file or over 2^31 - 1, not a
    /// PNG, more than <see cref="MaxChunksBeforeImage"/> chunks, or the file cannot be read), so an acTL cannot be ruled
    /// out. Never throws.
    /// </summary>
    internal static bool MayBeApng(string path) => WalkToImage(path).MayBe;

    /// <summary>
    /// The frame count an APNG's <c>acTL</c> claims, never more than the file could hold (each frame takes an fcTL chunk
    /// and data, over <see cref="LeastFrameBytes"/> bytes together). Null when <paramref name="path"/> is not an APNG that
    /// can be told: no acTL before the first IDAT, an acTL that is not 8 bytes, a count of 0 or over 2^31 - 1, or a chunk
    /// stream the walk cannot follow to the IDAT. Never throws.
    /// </summary>
    internal static int? ApngFrames(string path) => WalkToImage(path).Frames;

    private const int LeastFrameBytes = 38;

    /// <summary>Reads the 8-byte chunk headers (and acTL's data) up to the first IDAT, seeking over the rest, never past the end of the file.</summary>
    private static (bool MayBe, int? Frames) WalkToImage(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
            Span<byte> head = stackalloc byte[8];
            if (file.ReadAtLeast(head, 8, throwOnEndOfStream: false) < 8 || !head.SequenceEqual(PngSignature))
            {
                return (true, null);
            }

            var length = file.Length;
            var control = false;
            int? frames = null;
            for (long at = 8, n = 0; n < MaxChunksBeforeImage; n++)
            {
                file.Position = at;
                if (length - at < 12 || file.ReadAtLeast(head, 8, throwOnEndOfStream: false) < 8)
                {
                    return (true, null);   // no room left for a whole chunk before an IDAT
                }

                var type = head[4..];
                if (type.SequenceEqual("IDAT"u8)) return (control, frames);
                var dataLength = BinaryPrimitives.ReadUInt32BigEndian(head);
                var isControl = type.SequenceEqual("acTL"u8);
                if (dataLength > int.MaxValue || dataLength > length - at - 12)
                {
                    return (true, null);
                }

                if (isControl)
                {
                    control = true;
                    if (dataLength == 8 && file.ReadAtLeast(head, 8, throwOnEndOfStream: false) == 8
                        && BinaryPrimitives.ReadUInt32BigEndian(head) is > 0 and <= int.MaxValue and var claimed)
                    {
                        frames = (int)Math.Min(claimed, Math.Max(1, length / LeastFrameBytes));
                    }
                }

                at += 12 + dataLength;
            }

            return (true, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (true, null);
        }
    }

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static bool Flag(Image img, string name) => img.Contains(name) && (int)img.Get(name) != 0;

    private static int BitsPerSample(Enums.BandFormat format) => format switch
    {
        Enums.BandFormat.Uchar or Enums.BandFormat.Char => 8,
        Enums.BandFormat.Ushort or Enums.BandFormat.Short => 16,
        Enums.BandFormat.Uint or Enums.BandFormat.Int or Enums.BandFormat.Float => 32,
        Enums.BandFormat.Double or Enums.BandFormat.Complex => 64,
        Enums.BandFormat.Dpcomplex => 128,
        _ => throw new InvalidDataException($"Unknown band format {format}."),
    };
}
