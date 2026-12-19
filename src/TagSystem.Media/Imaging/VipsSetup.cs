using System.Collections.Immutable;
using NetVips;

namespace TagSystem.Media.Imaging;

/// <summary>One-time libvips configuration: no operation cache, one worker thread (untrusted input, bounded memory).</summary>
public static class VipsSetup
{
    /// <summary>
    /// Whether SVGs are rendered (spec §7.6), from memory only: the one switch for it. On, it unblocks libvips' in-memory
    /// SVG loaders (<see cref="AllowedLoaders"/>); <see cref="MediaAnalyzer.AnalyzeVectorAsync"/> and
    /// <see cref="ThumbnailMaker"/> render nothing when it is off.
    /// <para>User decision 2026-12-13 (bead ts-ahp.3, "render from memory, as planned"), made knowing that libvips rates
    /// its SVG reader (librsvg) untrusted. The file-path loader (<c>VipsForeignLoadSvgFile</c>) stays blocked: loaded from a
    /// buffer, librsvg has no base URI and resolves no reference to another file (measured: <c>&lt;image href&gt;</c>
    /// relative or <c>file:///</c>, XInclude, external entities), only <c>data:</c> URIs.</para>
    /// </summary>
    public static bool SvgRendering => true;

    /// <summary>libvips' in-memory SVG loaders, the only SVG readers <see cref="SvgRendering"/> unblocks.</summary>
    private static readonly string[] SvgMemoryLoaders = ["VipsForeignLoadSvgBuffer", "VipsForeignLoadSvgSource"];

    /// <summary>
    /// Loader classes allowed to run: the readers of spec §9.3, and libvips' in-memory SVG loaders while
    /// <see cref="SvgRendering"/> is on (never the file-path one).
    /// </summary>
    public static ImmutableArray<string> AllowedLoaders { get; } =
    [
        "VipsForeignLoadJpeg", "VipsForeignLoadPng", "VipsForeignLoadNsgif", "VipsForeignLoadWebp",
        "VipsForeignLoadTiff", "VipsForeignLoadHeif", "VipsForeignLoadJxl",
        .. SvgRendering ? SvgMemoryLoaders : [],
    ];

    private static readonly Lazy<string> Init = new(() =>
    {
        if (!ModuleInitializer.VipsInitialized)
        {
            throw new InvalidOperationException("libvips failed to load: " + ModuleInitializer.Exception?.Message);
        }

        Cache.Max = 0;
        Cache.MaxMem = 0;
        Cache.MaxFiles = 0;

        // One libvips worker thread per pipeline: the import already runs one analysis per core, and libvips sizes its
        // line caches by its thread count, so more threads only add memory (spec §9.3, decode memory estimate).
        NetVips.NetVips.Concurrency = 1;

        // Untrusted input (spec §9.3): only the readers M1 uses may run. Blocking a parent class
        // blocks its file/buffer/source variants; blocked loaders are skipped by libvips' sniffing.
        NetVips.NetVips.BlockUntrusted = true;
        Operation.Block("VipsForeignLoad", true);
        // Unblocking runs after BlockUntrusted, so an entry here overrides libvips' own untrusted flag: a new entry
        // that libvips flags untrusted would be silently re-enabled, so add entries only after checking that. The SVG
        // buffer/source loaders are such a case, re-enabled on purpose (SvgRendering: the user's go-ahead).
        foreach (var name in AllowedLoaders)
        {
            Operation.Block(name, false);
        }

        return $"{NetVips.NetVips.Version(0)}.{NetVips.NetVips.Version(1)}.{NetVips.NetVips.Version(2)}";
    });

    public static string LibvipsVersion => Init.Value;

    public static void EnsureInitialized() => _ = Init.Value;

    /// <summary>True when the loader libvips picked fits the type we sniffed; anything else is treated as unsupported.</summary>
    public static bool LoaderMatches(string sniffedExt, string loader) => sniffedExt switch
    {
        "jpg" => loader.StartsWith("jpegload", StringComparison.Ordinal),
        "png" => loader.StartsWith("pngload", StringComparison.Ordinal),
        "gif" => loader.StartsWith("gifload", StringComparison.Ordinal),
        "webp" => loader.StartsWith("webpload", StringComparison.Ordinal),
        "tiff" => loader.StartsWith("tiffload", StringComparison.Ordinal),
        "avif" or "heic" => loader.StartsWith("heifload", StringComparison.Ordinal),
        "jxl" => loader.StartsWith("jxlload", StringComparison.Ordinal),
        "svg" => loader.StartsWith("svgload", StringComparison.Ordinal),
        _ => false,
    };
}
