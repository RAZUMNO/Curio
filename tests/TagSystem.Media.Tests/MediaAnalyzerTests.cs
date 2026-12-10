using NetVips;
using TagSystem.Core.Import;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public sealed class MediaAnalyzerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-an-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private static readonly AnalysisLimits Limits = new(268_000_000, 2_000_000_000, 0.02);

    private sealed class NoMarker : IDecodeMarker
    {
        public IDisposable Enter(string key) => new Noop();
        private sealed class Noop : IDisposable { public void Dispose() { } }
    }

    private sealed class RecordingMarker : IDecodeMarker
    {
        public List<string> Log { get; } = [];
        public IDisposable Enter(string key)
        {
            Log.Add("enter");
            return new Exit(Log);
        }

        private sealed class Exit(List<string> log) : IDisposable { public void Dispose() => log.Add("exit"); }
    }

    private static MediaAnalyzer Analyzer(DecodeMemoryGate? gate = null, IDecodeMarker? marker = null) =>
        new(gate ?? new DecodeMemoryGate(), marker ?? new NoMarker());

    private static Image Noise(int w = 64, int h = 48) => Image.Gaussnoise(w, h, seed: 2).Cast(Enums.BandFormat.Uchar);

    [Fact]
    public async Task Analyzes_a_png()
    {
        using var img = Noise();
        var p = TestImages.Save(img, _dir, "a.png");
        var a = await Analyzer().AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.Equal(64, a.Width);
        Assert.Equal(48, a.Height);
        Assert.Equal(1, a.FrameCount);
        Assert.NotNull(a.PixelHash);
        Assert.StartsWith("libvips/8.", a.PixelHashDecoder);
        Assert.Contains("pngload", a.PixelHashDecoder);
        Assert.NotNull(a.PHash);
    }

    [Fact]
    public async Task Truncated_file_is_unsupported()
    {
        using var img = Noise();
        var p = TestImages.Save(img, _dir, "b.png");
        var bytes = await File.ReadAllBytesAsync(p, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(p, bytes[..100], TestContext.Current.CancellationToken);
        var a = await Analyzer().AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Unsupported, a.State);
        Assert.Null(a.PixelHash);
        Assert.Null(a.PHash);
    }

    [Fact]
    public async Task Loader_mismatch_is_unsupported()
    {
        using var img = Noise();
        var p = TestImages.Save(img, _dir, "c.png");
        var a = await Analyzer().AnalyzeImageAsync(p, "jpg", Limits, TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Unsupported, a.State);
        Assert.Null(a.PixelHash);
        Assert.Null(a.PHash);
    }

    [Fact]
    public async Task Marker_is_entered_before_decoding_and_cleared_afterwards()
    {
        using var img = Noise();
        var p = TestImages.Save(img, _dir, "m.png");
        var marker = new RecordingMarker();
        await Analyzer(marker: marker).AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken);
        Assert.Equal(["enter", "exit"], marker.Log);
        await Analyzer(marker: marker).AnalyzeImageAsync(Path.Combine(_dir, "missing.png"), "png", Limits, TestContext.Current.CancellationToken);
        Assert.Equal(["enter", "exit", "enter", "exit"], marker.Log);
    }

    [Theory]
    [InlineData("lab-float")]
    [InlineData("signed-short")]
    public async Task Unhashable_decode_is_still_ok_without_pixel_hash(string kind)
    {
        using var grey = Image.Gaussnoise(32, 32, seed: 3).Cast(Enums.BandFormat.Uchar);
        using var rgb = grey.Bandjoin(grey, grey).Copy(interpretation: Enums.Interpretation.Srgb);
        using Image odd = kind == "lab-float" ? rgb.Colourspace(Enums.Interpretation.Lab) : rgb.Linear([1.0], [-100]).Cast(Enums.BandFormat.Short);
        var p = TestImages.Save(odd, _dir, kind + ".tif");
        var a = await Analyzer().AnalyzeImageAsync(p, "tiff", Limits, TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.Equal(32, a.Width);
        Assert.Null(a.PixelHash);
        Assert.Null(a.PixelHashDecoder);
        Assert.False(a.LowDetail);
    }

    [Fact]
    public async Task Flat_image_is_low_detail_and_noise_is_not()
    {
        using var flat = Image.Black(64, 64).Linear([1.0], [128]).Cast(Enums.BandFormat.Uchar);
        var f = await Analyzer().AnalyzeImageAsync(TestImages.Save(flat, _dir, "flat.png"), "png", Limits, TestContext.Current.CancellationToken);
        using var noise = Noise();
        var n = await Analyzer().AnalyzeImageAsync(TestImages.Save(noise, _dir, "n.png"), "png", Limits, TestContext.Current.CancellationToken);
        Assert.True(f.LowDetail);
        Assert.False(n.LowDetail);
    }

    [Fact]
    public async Task Over_limit_png_has_neither_hash_but_stays_ok()
    {
        using var img = Noise();
        var p = TestImages.Save(img, _dir, "big.png");
        var a = await Analyzer().AnalyzeImageAsync(p, "png", Limits with { PixelLimit = 100 }, TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.Equal(64, a.Width);
        Assert.Null(a.PixelHash);
        Assert.Null(a.PHash);
    }

    [Fact]
    public async Task Over_limit_jpeg_and_webp_still_get_a_phash()
    {
        using var img = Noise();
        foreach (var (ext, name) in new[] { ("jpg", "big.jpg"), ("webp", "big.webp") })
        {
            var p = TestImages.Save(img, _dir, name);
            var a = await Analyzer().AnalyzeImageAsync(p, ext, Limits with { PixelLimit = 100 }, TestContext.Current.CancellationToken);
            Assert.Equal(DecodeState.Ok, a.State);
            Assert.Null(a.PixelHash);
            Assert.NotNull(a.PHash);
        }
    }

    [Fact]
    public async Task Rotated_image_waits_on_the_gate_and_cancellation_is_not_swallowed()
    {
        using var img = Noise();
        using var tagged = img.Mutate(m => m.Set(GValue.GIntType, "orientation", 6));
        var p = TestImages.Save(tagged, _dir, "rot.png");
        var gate = new DecodeMemoryGate(1000);
        using var hold = await gate.EnterAsync(1000, TestContext.Current.CancellationToken);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var pending = Analyzer(gate).AnalyzeImageAsync(p, "png", Limits, cts.Token);
        Assert.False(pending.IsCompleted);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task Rotated_image_with_free_gate_is_ok()
    {
        using var img = Noise();
        using var tagged = img.Mutate(m => m.Set(GValue.GIntType, "orientation", 6));
        var p = TestImages.Save(tagged, _dir, "rot2.png");
        var a = await Analyzer().AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.NotNull(a.PixelHash);
    }
}
