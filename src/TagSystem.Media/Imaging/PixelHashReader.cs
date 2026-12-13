using NetVips;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;

namespace TagSystem.Media.Imaging;

/// <summary>
/// Decodes an image and feeds the pixel hash (spec §6.1, ST-M1-5): every frame of an animation, or the one page of a
/// still (see <see cref="ImageHeader"/>), after EXIF orientation.
/// <para>Only these decodes get a pixel hash: 8 or 16-bit unsigned samples, no libvips coding, and sRGB / RGB16,
/// B_W / Grey16 (expanded to RGB) or CMYK, each with at most one alpha band. Anything else (float, signed or 32-bit
/// samples; Lab, XYZ, scRGB or other colour spaces; extra channels) returns null, as do frames over the pixel limit
/// and animations over the work cap. A still with more than one page (<see cref="ImageHeader.PageCount"/> &gt; 1:
/// multi-page TIFF, multi-image HEIF/AVIF) or an APNG (<see cref="ImageHeader.MayBeApng"/>; libvips decodes only its
/// default image) returns null without decoding: a hash of its first page or frame alone would make files that differ
/// only on a later one the same pixels.</para>
/// <para>Memory: the hash reads rows top to bottom (sequential access) in fetches of at most 64 rows and 1 MiB; a row
/// wider than 1 MiB is fetched in pieces, left to right. A fetch copies its pixels into a new managed array, so this
/// bounds what the hash itself holds whatever the width. The decoder holds more: libvips' line caches (about a thousand
/// rows of the full width) and, for every decode but a baseline JPEG or a non-interlaced PNG at orientation 1, up to a
/// whole frame or several (a still with an EXIF rotation loads for random access; an animation copies one frame to
/// memory and rotates it). Callers first take a <see cref="DecodeMemoryGate"/> lease for the estimate
/// (<see cref="MediaAnalyzer.DecodePeakBytes"/>).</para>
/// <para>Errors: corrupt or truncated files surface as <see cref="VipsException"/> (libvips fail-on error); a header
/// that does not match the reopened file as <see cref="InvalidDataException"/>; an inconsistent header as
/// <see cref="ArgumentException"/>. Exception: libvips' GIF decoder (nsgif) does not report truncation. A frame cut
/// short decodes partly blank and a frame whose header is missing is dropped, so a cut-off GIF hashes as whatever
/// decodes.</para>
/// </summary>
public static class PixelHashReader
{
    private const int StripRows = 64;

    /// <summary>Most bytes one fetch copies out of libvips (into a new managed array), whatever the image's width.</summary>
    private const int FetchBytes = 1 << 20;

    /// <summary>Test seam: called on the computing thread with the width and row count of every piece fetched for the hash.</summary>
    [ThreadStatic] internal static Action<int, int>? FetchObserver;

    public static string DecoderId(string loader) => $"libvips/{VipsSetup.LibvipsVersion}/{loader}";

    /// <summary>Loaders whose output may change between decoder versions; the rule lives in <see cref="DecoderIds.IsLossyLoader"/>.</summary>
    public static bool IsLossyLoader(string loader) => DecoderIds.IsLossyLoader(loader);

    /// <summary>Pixels per frame and frames * pixels within the limits.</summary>
    private static bool IsWithinLimits(ImageHeader header, long pixelLimitPerFrame, long animationWorkCap)
    {
        var framePixels = (long)header.Width * header.Height;
        return framePixels <= pixelLimitPerFrame && framePixels * header.Frames <= animationWorkCap;
    }

    /// <summary>A still with several pages, or an APNG read as its default image: it has no pixel hash (see the summary).</summary>
    private static bool IsMultiPageStill(ImageHeader header) => !header.IsAnimated && (header.PageCount > 1 || header.MayBeApng);

    /// <summary>Null when the decode is not hashable (see the summary) or over a limit.</summary>
    public static Hash256? Compute(string path, ImageHeader header, long pixelLimitPerFrame, long animationWorkCap)
    {
        if (!BitConverter.IsLittleEndian)
        {
            throw new PlatformNotSupportedException("The pixel hash requires a little-endian platform.");
        }

        Validate(header);
        if (!IsWithinLimits(header, pixelLimitPerFrame, animationWorkCap) || IsMultiPageStill(header))
        {
            return null;
        }

        VipsSetup.EnsureInitialized();
        var rotate = header.Orientation != 1;
        var access = rotate && !header.IsAnimated ? Enums.Access.Random : Enums.Access.Sequential;
        using var loaded = header.IsAnimated
            ? Image.NewFromFile(path, access: access, failOn: Enums.FailOn.Error, kwargs: new VOption { { "n", -1 } })
            : Image.NewFromFile(path, access: access, failOn: Enums.FailOn.Error);
        CheckMatches(loaded, header);
        if (Layout(loaded) is not var (colourBands, hasAlpha))
        {
            return null;
        }

        var icc = loaded.Contains("icc-profile-data") ? (byte[])loaded.Get("icc-profile-data") : [];
        var depth = loaded.Format == Enums.BandFormat.Ushort ? 16 : 8;
        var turned = header.Orientation >= 5;   // 5-8 swap width and height
        var frameWidth = turned ? header.Height : header.Width;
        var frameHeight = turned ? header.Width : header.Height;
        using var hasher = new PixelHasher(frameWidth, frameHeight, header.Frames, header.DelaysMs, depth, colourBands, hasAlpha);
        if (header.IsAnimated && rotate)
        {
            // Autorot on the stacked frames would rotate the whole strip: rotate each frame on its own, in file order.
            for (var i = 0; i < header.Frames; i++)
            {
                using var frame = loaded.Crop(0, i * header.Height, header.Width, header.Height);
                using var inMemory = frame.CopyMemory();
                using var oriented = inMemory.Autorot();
                Feed(hasher, oriented, frameWidth, frameHeight);
            }
        }
        else
        {
            using var oriented = rotate ? loaded.Autorot() : loaded.Copy();
            Feed(hasher, oriented, frameWidth, frameHeight * header.Frames);
        }

        return hasher.Finish(icc);
    }

    private static void Validate(ImageHeader header)
    {
        if (header.Width <= 0 || header.Height <= 0 || header.Frames <= 0)
        {
            throw new ArgumentException("Header dimensions and frame count must be positive.", nameof(header));
        }

        if (header.IsAnimated != header.Frames > 1 || header.DelaysMs.Length != (header.IsAnimated ? header.Frames : 0))
        {
            throw new ArgumentException("An animation has more than one frame and one delay per frame; a still has neither.", nameof(header));
        }

        if (header.Orientation is < 1 or > 8)
        {
            throw new ArgumentException("EXIF orientation must be 1-8.", nameof(header));
        }
    }

    /// <summary>The caller's header must still describe the file (it may have been probed from an earlier copy).</summary>
    private static void CheckMatches(Image loaded, ImageHeader header)
    {
        var loader = loaded.Contains("vips-loader") ? (string)loaded.Get("vips-loader") : "unknown";
        var orientation = loaded.Contains("orientation") ? (int)loaded.Get("orientation") : 1;
        if (loader != header.Loader || loaded.Width != header.Width || loaded.Height != (long)header.Height * header.Frames
            || orientation != header.Orientation)
        {
            throw new InvalidDataException(
                $"File no longer matches its header: {loader} {loaded.Width}x{loaded.Height} orientation {orientation}, expected " +
                $"{header.Loader} {header.Width}x{header.Height} x {header.Frames} frames orientation {header.Orientation}.");
        }
    }

    /// <summary>Colour bands and alpha after normalization, or null when the decode has no pixel hash.</summary>
    private static (int ColourBands, bool HasAlpha)? Layout(Image img)
    {
        if (img.Coding != Enums.Coding.None)
        {
            return null;
        }

        return (img.Format, img.Interpretation, img.Bands) switch
        {
            (Enums.BandFormat.Uchar, Enums.Interpretation.Srgb, 3 or 4) or
            (Enums.BandFormat.Ushort, Enums.Interpretation.Rgb16, 3 or 4) => (3, img.Bands == 4),
            (Enums.BandFormat.Uchar, Enums.Interpretation.Bw, 1 or 2) or
            (Enums.BandFormat.Ushort, Enums.Interpretation.Grey16, 1 or 2) => (3, img.Bands == 2),
            (Enums.BandFormat.Uchar or Enums.BandFormat.Ushort, Enums.Interpretation.Cmyk, 4 or 5) => (4, img.Bands == 5),
            _ => null,
        };
    }

    /// <summary>Normalizes (grey to RGB, spec §6.1) and streams the rows of <paramref name="oriented"/> into the hash.</summary>
    private static void Feed(PixelHasher hasher, Image oriented, int width, int height)
    {
        using var normalized = oriented.Interpretation switch
        {
            Enums.Interpretation.Bw => oriented.Colourspace(Enums.Interpretation.Srgb),
            Enums.Interpretation.Grey16 => oriented.Colourspace(Enums.Interpretation.Rgb16),
            _ => oriented.Copy(),
        };
        if (normalized.Width != width || normalized.Height != height)
        {
            throw new InvalidOperationException($"Oriented image is {normalized.Width}x{normalized.Height}, expected {width}x{height}.");
        }

        // Strips of whole rows within FetchBytes. A row wider than that is a strip of its own, fetched in pieces left to
        // right (pieceWidth < width only when stripRows is 1), so the hash still sees the samples in row-major order.
        var pixelBytes = normalized.Bands * (normalized.Format == Enums.BandFormat.Ushort ? 2 : 1);
        var stripRows = (int)Math.Clamp(FetchBytes / ((long)width * pixelBytes), 1, StripRows);
        var pieceWidth = Math.Min(width, FetchBytes / pixelBytes);
        using var region = Region.New(normalized);
        for (var y = 0; y < height; y += stripRows)
        {
            var rows = Math.Min(stripRows, height - y);
            for (var x = 0; x < width; x += pieceWidth)
            {
                var piece = Math.Min(pieceWidth, width - x);
                FetchObserver?.Invoke(piece, rows);
                hasher.AppendRows(region.Fetch(x, y, piece, rows));
            }
        }
    }
}
