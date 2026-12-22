using NetVips;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Media.Imaging;
using Curio.Media.Video;
using Curio.TestSupport;

namespace Curio.Media.Tests;

/// <summary>
/// The image decode fallback against a real ffmpeg (<see cref="TestFfmpeg"/>): the committed format fixtures that libvips
/// cannot read, and HEIC files built from <c>sample.heic</c>'s picture (<see cref="HeifFiles"/>).
/// </summary>
public sealed class FfmpegFallbackIntegrationTests : IDisposable
{
    private static readonly AnalysisLimits Limits = new(268_000_000, 2_000_000_000, 0.02);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _dir = Directory.CreateTempSubdirectory("ts-ffint-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "formats", name);

    /// <summary>The fallback needs ffmpeg 7.1 or later (the bundled build is): ffprobe's stream groups and HEIF items and grids.</summary>
    private static FfmpegImageDecoder Decoder() => new(TestFfmpeg.Require(7, 1), new ProcessRunner());

    private static MediaAnalyzer Analyzer() => new(new DecodeMemoryGate(), new RecordingMarker(), fallback: Decoder());

    private static async Task<ImageAnalysis> AssertImportsWithHashesAndT256(string path, string ext, int width, int height, string codec)
    {
        var a = await Analyzer().AnalyzeImageAsync(path, ext, Limits, Ct);

        Assert.Equal((DecodeState.Ok, width, height, 1), (a.State, a.Width, a.Height, a.FrameCount));
        Assert.NotNull(a.PixelHash);
        Assert.Matches($"^ffmpeg/[^/]+/{codec}$", a.PixelHashDecoder);
        Assert.NotNull(a.PHash);
        Assert.NotNull(a.Thumb);
        Assert.Equal((width, height), (a.Thumb.Width, a.Thumb.Height));
        using var back = TestImages.Webp(a.Thumb);
        return a;
    }

    /// <summary>ffmpeg with every SIMD path switched off, as on an older CPU.</summary>
    private sealed class NoSimdRunner : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, long maxStdoutBytes, CancellationToken ct) =>
            new ProcessRunner().RunAsync(exe, Path.GetFileNameWithoutExtension(exe) == "ffmpeg" ? ["-cpuflags", "0", .. args] : args,
                timeout, maxStdoutBytes, ct);
    }

    // The pixel hash of a YUV source must not depend on the PC (final review K-3): libswscale's fast paths round
    // differently from its C code (and AVX-512 from AVX2) unless asked to be exact.
    [Theory]
    [InlineData("heic")]
    [InlineData("heic grid")]
    [InlineData("avif")]
    public async Task The_frame_is_the_same_with_and_without_simd(string kind)
    {
        var path = kind switch
        {
            "avif" => Fixture("sample.avif"),
            "heic" => Fixture("sample.heic"),
            _ => Path.Combine(_dir, "grid.heic"),
        };
        if (kind == "heic grid")
        {
            await File.WriteAllBytesAsync(path, HeifFiles.Build(columns: 3, rows: 2, output: (180, 100), quarterTurns: 1), Ct);
        }

        var simd = await Decoder().DecodeAsync(path, Limits.PixelLimit, Ct);
        var plain = await new FfmpegImageDecoder(TestFfmpeg.Require(7, 1), new NoSimdRunner()).DecodeAsync(path, Limits.PixelLimit, Ct);

        Assert.NotNull(simd);
        Assert.NotNull(plain);
        Assert.Equal(plain.Rgba, simd.Rgba);
    }

    [Fact]
    public async Task Bmp_imports_with_hashes_and_t256()
    {
        var a = await AssertImportsWithHashesAndT256(Fixture("sample.bmp"), "bmp", 16, 16, "bmp");

        // sample.bmp is sample.png converted losslessly: ffmpeg's pixels hash like libvips' read of the PNG.
        var png = Fixture("sample.png");
        Assert.Equal(PixelHashReader.Compute(png, ImageProbe.Read(png), Limits.PixelLimit, Limits.AnimationWorkCap), a.PixelHash);
    }

    [Fact]
    public async Task Jxl_imports_with_hashes_and_t256()
    {
        await AssertImportsWithHashesAndT256(Fixture("sample.jxl"), "jxl", 16, 16, "jpegxl");
    }

    [Fact]
    public async Task Avif_decodes_when_asked()
    {
        // libvips reads AVIF itself, so the analysis only falls back when libvips fails; the decoder reads it all the same.
        var frame = await Decoder().DecodeAsync(Fixture("sample.avif"), Limits.PixelLimit, Ct);

        Assert.Equal((16, 16, false), (frame?.Width, frame?.Height, frame?.MultiFrame));
        Assert.Matches("^ffmpeg/[^/]+/av1$", frame!.DecoderId);
        Assert.NotNull(frame.ComputePixelHash());
    }

    [Fact]
    public async Task Heic_imports_with_hashes_and_t256()
    {
        // 64x64 coded, cropped to 16x16 by the container (clap), as heif-enc writes small images.
        await AssertImportsWithHashesAndT256(Fixture("sample.heic"), "heic", 16, 16, "hevc");
    }

    [Fact]
    public async Task Heic_tile_grid_is_decoded_whole_and_turned()
    {
        var p = Path.Combine(_dir, "grid.heic");
        // Two 64x64 tiles in a 100x50 grid, turned a quarter counter-clockwise: displayed 50x100.
        await File.WriteAllBytesAsync(p, HeifFiles.Build(columns: 2, output: (100, 50), quarterTurns: 1), Ct);

        await AssertImportsWithHashesAndT256(p, "heic", 50, 100, "hevc");
    }

    [Fact]
    public async Task Heic_crop_and_turn_are_applied()
    {
        var p = Path.Combine(_dir, "rect.heic");
        await File.WriteAllBytesAsync(p, HeifFiles.Build(crop: (32, 16), quarterTurns: 1), Ct);

        await AssertImportsWithHashesAndT256(p, "heic", 16, 32, "hevc");
    }

    [Fact]
    public async Task Heic_icc_profile_read_by_libvips_enters_the_pixel_hash()
    {
        var plain = Path.Combine(_dir, "plain.heic");
        var p3 = Path.Combine(_dir, "p3.heic");
        await File.WriteAllBytesAsync(plain, HeifFiles.Build(crop: (16, 16)), Ct);
        await File.WriteAllBytesAsync(p3, HeifFiles.Build(crop: (16, 16), icc: TestImages.DisplayP3ProfileBytes()), Ct);

        var a = await AssertImportsWithHashesAndT256(plain, "heic", 16, 16, "hevc");
        var b = await AssertImportsWithHashesAndT256(p3, "heic", 16, 16, "hevc");

        Assert.NotEqual(a.PixelHash, b.PixelHash);
        Assert.Equal(a.PHash, b.PHash);
    }

    [Fact]
    public async Task Thumbnail_maker_renders_jxl_through_the_fallback()
    {
        var maker = new ThumbnailMaker(new DecodeMemoryGate(), new RecordingMarker(), fallback: Decoder());

        var thumb = await maker.MakeAsync(Fixture("sample.jxl"), new FileType("image/jxl", "jxl", MediaKind.Image), ThumbSpec.SmallSide, null, Ct);

        Assert.Equal((16, 16), (thumb?.Width, thumb?.Height));
        using var back = TestImages.Webp(thumb!);
        Assert.Equal(Enums.Interpretation.Srgb, back.Interpretation);
    }
}
