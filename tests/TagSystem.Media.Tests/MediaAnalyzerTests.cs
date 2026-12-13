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

    private sealed class RecordingMarker(Action<string>? onEnter = null, Action? onExit = null) : IDecodeMarker
    {
        public List<string> Log { get; } = [];
        public int Open => Log.Count(l => l == "enter") - Log.Count(l => l == "exit");
        public IDisposable Enter(string key)
        {
            Log.Add("enter");
            onEnter?.Invoke(key);
            return new Exit(Log, onExit);
        }

        private sealed class Exit(List<string> log, Action? onExit) : IDisposable
        {
            public void Dispose()
            {
                log.Add("exit");
                onExit?.Invoke();
            }
        }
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
    public async Task Marker_is_entered_before_the_probe_and_cleared_afterwards()
    {
        using var img = Noise();
        var target = Path.Combine(_dir, "later.png");
        var marker = new RecordingMarker(key =>
        {
            // The image only appears once the marker is entered: a probe that ran first would see no file.
            if (!File.Exists(key)) TestImages.Save(img, _dir, "later.png");
        });
        var a = await Analyzer(marker: marker).AnalyzeImageAsync(target, "png", Limits, TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.Equal(0, marker.Open);
        Assert.All(marker.Log.Chunk(2), pair => Assert.Equal(["enter", "exit"], pair));

        var failing = new RecordingMarker();
        await Analyzer(marker: failing).AnalyzeImageAsync(Path.Combine(_dir, "missing.png"), "png", Limits, TestContext.Current.CancellationToken);
        Assert.Equal(["enter", "exit"], failing.Log);
    }

    [Fact]
    public async Task Cancelled_token_stops_before_any_native_work()
    {
        using var img = Noise();
        var p = TestImages.Save(img, _dir, "pre.png");
        var marker = new RecordingMarker();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Analyzer(marker: marker).AnalyzeImageAsync(p, "png", Limits, cts.Token));
        Assert.Empty(marker.Log);
    }

    [Theory]
    [InlineData("lab-float")]
    [InlineData("signed-short")]
    public async Task Unhashable_float_and_signed_decodes_have_no_hashes_but_stay_ok(string kind)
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
        // PHashReader also declines float and signed samples, so there is no pHash either (and LowDetail stays false).
        Assert.Null(a.PHash);
        Assert.False(a.LowDetail);
    }

    [Fact]
    public async Task Work_cap_skips_the_pixel_hash_but_the_phash_is_still_computed()
    {
        using var img = Noise();
        var p = TestImages.Save(img, _dir, "cap.png");
        var a = await Analyzer().AnalyzeImageAsync(p, "png", Limits with { AnimationWorkCap = 1 }, TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.Null(a.PixelHash);
        Assert.Null(a.PixelHashDecoder);
        Assert.NotNull(a.PHash);
    }

    [Fact]
    public async Task Labq_decode_has_no_pixel_hash_but_keeps_ok_and_phash()
    {
        using var grey = Image.Gaussnoise(32, 32, seed: 3).Cast(Enums.BandFormat.Uchar);
        using var rgb = grey.Bandjoin(grey, grey).Copy(interpretation: Enums.Interpretation.Srgb);
        using var lab = rgb.Colourspace(Enums.Interpretation.Lab).Lab2LabQ();
        var p = TestImages.Save(lab, _dir, "labq.tif");
        var a = await Analyzer().AnalyzeImageAsync(p, "tiff", Limits, TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.Null(a.PixelHash);
        Assert.Null(a.PixelHashDecoder);
        Assert.NotNull(a.PHash);
    }

    private string TwoPages(string name, Action<Image, string> save)
    {
        using var grey1 = Noise();
        using var grey2 = Image.Gaussnoise(64, 48, seed: 5).Cast(Enums.BandFormat.Uchar);
        using var first = grey1.Bandjoin(grey1, grey1).Copy(interpretation: Enums.Interpretation.Srgb);
        using var second = grey2.Bandjoin(grey2, grey2).Copy(interpretation: Enums.Interpretation.Srgb);
        using var stacked = Image.Arrayjoin([first, second], across: 1);
        using var pages = stacked.Mutate(m => m.Set(GValue.GIntType, "page-height", 48));
        var path = Path.Combine(_dir, name);
        save(pages, path);
        return path;
    }

    // Final review D1: a still with several pages (no frame delays) has no pixel hash; its first page still gives the pHash.
    [Fact]
    public async Task Multi_page_tiff_has_a_phash_but_no_pixel_hash()
    {
        var p = TwoPages("two.tif", (img, path) => img.Tiffsave(path));
        var a = await Analyzer().AnalyzeImageAsync(p, "tiff", Limits, TestContext.Current.CancellationToken);
        Assert.Equal((DecodeState.Ok, 64, 48, 1), (a.State, a.Width, a.Height, a.FrameCount));
        Assert.Null(a.PixelHash);
        Assert.Null(a.PixelHashDecoder);
        Assert.NotNull(a.PHash);
    }

    // libvips reports the top-level images of a HEIF/AVIF file as n-pages; the bundled libheif writes AVIF (AV1) only.
    [Fact]
    public async Task Multi_image_avif_has_a_phash_but_no_pixel_hash()
    {
        var p = TwoPages("two.avif", (img, path) => img.Heifsave(path, compression: Enums.ForeignHeifCompression.Av1));
        Assert.Equal(2, ImageProbe.Read(p).PageCount);
        var a = await Analyzer().AnalyzeImageAsync(p, "avif", Limits, TestContext.Current.CancellationToken);
        Assert.Equal((DecodeState.Ok, 64, 48, 1), (a.State, a.Width, a.Height, a.FrameCount));
        Assert.Null(a.PixelHash);
        Assert.Null(a.PixelHashDecoder);
        Assert.NotNull(a.PHash);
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

    private static Image Rotated(Image img) => img.Mutate(m => m.Set(GValue.GIntType, "orientation", 6));

    private static Image NoiseRgb()
    {
        using var grey = Noise();
        return grey.Bandjoin(grey, grey).Copy(interpretation: Enums.Interpretation.Srgb);
    }

    /// <summary>
    /// A progressive JPEG whose SOF2 header claims 65500x65500 (libjpeg's maximum) over the scan data of a 64x48 image.
    /// Decoding it, even shrunk on load, makes libjpeg allocate a coefficient buffer for the whole claimed image (~26 GB).
    /// </summary>
    private string HugeProgressiveJpeg()
    {
        using var img = NoiseRgb();
        var path = Path.Combine(_dir, "huge.jpg");
        img.Jpegsave(path, interlace: true);
        var bytes = File.ReadAllBytes(path);
        var at = 2;
        while (bytes[at + 1] != 0xC2) at += 2 + (bytes[at + 2] << 8 | bytes[at + 3]);   // walk the marker segments to SOF2
        Assert.Equal((48, 64), (bytes[at + 5] << 8 | bytes[at + 6], bytes[at + 7] << 8 | bytes[at + 8]));
        bytes[at + 5] = bytes[at + 7] = 0xFF;
        bytes[at + 6] = bytes[at + 8] = 0xDC;
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // Final review D2: over the pixel limit only a shrink-on-load read with bounded memory may run. A progressive JPEG
    // needs a whole-image coefficient buffer whatever it shrinks to, so it gets no pHash.
    [Fact]
    public async Task Over_limit_progressive_jpeg_has_no_phash()
    {
        using var img = NoiseRgb();
        var p = Path.Combine(_dir, "prog.jpg");
        img.Jpegsave(p, interlace: true);
        var a = await Analyzer().AnalyzeImageAsync(p, "jpg", Limits with { PixelLimit = 100 }, TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.Null(a.PixelHash);
        Assert.Null(a.PHash);
    }

    [Fact]
    public async Task Progressive_jpeg_claiming_a_huge_size_is_not_decoded()
    {
        var p = HugeProgressiveJpeg();
        var a = await Analyzer().AnalyzeImageAsync(p, "jpg", Limits, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal((DecodeState.Ok, 65500, 65500), (a.State, a.Width, a.Height));
        Assert.Null(a.PixelHash);
        Assert.Null(a.PHash);
    }

    // Final review D2: within the limits every decode that holds a whole frame waits for the gate, at any orientation:
    // progressive JPEG, interlaced PNG, WebP (lossless can't be told from the header), HEIF, GIF (nsgif renders whole
    // frames) and TIFF (a strip or tile may be the whole frame). The gate's budget (100) is below the frame's weight:
    // such a request waits until the gate is empty and then runs alone, so it cannot deadlock.
    [Theory]
    [InlineData("prog.jpg", "jpg")]
    [InlineData("inter.png", "png")]
    [InlineData("lossy.webp", "webp")]
    [InlineData("lossless.webp", "webp")]
    [InlineData("a.avif", "avif")]
    [InlineData("a.gif", "gif")]
    [InlineData("a.tif", "tiff")]
    public async Task Decodes_that_hold_a_whole_frame_wait_for_the_gate(string name, string ext)
    {
        using var img = NoiseRgb();
        var p = Path.Combine(_dir, name);
        switch (name)
        {
            case "prog.jpg": img.Jpegsave(p, interlace: true); break;
            case "inter.png": img.Pngsave(p, interlace: true); break;
            case "lossless.webp": img.Webpsave(p, lossless: true); break;
            case "a.avif": img.Heifsave(p, compression: Enums.ForeignHeifCompression.Av1); break;
            default: img.WriteToFile(p); break;
        }

        var gate = new DecodeMemoryGate(100);
        var hold = await gate.EnterAsync(1, TestContext.Current.CancellationToken);
        var marker = new RecordingMarker();
        var pending = Analyzer(gate, marker).AnalyzeImageAsync(p, ext, Limits, TestContext.Current.CancellationToken);
        Assert.False(pending.IsCompleted);
        Assert.Equal(["enter", "exit"], marker.Log);   // the probe only: no marker while waiting
        hold.Dispose();
        var a = await pending.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.NotNull(a.PixelHash);
        Assert.NotNull(a.PHash);
    }

    [Theory]
    [InlineData("base.jpg", "jpg")]
    [InlineData("plain.png", "png")]
    public async Task Streaming_decodes_at_orientation_1_do_not_wait_for_the_gate(string name, string ext)
    {
        using var img = NoiseRgb();
        var p = TestImages.Save(img, _dir, name);
        var gate = new DecodeMemoryGate(100);
        using var full = await gate.EnterAsync(100, TestContext.Current.CancellationToken);
        var a = await Analyzer(gate).AnalyzeImageAsync(p, ext, Limits, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.NotNull(a.PixelHash);
        Assert.NotNull(a.PHash);
    }

    // Over the pixel limit a WebP's pHash read still decodes (shrunk, but WebP holds the frame): it waits for the gate.
    [Fact]
    public async Task Over_limit_webp_phash_read_waits_for_the_gate()
    {
        using var img = NoiseRgb();
        var p = TestImages.Save(img, _dir, "big.webp");
        var gate = new DecodeMemoryGate(100);
        var hold = await gate.EnterAsync(100, TestContext.Current.CancellationToken);
        var pending = Analyzer(gate).AnalyzeImageAsync(p, "webp", Limits with { PixelLimit = 100 }, TestContext.Current.CancellationToken);
        Assert.False(pending.IsCompleted);
        hold.Dispose();
        var a = await pending.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Null(a.PixelHash);
        Assert.NotNull(a.PHash);
    }

    // The pHash read decodes the frame too: it waits for the gate even when there is no pixel hash to compute.
    [Fact]
    public async Task Phash_read_alone_waits_for_the_gate()
    {
        using var img = Noise();
        using var tagged = Rotated(img);
        var p = TestImages.Save(tagged, _dir, "phash-only.png");
        var gate = new DecodeMemoryGate(100);
        var hold = await gate.EnterAsync(100, TestContext.Current.CancellationToken);
        var pending = Analyzer(gate).AnalyzeImageAsync(p, "png", Limits with { AnimationWorkCap = 1 }, TestContext.Current.CancellationToken);
        Assert.False(pending.IsCompleted);
        hold.Dispose();
        var a = await pending.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Null(a.PixelHash);
        Assert.NotNull(a.PHash);
    }

    // One lease covers the pixel-hash read and the pHash read; it is released before the analysis returns.
    [Fact]
    public async Task One_gate_lease_covers_both_reads()
    {
        using var img = Noise();
        using var tagged = Rotated(img);
        var p = TestImages.Save(tagged, _dir, "both.png");
        var ct = TestContext.Current.CancellationToken;
        var gate = new DecodeMemoryGate(64 * 48);   // the frame's weight: nothing else fits beside it
        Task<IDisposable>? other = null;
        bool? grantedBeforeTheReadsEnded = null;
        int enters = 0, exits = 0;
        var marker = new RecordingMarker(
            onEnter: _ => { if (++enters == 2) other = gate.EnterAsync(1, ct); },   // the hash reads start
            onExit: () => { if (++exits == 2) grantedBeforeTheReadsEnded = other!.IsCompleted; });
        var a = await Analyzer(gate, marker).AnalyzeImageAsync(p, "png", Limits, ct);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.NotNull(a.PixelHash);
        Assert.NotNull(a.PHash);
        Assert.False(grantedBeforeTheReadsEnded);
        (await other!.WaitAsync(TimeSpan.FromSeconds(5), ct)).Dispose();
    }

    [Fact]
    public async Task Rotated_image_waits_on_the_gate_and_cancellation_is_not_swallowed()
    {
        using var img = Noise();
        using var tagged = Rotated(img);
        var p = TestImages.Save(tagged, _dir, "rot.png");
        var gate = new DecodeMemoryGate(1000);
        using var hold = await gate.EnterAsync(1000, TestContext.Current.CancellationToken);
        var marker = new RecordingMarker();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var pending = Analyzer(gate, marker).AnalyzeImageAsync(p, "png", Limits, cts.Token);
        Assert.False(pending.IsCompleted);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(["enter", "exit"], marker.Log);   // the probe only
    }

    [Fact]
    public async Task Rotated_image_with_free_gate_is_ok()
    {
        using var img = Noise();
        using var tagged = Rotated(img);
        var p = TestImages.Save(tagged, _dir, "rot2.png");
        var a = await Analyzer().AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.NotNull(a.PixelHash);
    }

    [Fact]
    public async Task No_marker_is_held_while_waiting_for_the_gate()
    {
        using var img = Noise();
        using var tagged = Rotated(img);
        var p = TestImages.Save(tagged, _dir, "wait.png");
        var gate = new DecodeMemoryGate(1000);
        var hold = await gate.EnterAsync(1000, TestContext.Current.CancellationToken);
        var marker = new RecordingMarker();
        var pending = Analyzer(gate, marker).AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken);
        Assert.False(pending.IsCompleted);
        Assert.Equal(0, marker.Open);
        hold.Dispose();
        var a = await pending.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.Equal(0, marker.Open);
        Assert.Equal(["enter", "exit", "enter", "exit"], marker.Log);
    }

    // Gate semantics: with 1 byte held, a request of N bytes fits only when N <= budget - 1.
    [Theory]
    [InlineData(1, 8, 64 * 48)]        // 1 band, 8-bit
    [InlineData(4, 16, 64 * 48 * 8)]   // RGBA, 16-bit: pins Bands and BitDepth
    public async Task Gate_weight_is_width_height_bands_bytes_per_sample(int bands, int depth, int weight)
    {
        using var grey = Noise();
        using var multi = bands == 1 ? grey.Copy() : grey.Bandjoin(grey, grey, grey).Copy(interpretation: Enums.Interpretation.Srgb);
        using var typed = depth == 16 ? multi.Cast(Enums.BandFormat.Ushort) : multi.Copy();
        using var tagged = Rotated(typed);
        var p = TestImages.Save(tagged, _dir, $"w{bands}-{depth}.png");
        Assert.Equal(depth == 16 ? 24576 : 3072, weight);

        // Budget equal to the weight with 1 byte held: does not fit, must wait.
        var tight = new DecodeMemoryGate(weight);
        var hold = await tight.EnterAsync(1, TestContext.Current.CancellationToken);
        var waiting = Analyzer(tight).AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken);
        Assert.False(waiting.IsCompleted);
        hold.Dispose();
        Assert.Equal(DecodeState.Ok, (await waiting.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).State);

        // One byte more budget: fits beside the held byte, completes without release.
        var roomy = new DecodeMemoryGate(weight + 1);
        using var hold2 = await roomy.EnterAsync(1, TestContext.Current.CancellationToken);
        var done = await Analyzer(roomy).AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(DecodeState.Ok, done.State);
    }
}
