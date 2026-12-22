using System.Buffers.Binary;
using Curio.Core.Import;
using Curio.Media.Imaging;
using Curio.Media.Video;
using Curio.TestSupport;

namespace Curio.Media.Tests;

/// <summary>
/// Hostile sizes (final review K-2): the header read that decides whether ffprobe and ffmpeg run at all, and the pixel cap
/// they run under, with real files and the real ffmpeg.
/// </summary>
public sealed class FallbackHeaderTests : IDisposable
{
    private static readonly AnalysisLimits Limits = new(268_000_000, 2_000_000_000, 0.02);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-hdr-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Fixture(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "fixtures", .. parts]);

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>A BMP that is only its header: <paramref name="height"/> negative for rows stored top down.</summary>
    private static byte[] BmpHeader(int width, int height)
    {
        var b = new byte[64];
        "BM"u8.CopyTo(b);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(10), 54);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(22), height);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(28), 24);
        return b;
    }

    /// <summary>A bare codestream whose SizeHeader and orientation are written bit by bit (least significant first).</summary>
    private static byte[] JxlHeader(params (int Value, int Bits)[] fields)
    {
        var bytes = new byte[34];
        bytes[0] = 0xFF;
        bytes[1] = 0x0A;
        var at = 16;
        foreach (var (value, bits) in fields)
        {
            for (var k = 0; k < bits; k++, at++)
            {
                bytes[at >> 3] |= (byte)((value >> k & 1) << (at & 7));
            }
        }

        return bytes;
    }

    [Theory]
    [InlineData("sample.bmp", "bmp", 16, 16)]
    [InlineData("sample.jxl", "jxl", 16, 16)]
    [InlineData("sample.heic", "heic", 64, 64)]   // the coded picture; the crop (clap) makes it 16 x 16
    [InlineData("sample.avif", "avif", 16, 16)]
    public void Reads_the_size_of_the_format_fixtures(string name, string ext, int width, int height) =>
        Assert.Equal((width, height), FallbackHeader.Read(Fixture("formats", name), ext));

    // Made by libjxl: small and large sizes, every kind of ratio, bare and in a container.
    [Theory]
    [InlineData(17, 3)]
    [InlineData(400, 300)]
    [InlineData(300, 400)]
    [InlineData(4000, 3000)]
    [InlineData(1024, 1024)]
    [InlineData(5000, 123)]
    [InlineData(640, 360)]
    [InlineData(1500, 1000)]
    [InlineData(1000, 800)]
    [InlineData(600, 300)]
    public void Reads_the_size_of_a_jpeg_xl(int width, int height) =>
        Assert.Equal((width, height), FallbackHeader.Read(Fixture("jxl", $"{width}x{height}.jxl"), "jxl"));

    [Fact]
    public void A_jpeg_xl_orientation_of_a_quarter_turn_swaps_the_sides()
    {
        // small = 1, height 5 bits (8), ratio 0, width 5 bits (16); all_default 0, extra_fields 1, orientation 6.
        var turned = Write("t.jxl", JxlHeader((1, 1), (0, 5), (0, 3), (1, 5), (0, 1), (1, 1), (5, 3)));
        var upright = Write("u.jxl", JxlHeader((1, 1), (0, 5), (0, 3), (1, 5), (0, 1), (1, 1), (1, 3)));

        Assert.Equal((8, 16), FallbackHeader.Read(turned, "jxl"));
        Assert.Equal((16, 8), FallbackHeader.Read(upright, "jxl"));
    }

    [Theory]
    [InlineData(300, 200, 300, 200)]
    [InlineData(300, -200, 300, 200)]
    public void Reads_the_size_of_a_bmp(int width, int height, int expectedW, int expectedH) =>
        Assert.Equal((expectedW, expectedH), FallbackHeader.Read(Write("a.bmp", BmpHeader(width, height)), "bmp"));

    [Fact]
    public void Reads_a_turned_heic() =>
        Assert.Equal((64, 64), FallbackHeader.Read(Write("t.heic", HeifFiles.Build(quarterTurns: 1)), "heic"));

    // Final review L-6: a file of many meta boxes is not read through, only its first one is the picture's.
    [Fact]
    public void Only_the_first_meta_box_of_a_heif_is_read()
    {
        static byte[] Box(string type, params byte[][] content)
        {
            var body = content.SelectMany(c => c).ToArray();
            var box = new byte[8 + body.Length];
            BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
            System.Text.Encoding.ASCII.GetBytes(type, box.AsSpan(4));
            body.CopyTo(box, 8);
            return box;
        }

        static byte[] Meta(uint side)
        {
            var size = new byte[12];
            BinaryPrimitives.WriteUInt32BigEndian(size.AsSpan(4), side);
            BinaryPrimitives.WriteUInt32BigEndian(size.AsSpan(8), side);
            return Box("meta", new byte[4], Box("iprp", Box("ipco", Box("ispe", size))));
        }

        Assert.Equal((64, 64), FallbackHeader.Read(Write("two.heic", [.. Meta(64), .. Meta(9000)]), "heic"));
    }

    [Theory]
    [InlineData("bmp", new byte[] { (byte)'B', (byte)'M', 0 })]
    [InlineData("jxl", new byte[] { 0xFF })]
    [InlineData("jxl", new byte[] { 0, 0, 0, 0x0C, (byte)'J', (byte)'X', (byte)'L', (byte)' ', 13, 10, 0x87, 10 })]
    [InlineData("heic", new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, (byte)'m', (byte)'e', (byte)'t', (byte)'a', 0, 0 })]
    [InlineData("avif", new byte[] { 0, 0, 0, 1, (byte)'m', (byte)'e', (byte)'t', (byte)'a', 0x7F, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF })]
    public void A_broken_header_reads_as_unknown(string ext, byte[] bytes) =>
        Assert.Null(FallbackHeader.Read(Write("broken", bytes), ext));

    [Theory]
    [InlineData("jxl")]
    [InlineData("bmp")]
    public async Task A_picture_claimed_over_the_budget_runs_nothing(string ext)
    {
        // 16,000 x 16,000: 17 KB of JPEG XL took ffprobe 0.9 GB (8.8 KB: 1.39 GB).
        var path = ext == "jxl" ? Fixture("jxl", "black16000.jxl") : Write("big.bmp", BmpHeader(16_000, 16_000));
        using var ff = new FakeFfmpeg();
        var analyzer = new MediaAnalyzer(new DecodeMemoryGate(), new RecordingMarker(), fallback: ff.Decoder());

        var a = await analyzer.AnalyzeImageAsync(path, ext, Limits, Ct);

        Assert.Equal((DecodeState.Ok, 16_000, 16_000), (a.State, a.Width, a.Height));
        Assert.Null(a.PHash);
        Assert.Null(a.PixelHash);
        Assert.Empty(ff.Runner.Calls);
    }

    [Fact]
    public async Task A_picture_claimed_over_the_pixel_limit_runs_nothing()
    {
        using var ff = new FakeFfmpeg();
        var analyzer = new MediaAnalyzer(new DecodeMemoryGate(), new RecordingMarker(), fallback: ff.Decoder());

        var a = await analyzer.AnalyzeImageAsync(Fixture("jxl", "4000x3000.jxl"), "jxl", Limits with { PixelLimit = 11_999_999 }, Ct);

        Assert.Equal((DecodeState.Ok, 4000, 3000), (a.State, a.Width, a.Height));
        Assert.Empty(ff.Runner.Calls);
    }

    [Fact]
    public async Task The_probe_holds_a_gate_lease_of_its_cap_and_is_capped_by_the_claim()
    {
        using var ff = new FakeFfmpeg();
        var gate = new DecodeMemoryGate();
        var cap = FfmpegMemory.CapFor(4000, 3000);
        using var held = await gate.EnterAsync(gate.BudgetBytes - FfmpegImageDecoder.ProbeGateBytes(cap) + 1, Ct);
        ff.Answers(FakeFfmpeg.Probe(4000, 3000, "jpegxl"), new byte[1]);   // the decode then fails: not what is tested
        var analyzer = new MediaAnalyzer(gate, new RecordingMarker(), fallback: ff.Decoder());

        var waiting = analyzer.AnalyzeImageAsync(Fixture("jxl", "4000x3000.jxl"), "jxl", Limits, Ct);
        Assert.False(waiting.IsCompleted);
        Assert.Empty(ff.Runner.Calls);
        held.Dispose();
        await waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var args = ff.Runner.Calls[0].Args.ToList();
        Assert.Equal(cap.ToString(System.Globalization.CultureInfo.InvariantCulture), args[args.IndexOf("-max_pixels") + 1]);
        Assert.Equal("2", args[args.IndexOf("-threads") + 1]);
    }

    [Theory]
    [InlineData("sample.bmp", "bmp")]
    [InlineData("sample.jxl", "jxl")]
    [InlineData("sample.heic", "heic")]
    [InlineData("sample.avif", "avif")]
    public async Task The_real_ffprobe_and_ffmpeg_refuse_a_picture_over_their_cap(string name, string ext)
    {
        var decoder = new FfmpegImageDecoder(TestFfmpeg.Require(7, 1), new ProcessRunner());
        var path = Fixture("formats", name);

        Assert.Null(await decoder.ProbeAsync(path, ext, maxPixels: 100, Ct));

        var info = await decoder.ProbeAsync(path, ext, Ct);
        Assert.NotNull(info);
        Assert.Null(await decoder.DecodeAsync(path, info with { MaxPixels = 100 }, Limits.PixelLimit, null, Ct));
        Assert.NotNull(await decoder.DecodeAsync(path, info, Limits.PixelLimit, null, Ct));
    }

    [Fact]
    public void Timeouts_grow_with_the_size()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), FfmpegMemory.TimeoutFor(TimeSpan.FromSeconds(10), 3_999_999));
        Assert.Equal(TimeSpan.FromSeconds(30), FfmpegMemory.TimeoutFor(TimeSpan.FromSeconds(10), 81_000_000));
    }

    [Fact]
    public void The_decode_weighs_ffmpegs_own_canvases() =>
        Assert.Equal(FfmpegImageDecoder.DecodePeakBytes(8000, 8000) + 8000L * 8000 * 8, FfmpegImageDecoder.GateBytes(8000, 8000));
}
