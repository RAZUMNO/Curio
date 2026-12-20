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

    // Spec §7.6, user decision 2026-12-13 (bead ts-ahp.3): libvips rates its SVG reader untrusted, and only the in-memory
    // variants are unblocked. The file-path variant stays blocked, so an SVG is never loaded with a base URI that would
    // let it reference the files beside it.
    [Fact]
    public void Svg_file_loader_stays_blocked()
    {
        var path = Path.Combine(_dir, "blocked.svg");
        File.WriteAllText(path, Svg);
        Assert.Throws<VipsException>(() => { using var _ = Image.NewFromFile(path); });
        Assert.Throws<VipsException>(() => { using var _ = Image.Svgload(path); });
        Assert.DoesNotContain("VipsForeignLoadSvgFile", VipsSetup.AllowedLoaders);
    }

    [Fact]
    public void Svg_buffer_loader_is_allowed()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(Svg);
        using (var buffer = Image.SvgloadBuffer(bytes))
        {
            Assert.Equal((8, 8), (buffer.Width, buffer.Height));
        }

        using (var sniffed = Image.NewFromBuffer(bytes))
        {
            Assert.Equal("svgload_buffer", sniffed.Get("vips-loader"));
        }

        using var source = Source.NewFromMemory(bytes);
        using var fromSource = Image.NewFromSource(source);
        Assert.Equal("svgload_source", fromSource.Get("vips-loader"));
    }

    // Generic sniffing of a buffer (or a source) now reaches librsvg when the bytes look like SVG (as the test above
    // shows), so production code names the exact loader for the bytes it expects (fix round 1, M1).
    [Fact]
    public void No_production_code_sniffs_a_buffer_or_source()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var sniffing = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => x.line.Contains("NewFromBuffer(", StringComparison.Ordinal) || x.line.Contains("NewFromSource(", StringComparison.Ordinal)
                        || x.line.Contains("NewFromStream(", StringComparison.Ordinal))
            .Select(x => $"{Path.GetRelativePath(src, x.f)}:{x.i + 1}")
            .ToList();
        Assert.Empty(sniffing);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TagSystem.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("TagSystem.slnx not found above the test folder.");
    }

    // The one switch for SVG rendering (plan Task 6b reports it as an analyzer capability): on, it allows exactly the two
    // in-memory SVG loaders.
    [Fact]
    public void Svg_rendering_switch_allows_exactly_the_in_memory_loaders()
    {
        Assert.True(VipsSetup.SvgRendering);
        Assert.Equal(["VipsForeignLoadSvgBuffer", "VipsForeignLoadSvgSource"],
            VipsSetup.AllowedLoaders.Where(n => n.Contains("Svg", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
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
