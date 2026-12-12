namespace TagSystem.Core.Import;

/// <summary>Pixel-hash decoder ids: <c>engine/version/loader</c>, e.g. <c>libvips/8.18.8/jpegload_source</c> (spec §6.1).</summary>
public static class DecoderIds
{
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
    /// the loader name does not show the compression.
    /// </summary>
    public static bool IsLossyLoader(string loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return loader.StartsWith("jpegload", StringComparison.Ordinal) || loader.StartsWith("heifload", StringComparison.Ordinal)
            || loader.StartsWith("jxlload", StringComparison.Ordinal) || loader.StartsWith("webpload", StringComparison.Ordinal);
    }
}
