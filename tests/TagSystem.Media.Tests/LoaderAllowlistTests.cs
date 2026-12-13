using NetVips;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public sealed class LoaderAllowlistTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-allow-").FullName;
    private const string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"8\" height=\"8\"><rect width=\"8\" height=\"8\" fill=\"red\"/></svg>";

    public LoaderAllowlistTests() => VipsSetup.EnsureInitialized();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("a.csv", "1,2\n3,4\n")]
    [InlineData("a.svg", Svg)]
    [InlineData("a.mat", "2 2\n1 2\n3 4\n")]
    public void Blocked_readers_refuse_files(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        Assert.Throws<VipsException>(() => { using var _ = Image.NewFromFile(path); });
    }

    [Fact]
    public void Vips_native_format_is_refused()
    {
        // Sanity check: a genuine .vips file (written by libvips itself, not a stub) is refused by the start-up
        // blocking. libvips marks its vipsload reader untrusted, so BlockUntrusted covers it on its own; this test
        // does not prove the allowlist. The a.mat case in Blocked_readers_refuse_files is the one that does.
        var path = Path.Combine(_dir, "a.vips");
        using (var black = Image.Black(3, 2))
        {
            black.WriteToFile(path);
        }

        Assert.True(new FileInfo(path).Length > 64);
        Assert.Throws<VipsException>(() => { using var _ = Image.NewFromFile(path); });
    }

    // Final review D2-a (round 2): libvips sizes its line caches by its thread count, so a wide image needed up to 2.3x
    // the memory at 32 threads than at 1 (measured). The pipeline already runs one analysis per core, so libvips gets one
    // thread, and the decode-memory estimate holds on any machine.
    [Fact]
    public void Libvips_runs_one_worker_thread_per_pipeline()
        => Assert.Equal(1, NetVips.NetVips.Concurrency);

    [Fact]
    public void Allowlist_cannot_be_edited_by_callers()
        => Assert.False((object)VipsSetup.AllowedLoaders is string[]);

    // Final review D3: libvips rates its SVG reader untrusted and nothing in M1a renders SVG, so the source and buffer
    // variants stay blocked too. M1b (bead ts-ahp.3) unblocks them for the in-memory render of spec §7.6.
    [Fact]
    public void Svg_from_memory_is_blocked_in_M1a()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(Svg);
        Assert.Throws<VipsException>(() => { using var _ = Image.NewFromBuffer(bytes); });
        using var source = Source.NewFromMemory(bytes);
        Assert.Throws<VipsException>(() => { using var _ = Image.NewFromSource(source); });
    }

    [Theory]
    [InlineData("jpg", "jpegload", true)]
    [InlineData("jpg", "jpegload_buffer", true)]
    [InlineData("jpg", "pngload", false)]
    [InlineData("png", "pngload_source", true)]
    [InlineData("png", "tiffload", false)]
    [InlineData("gif", "gifload", true)]
    [InlineData("gif", "gifload_buffer", true)]
    [InlineData("gif", "webpload", false)]
    [InlineData("webp", "webpload_source", true)]
    [InlineData("webp", "gifload", false)]
    [InlineData("tiff", "tiffload", true)]
    [InlineData("tiff", "tiffload_buffer", true)]
    [InlineData("tiff", "pngload", false)]
    [InlineData("avif", "heifload", true)]
    [InlineData("avif", "heifload_source", true)]
    [InlineData("heic", "heifload", true)]
    [InlineData("heic", "heifload_buffer", true)]
    [InlineData("heic", "jpegload", false)]
    [InlineData("jxl", "jxlload", true)]
    [InlineData("jxl", "jxlload_buffer", true)]
    [InlineData("jxl", "heifload", false)]
    [InlineData("svg", "svgload", true)]
    [InlineData("svg", "svgload_buffer", true)]
    [InlineData("svg", "svgload_source", true)]
    [InlineData("svg", "pngload", false)]
    [InlineData("bmp", "magickload", false)]
    public void Loader_must_match_the_sniffed_type(string ext, string loader, bool expected)
        => Assert.Equal(expected, VipsSetup.LoaderMatches(ext, loader));
}
