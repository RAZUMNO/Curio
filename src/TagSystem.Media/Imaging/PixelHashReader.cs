using NetVips;
using TagSystem.Core.Hashing;

namespace TagSystem.Media.Imaging;

/// <summary>
/// Decodes an image (all frames) in 64-row strips and feeds the pixel hash (spec §6.1, ST-M1-5).
/// Errors from libvips (truncated or corrupt files) surface as <see cref="VipsException"/> or
/// <see cref="InvalidDataException"/> for the caller to classify. Orientation 2-8 needs the whole frame in
/// memory (random access): callers take a <see cref="DecodeMemoryGate"/> lease of about
/// width x height x bands x bytes first. Animations ignore EXIF orientation (autorot would rotate the stacked
/// frame strip as one image).
/// </summary>
public static class PixelHashReader
{
    private const int StripRows = 64;

    public static string DecoderId(string loader) => $"libvips/{VipsSetup.LibvipsVersion}/{loader}";

    public static bool IsLossyLoader(string loader) =>
        loader.StartsWith("jpegload", StringComparison.Ordinal) || loader.StartsWith("heifload", StringComparison.Ordinal) ||
        loader.StartsWith("jxlload", StringComparison.Ordinal) || loader.StartsWith("webpload", StringComparison.Ordinal);

    /// <summary>Null when the frame exceeds <paramref name="pixelLimitPerFrame"/> or the total exceeds <paramref name="animationWorkCap"/>.</summary>
    public static Hash256? Compute(string path, ImageHeader header, long pixelLimitPerFrame, long animationWorkCap)
    {
        if (!BitConverter.IsLittleEndian)
        {
            throw new PlatformNotSupportedException("The pixel hash requires a little-endian platform.");
        }

        var framePixels = (long)header.Width * header.Height;
        if (framePixels > pixelLimitPerFrame || framePixels * header.Frames > animationWorkCap)
        {
            return null;
        }

        VipsSetup.EnsureInitialized();
        var rotate = !header.IsAnimated && header.Orientation != 1;
        var access = rotate ? Enums.Access.Random : Enums.Access.Sequential;
        using var loaded = header.IsAnimated
            ? Image.NewFromFile(path, access: access, failOn: Enums.FailOn.Error, kwargs: new VOption { { "n", -1 } })
            : Image.NewFromFile(path, access: access, failOn: Enums.FailOn.Error);
        var icc = loaded.Contains("icc-profile-data") ? (byte[])loaded.Get("icc-profile-data") : [];

        using var oriented = rotate ? loaded.Autorot() : loaded.Copy();
        using var normalized = Normalize(oriented);
        var hasAlpha = normalized.HasAlpha();
        var colourBands = normalized.Bands - (hasAlpha ? 1 : 0);
        if (colourBands is not (3 or 4))
        {
            throw new InvalidDataException($"Unsupported band layout: {normalized.Bands} bands.");
        }

        var depth = normalized.Format == Enums.BandFormat.Ushort ? 16 : 8;
        var frameHeight = header.IsAnimated ? normalized.Height / header.Frames : normalized.Height;

        using var hasher = new PixelHasher(normalized.Width, frameHeight, header.Frames, header.DelaysMs, depth, colourBands, hasAlpha);
        using var region = Region.New(normalized);
        for (var y = 0; y < normalized.Height; y += StripRows)
        {
            var rows = Math.Min(StripRows, normalized.Height - y);
            hasher.AppendRows(region.Fetch(0, y, normalized.Width, rows));
        }

        return hasher.Finish(icc);
    }

    private static Image Normalize(Image img)
    {
        var colourBands = img.Bands - (img.HasAlpha() ? 1 : 0);
        var cast = img.Format is Enums.BandFormat.Uchar or Enums.BandFormat.Ushort
            ? img.Copy()
            : img.Cast(Enums.BandFormat.Ushort);   // float/HDR/signed → ushort, deterministic
        if (colourBands >= 3 || cast.Interpretation == Enums.Interpretation.Cmyk)
        {
            return cast;
        }

        using (cast)
        {
            return cast.Colourspace(cast.Format == Enums.BandFormat.Ushort ? Enums.Interpretation.Rgb16 : Enums.Interpretation.Srgb);
        }
    }
}
