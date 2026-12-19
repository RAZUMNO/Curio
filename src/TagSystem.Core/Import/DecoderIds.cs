namespace TagSystem.Core.Import;

/// <summary>
/// Pixel-hash decoder ids: <c>engine/version/loader</c>, e.g. <c>libvips/8.18.8/jpegload_source</c> (spec §6.1), or
/// <c>ffmpeg/9.1+65d3f1c0/hevc</c> for the ffmpeg image decode fallback (the version part is the FFmpeg release and its build
/// recipe's hash, the loader part ffprobe's <c>codec_name</c>).
/// </summary>
public static class DecoderIds
{
    /// <summary>The engine part of a libvips decoder id.</summary>
    public const string Libvips = "libvips";

    /// <summary>The engine part of an ffmpeg fallback decoder id.</summary>
    public const string Ffmpeg = "ffmpeg";

    /// <summary>Splits an id into its three parts; false (all three empty) unless it has exactly three non-empty parts.</summary>
    public static bool TryParse(string id, out string engine, out string version, out string loader)
    {
        ArgumentNullException.ThrowIfNull(id);
        engine = version = loader = "";
        var parts = id.Split('/');
        if (parts.Length != 3 || Array.Exists(parts, string.IsNullOrEmpty)) return false;
        (engine, version, loader) = (parts[0], parts[1], parts[2]);
        return true;
    }

    /// <summary>
    /// Loaders whose output may change between decoder versions, so their pixel hashes are recomputed (spec §6.1). All WebP
    /// counts as lossy (lossless WebP only costs a recompute). TIFF always counts as lossless, JPEG-compressed TIFF included:
    /// the loader name does not show the compression. Of the ffmpeg fallback's codecs, HEVC, JPEG XL (still or animated) and AV1 count as lossy
    /// (lossless JPEG XL only costs a recompute) and BMP as lossless.
    /// </summary>
    public static bool IsLossyLoader(string loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return loader.StartsWith("jpegload", StringComparison.Ordinal) || loader.StartsWith("heifload", StringComparison.Ordinal)
            || loader.StartsWith("jxlload", StringComparison.Ordinal) || loader.StartsWith("webpload", StringComparison.Ordinal)
            || loader is "hevc" or "libjxl" or "jpegxl" or "jpegxl_anim" or "av1" or "libdav1d";
    }
}

/// <summary>
/// The running decoders' versions, against which stored pixel-hash decoder ids are compared (spec §6.1): <see cref="Libvips"/>
/// for <c>libvips/…</c> ids, <see cref="Ffmpeg"/> for <c>ffmpeg/…</c> ids (null while ffmpeg is missing or changed: those ids
/// are then left alone).
/// </summary>
public sealed record DecoderVersions(string Libvips, string? Ffmpeg);
