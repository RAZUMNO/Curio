using NetVips;

namespace TagSystem.Media.Imaging;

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
/// <para><see cref="Interlaced"/>: the loader reported a progressive or other multi-scan JPEG, or an interlaced PNG
/// (libvips <c>interlaced</c> or <c>jpeg-multiscan</c>). Such a file cannot be decoded top to bottom: its decoder holds
/// the whole image (see <see cref="MediaAnalyzer.DecodePeakBytes"/>).</para>
/// </summary>
public sealed record ImageHeader(
    int Width, int Height, int Frames, int[] DelaysMs, int Orientation, string Loader, int BitDepth, bool IsAnimated, int PageCount, int Bands,
    bool Interlaced);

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
            interlaced);
    }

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
