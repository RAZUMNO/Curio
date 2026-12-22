using System.Text;
using NetVips;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Media.Imaging;
using Curio.Media.Video;
using Curio.TestSupport;

namespace Curio.Media.Tests;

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

    private static MediaAnalyzer Analyzer(DecodeMemoryGate? gate = null, IDecodeMarker? marker = null, IVideoProbe? video = null,
        FfmpegImageDecoder? fallback = null) =>
        new(gate ?? new DecodeMemoryGate(), marker ?? new NoMarker(), video, fallback) { SvgSlots = new SemaphoreSlim(2, 2) };   // no slot shared with other tests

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

    [Theory]
    [InlineData(12288, 6480)]     // 80 MP: within the pixel limit, over what the budget leaves for ffmpeg's canvases
    [InlineData(20000, 20000)]    // over the pixel limit
    public async Task A_video_too_large_for_a_frame_is_stored_without_a_thumbnail(int width, int height)
    {
        var probe = new FakeVideoProbe(new VideoInfo(5000, width, height, false, 150, "hevc"), null);

        var a = await Analyzer(video: probe).AnalyzeVideoAsync(Path.Combine(_dir, "v.mp4"), Limits, TestContext.Current.CancellationToken);

        Assert.Equal((DecodeState.Ok, width, height, 5000L), (a.State, a.Width, a.Height, a.DurationMs));
        Assert.Null(a.Thumb);
        Assert.Null(a.PHash);
        Assert.Empty(probe.FrameRequests);
    }

    [Fact]
    public async Task A_video_frame_grab_waits_for_the_gate()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new DecodeMemoryGate();
        var probe = new FakeVideoProbe(new VideoInfo(5000, 7680, 4320, false, 150, "hevc"), null);
        Task<ImageAnalysis> analysis;
        // All but a byte less than an 8K frame's canvases.
        using (await gate.EnterAsync(gate.BudgetBytes - 7680L * 4320 * 4 * 5 + 1, ct))
        {
            analysis = Analyzer(gate, video: probe).AnalyzeVideoAsync(Path.Combine(_dir, "v.mp4"), Limits, ct);
            await Task.Delay(200, ct);
            Assert.Empty(probe.FrameRequests);
        }

        await analysis.WaitAsync(TimeSpan.FromSeconds(30), ct);
        Assert.Single(probe.FrameRequests);
        (await gate.EnterAsync(gate.BudgetBytes, ct).WaitAsync(TimeSpan.FromSeconds(10), ct)).Dispose();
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
        Assert.Null(a.Thumb);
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

    // Final review D4 (round 2): an APNG is analysed by its default image, which gives the pHash, and has no pixel hash. Its
    // frame count comes from acTL, so it shows and searches as an animation.
    [Fact]
    public async Task Apng_has_a_phash_but_no_pixel_hash()
    {
        using var first = NoiseRgb();
        using var second = first.Invert();
        var parts = new[] { first, second }.Select(img => File.ReadAllBytes(TestImages.Save(img, _dir, $"{Guid.NewGuid():N}.png"))).ToArray();
        var p = Path.Combine(_dir, "anim.png");
        await File.WriteAllBytesAsync(p, PngFiles.Apng(parts[0], parts[1]), TestContext.Current.CancellationToken);
        var a = await Analyzer().AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken);
        Assert.Equal((DecodeState.Ok, 64, 48, 2), (a.State, a.Width, a.Height, a.FrameCount));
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
        Assert.Null(a.Thumb);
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
            Assert.NotNull(a.Thumb);   // the same bounded shrink-on-load read gives the t256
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
        Assert.Null(a.Thumb);
    }

    /// <summary>Gate full to its default budget (1 GiB): any decode within the budget waits until it is released.</summary>
    private static async Task<(DecodeMemoryGate Gate, IDisposable Hold)> FullGate()
    {
        var gate = new DecodeMemoryGate();
        return (gate, await gate.EnterAsync(1L << 30, TestContext.Current.CancellationToken));
    }

    private string SaveAs(string name)
    {
        using var img = NoiseRgb();
        var p = Path.Combine(_dir, name);
        switch (name)
        {
            case "prog.jpg": img.Jpegsave(p, interlace: true); break;
            case "inter.png": img.Pngsave(p, interlace: true); break;
            case "lossless.webp": img.Webpsave(p, lossless: true); break;
            case "a.avif": img.Heifsave(p, compression: Enums.ForeignHeifCompression.Av1); break;
            case "rot16.png":
            {
                using var grey = Noise();
                using var rgba = grey.Bandjoin(grey, grey, grey).Copy(interpretation: Enums.Interpretation.Srgb);
                using var wide = rgba.Cast(Enums.BandFormat.Ushort);
                using var tagged = Rotated(wide);
                tagged.WriteToFile(p);
                break;
            }
            default: img.WriteToFile(p); break;
        }

        return p;
    }

    // Final review D2-a (round 2): every decode takes the gate, streaming ones too, weighted by its estimated peak:
    // 1,280 rows of the decoded width (libvips' line caches and the pHash thumbnail pipeline hold that many) plus what
    // the decoder keeps besides: nothing for a baseline JPEG or plain PNG, the frame for an interlaced PNG, a TIFF or an
    // EXIF rotation, three frames for a progressive JPEG, 8 bytes a pixel for GIF, 16 for WebP, six frames for HEIF.
    // A decode whose estimate is over the gate's whole budget does not run: no pixel hash and no pHash.
    // Weights for the 64x48 images (RGB 8-bit: a row is 192 bytes, a frame 9,216; gifload gives RGBA):
    [Theory]
    [InlineData("base.jpg", "jpg", 245_760)]          // 192 * 1280
    [InlineData("plain.png", "png", 245_760)]
    [InlineData("inter.png", "png", 254_976)]         // + 9216
    [InlineData("a.tif", "tiff", 254_976)]            // + 9216
    [InlineData("prog.jpg", "jpg", 273_408)]          // + 3 * 9216
    [InlineData("lossy.webp", "webp", 294_912)]       // + 16 * 3072
    [InlineData("lossless.webp", "webp", 294_912)]
    [InlineData("a.gif", "gif", 352_256)]             // 256 * 1280 + 8 * 3072
    [InlineData("a.avif", "avif", 301_056)]           // + 6 * 9216
    [InlineData("rot16.png", "png", 679_936)]         // RGBA 16-bit, orientation 6: 512 * 1280 + 24,576
    public async Task Every_decode_takes_the_gate_weighted_by_its_estimated_peak(string name, string ext, long weight)
    {
        var p = SaveAs(name);
        var ct = TestContext.Current.CancellationToken;

        // Budget equal to the weight with 1 byte held: waits (with only the probe's marker entered), then runs.
        var tight = new DecodeMemoryGate(weight);
        var hold = await tight.EnterAsync(1, ct);
        var marker = new RecordingMarker();
        var waiting = Analyzer(tight, marker).AnalyzeImageAsync(p, ext, Limits, ct);
        Assert.False(waiting.IsCompleted);
        Assert.Equal(["enter", "exit"], marker.Log);
        hold.Dispose();
        var a = await waiting.WaitAsync(TimeSpan.FromSeconds(30), ct);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.NotNull(a.PixelHash);
        Assert.NotNull(a.PHash);
        Assert.NotNull(a.Thumb);

        // One byte more budget: fits beside the held byte, completes without a release.
        var roomy = new DecodeMemoryGate(weight + 1);
        using var hold2 = await roomy.EnterAsync(1, ct);
        var done = await Analyzer(roomy).AnalyzeImageAsync(p, ext, Limits, ct).WaitAsync(TimeSpan.FromSeconds(30), ct);
        Assert.NotNull(done.PixelHash);

        // One byte less: over the cap. Nothing decodes and nothing waits, though the gate is full.
        var small = new DecodeMemoryGate(weight - 1);
        using var full = await small.EnterAsync(weight - 1, ct);
        var probed = new RecordingMarker();
        var none = await Analyzer(small, probed).AnalyzeImageAsync(p, ext, Limits, ct).WaitAsync(TimeSpan.FromSeconds(30), ct);
        Assert.Equal((DecodeState.Ok, 64, 48, 1), (none.State, none.Width, none.Height, none.FrameCount));
        Assert.Null(none.PixelHash);
        Assert.Null(none.PixelHashDecoder);
        Assert.Null(none.PHash);
        Assert.Null(none.Thumb);
        Assert.Equal(["enter", "exit"], probed.Log);   // the probe only
    }

    // Final review D2-a (round 2): a non-interlaced PNG streams row by row, but libvips holds about a thousand full-width
    // rows (16-bit RGBA, 1,000,000 x 64: 4.2 GB measured; 4,000,000 x 64 ran out of memory). Their estimates are far over
    // the 1 GiB budget, so neither is decoded.
    [Theory]
    [InlineData(1_000_000)]
    [InlineData(4_000_000)]
    public async Task Wide_png_over_the_decode_memory_budget_gets_no_hashes(int width)
    {
        var p = PngFiles.ZeroPng(_dir, $"wide{width}.png", width, 64, 16, 6);
        var a = await Analyzer().AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal((DecodeState.Ok, width, 64, 1), (a.State, a.Width, a.Height, a.FrameCount));
        Assert.Null(a.PixelHash);
        Assert.Null(a.PHash);
    }

    [Fact]
    public async Task Twelve_megapixel_png_gets_both_hashes()
    {
        using var grey = Image.Gaussnoise(4000, 3000, seed: 9).Cast(Enums.BandFormat.Uchar);
        using var rgb = grey.Bandjoin(grey, grey).Copy(interpretation: Enums.Interpretation.Srgb);
        var p = Path.Combine(_dir, "12mp.png");
        rgb.Pngsave(p, compression: 1);
        var a = await Analyzer().AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken);
        Assert.Equal((DecodeState.Ok, 4000, 3000), (a.State, a.Width, a.Height));
        Assert.NotNull(a.PixelHash);
        Assert.NotNull(a.PHash);
    }

    // Over the pixel limit a WebP's pHash read still decodes (shrunk, but WebP holds the frame): it waits for the gate.
    [Fact]
    public async Task Over_limit_webp_phash_read_waits_for_the_gate()
    {
        using var img = NoiseRgb();
        var p = TestImages.Save(img, _dir, "big.webp");
        var (gate, hold) = await FullGate();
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
        var (gate, hold) = await FullGate();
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
        var gate = new DecodeMemoryGate(64 * 1280 + 64 * 48);   // the decode's weight (grey, rotated): nothing fits beside it
        Task<IDisposable>? other = null;
        bool? grantedBeforeTheReadsEnded = null;
        int enters = 0, exits = 0;
        var marker = new RecordingMarker(
            onEnter: _ => { if (++enters == 2) other = gate.EnterAsync(1, ct); },   // the hash reads start
            onExit: _ => { if (++exits == 2) grantedBeforeTheReadsEnded = other!.IsCompleted; });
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
        var (gate, hold) = await FullGate();
        using var _ = hold;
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
        var (gate, hold) = await FullGate();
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

    // ---------------------------------------------------------------- video (Task 2)

    private static readonly VideoInfo Clip = new(5000, 1920, 1080, HasAudio: true, FrameCount: 150, VideoCodec: "h264");

    /// <summary>A 160x90 noise frame as ffmpeg would emit it (PNG), and the pHash the image path computes for it.</summary>
    private (byte[] Png, ulong PHash) Frame()
    {
        using var img = Image.Gaussnoise(160, 90, seed: 7).Cast(Enums.BandFormat.Uchar);
        var p = TestImages.Save(img, _dir, "frame.png");
        return (File.ReadAllBytes(p), PHashReader.Compute(p)!.Value.Hash);
    }

    [Fact]
    public async Task Video_analysis_fills_duration_audio_and_phash()
    {
        var (png, phash) = Frame();
        var probe = new FakeVideoProbe(Clip, png);
        var path = Path.Combine(_dir, "clip.mp4");

        var a = await Analyzer(video: probe).AnalyzeVideoAsync(path, Limits, TestContext.Current.CancellationToken);

        Assert.Equal(new ImageAnalysis(1920, 1080, 150, null, null, phash, false, DecodeState.Ok, DurationMs: 5000, HasAudio: true),
            a with { Thumb = null });
        Assert.NotNull(a.Thumb);
        Assert.Equal([(path, 500L, 1024)], probe.FrameRequests);   // 10% of the duration, at most 1024 px
    }

    [Fact]
    public async Task Video_without_frame_is_unsupported()
    {
        var a = await Analyzer(video: new FakeVideoProbe(Clip, null)).AnalyzeVideoAsync(Path.Combine(_dir, "v.mp4"), Limits,
            TestContext.Current.CancellationToken);

        // What the probe learned is kept: the tile still shows the size and the duration.
        Assert.Equal(new ImageAnalysis(1920, 1080, 150, null, null, null, false, DecodeState.Unsupported, DurationMs: 5000, HasAudio: true), a);
    }

    [Fact]
    public async Task Video_whose_frame_is_not_a_png_is_unsupported()
    {
        using var img = Noise();
        var jpeg = File.ReadAllBytes(TestImages.Save(img, _dir, "frame.jpg"));

        var a = await Analyzer(video: new FakeVideoProbe(Clip, jpeg)).AnalyzeVideoAsync(Path.Combine(_dir, "v.mp4"), Limits,
            TestContext.Current.CancellationToken);

        Assert.Equal(DecodeState.Unsupported, a.State);
        Assert.Null(a.PHash);
        Assert.Equal((1920, 5000L), (a.Width, a.DurationMs));
    }

    [Fact]
    public async Task Unreadable_video_is_unsupported()
    {
        var a = await Analyzer(video: new FakeVideoProbe(null, [1, 2, 3])).AnalyzeVideoAsync(Path.Combine(_dir, "v.mp4"), Limits,
            TestContext.Current.CancellationToken);

        Assert.Equal(new ImageAnalysis(null, null, null, null, null, null, false, DecodeState.Unsupported), a);
    }

    [Fact]
    public async Task Video_without_working_ffmpeg_is_unsupported()
    {
        // The same verdict as an unreadable file, though the file may be fine: plan Task 6b re-analyses unsupported files
        // once ffmpeg works. Both ways the app can lack it: no probe at all, and a probe over tools that are not Ready
        // (nothing may run: the fake runner fails the test if called).
        var unsupported = new ImageAnalysis(null, null, null, null, null, null, false, DecodeState.Unsupported);
        var ct = TestContext.Current.CancellationToken;
        var path = Path.Combine(_dir, "v.mp4");
        var missing = FfmpegTools.Locate(_dir, expected: null);
        Assert.Equal(FfmpegStatus.Missing, missing.Status);
        var runner = new FakeProcessRunner();

        Assert.Equal(unsupported, await Analyzer().AnalyzeVideoAsync(path, Limits, ct));
        Assert.Equal(unsupported, await Analyzer(video: new VideoProbe(missing, runner)).AnalyzeVideoAsync(path, Limits, ct));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Flat_video_frame_is_low_detail()
    {
        using var flat = Image.Black(160, 90, bands: 3).Linear([1.0], [90.0]).Cast(Enums.BandFormat.Uchar);
        var png = File.ReadAllBytes(TestImages.Save(flat, _dir, "flat.png"));

        var a = await Analyzer(video: new FakeVideoProbe(Clip, png)).AnalyzeVideoAsync(Path.Combine(_dir, "v.mp4"), Limits,
            TestContext.Current.CancellationToken);

        Assert.True(a.LowDetail);
        Assert.NotNull(a.PHash);
    }

    // The frame is decoded by libvips: it takes the gate (weighted like a streaming PNG of its size) and only then the marker.
    [Fact]
    public async Task Video_frame_decode_waits_for_the_gate_without_holding_the_marker()
    {
        var (png, _) = Frame();
        var (gate, hold) = await FullGate();
        var marker = new RecordingMarker();
        var path = Path.Combine(_dir, "v.mp4");
        var pending = Analyzer(gate, marker, new FakeVideoProbe(Clip, png)).AnalyzeVideoAsync(path, Limits, TestContext.Current.CancellationToken);

        Assert.False(pending.IsCompleted);
        Assert.Equal(0, marker.Open);
        hold.Dispose();
        var a = await pending.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(DecodeState.Ok, a.State);
        Assert.Equal(0, marker.Open);
        Assert.Equal(["enter", "exit", "enter", "exit"], marker.Log);   // the PNG header, then the decode
    }

    // Weight: 1,280 rows of 4 bytes a pixel at the frame's width, plus one RGBA frame (ffmpeg's PNG is at most 1024 px a side).
    [Fact]
    public async Task Video_frame_decode_is_weighted_by_its_size()
    {
        var (png, _) = Frame();
        var clip = Clip with { Width = 160, Height = 90 };   // the grab's own weight fits these budgets
        const long weight = 160L * 4 * 1280 + 160L * 90 * 4;
        var ct = TestContext.Current.CancellationToken;
        var path = Path.Combine(_dir, "v.mp4");

        // Budget equal to the weight with 1 byte held: waits, then runs.
        var tight = new DecodeMemoryGate(weight);
        var hold = await tight.EnterAsync(1, ct);
        var waiting = Analyzer(tight, video: new FakeVideoProbe(clip, png)).AnalyzeVideoAsync(path, Limits, ct);
        Assert.False(waiting.IsCompleted);
        hold.Dispose();
        Assert.NotNull((await waiting.WaitAsync(TimeSpan.FromSeconds(30), ct)).PHash);

        // One byte more budget: fits beside the held byte.
        var roomy = new DecodeMemoryGate(weight + 1);
        using var hold2 = await roomy.EnterAsync(1, ct);
        var done = await Analyzer(roomy, video: new FakeVideoProbe(clip, png)).AnalyzeVideoAsync(path, Limits, ct).WaitAsync(TimeSpan.FromSeconds(30), ct);
        Assert.NotNull(done.PHash);
    }

    // ---------------------------------------------------------------- t256 from the analysis read (Task 3)

    [Fact]
    public async Task Image_analysis_returns_t256_fit_in_256()
    {
        using var grey = Image.Gaussnoise(600, 400, seed: 4).Cast(Enums.BandFormat.Uchar);
        var p = TestImages.Save(grey, _dir, "wide.png");

        var a = await Analyzer().AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken);

        Assert.NotNull(a.Thumb);
        Assert.Equal(256, a.Thumb.Width);
        Assert.InRange(a.Thumb.Height, 170, 171);
        using var back = TestImages.Webp(a.Thumb);
        Assert.Equal(3, back.Bands);   // sRGB, also for a grey source
    }

    [Fact]
    public async Task Image_analysis_reads_the_phash_and_t256_inside_the_one_decode_marker()
    {
        using var img = PHashImages.Photo(400, 300, 8);
        var p = TestImages.Save(img, _dir, "one.png");
        var marker = new RecordingMarker();

        var a = await Analyzer(marker: marker).AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken);

        Assert.NotNull(a.Thumb);
        Assert.NotNull(a.PHash);
        Assert.Equal(["enter", "exit", "enter", "exit"], marker.Log);   // the probe, then the reads (pixel hash, pHash and t256)
    }

    // Review fix round 1: a t256 that fails to encode is dropped on its own; the hashes from the same read stay.
    [Fact]
    public async Task Failed_t256_encode_keeps_the_hashes()
    {
        using var img = Noise();
        var p = TestImages.Save(img, _dir, "enc.png");
        var analyzer = new MediaAnalyzer(new DecodeMemoryGate(), new NoMarker()) { EncodeThumb = _ => throw new VipsException("forced") };

        var a = await analyzer.AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken);

        Assert.Equal(DecodeState.Ok, a.State);
        Assert.NotNull(a.PixelHash);
        Assert.NotNull(a.PHash);
        Assert.Null(a.Thumb);
    }

    [Fact]
    public async Task Failed_video_t256_encode_keeps_the_phash()
    {
        using var img = Image.Gaussnoise(160, 90, seed: 6).Cast(Enums.BandFormat.Uchar);
        var png = File.ReadAllBytes(TestImages.Save(img, _dir, "frame160.png"));
        var analyzer = new MediaAnalyzer(new DecodeMemoryGate(), new NoMarker(), new FakeVideoProbe(Clip, png))
        {
            EncodeThumb = _ => throw new VipsException("forced"),
        };

        var a = await analyzer.AnalyzeVideoAsync(Path.Combine(_dir, "v.mp4"), Limits, TestContext.Current.CancellationToken);

        Assert.Equal(DecodeState.Ok, a.State);
        Assert.NotNull(a.PHash);
        Assert.Null(a.Thumb);
    }

    [Fact]
    public async Task Rotated_jpeg_t256_is_portrait()
    {
        using var img = TestImages.Solid(300, 200, 40, 160, 220);
        using var tagged = Rotated(img);
        var p = Path.Combine(_dir, "rot.jpg");
        tagged.Jpegsave(p);

        var a = await Analyzer().AnalyzeImageAsync(p, "jpg", Limits, TestContext.Current.CancellationToken);

        Assert.NotNull(a.Thumb);
        Assert.Equal(256, a.Thumb.Height);
        Assert.InRange(a.Thumb.Width, 170, 171);
        Assert.Equal((300, 200), (a.Width, a.Height));   // the stored size stays the file's own
    }

    [Fact]
    public async Task Animation_t256_is_first_frame()
    {
        using var red = TestImages.Solid(40, 30, 255, 0, 0);
        using var blue = TestImages.Solid(40, 30, 0, 0, 255);
        using var stacked = Image.Arrayjoin([red, blue], across: 1);
        using var anim = stacked.Mutate(m => { m.Set(GValue.GIntType, "page-height", 30); m.Set(GValue.ArrayIntType, "delay", new[] { 100, 100 }); });
        var p = TestImages.Save(anim, _dir, "anim.gif");

        var a = await Analyzer().AnalyzeImageAsync(p, "gif", Limits, TestContext.Current.CancellationToken);

        Assert.NotNull(a.Thumb);
        Assert.Equal((40, 30), (a.Thumb.Width, a.Thumb.Height));
        using var back = TestImages.Webp(a.Thumb);
        var px = back.Getpoint(20, 15);
        Assert.True(px[0] > 200 && px[2] < 60, $"not the red first frame: {string.Join(",", px)}");
    }

    [Fact]
    public async Task Small_image_is_not_upscaled()
    {
        using var img = Noise();
        var p = TestImages.Save(img, _dir, "small.png");

        var a = await Analyzer().AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken);

        Assert.Equal((64, 48), (a.Thumb?.Width, a.Thumb?.Height));
    }

    [Fact]
    public async Task No_t256_over_the_pixel_limit()
    {
        using var img = Noise();
        var p = TestImages.Save(img, _dir, "limit.gif");

        var a = await Analyzer().AnalyzeImageAsync(p, "gif", Limits with { PixelLimit = 100 }, TestContext.Current.CancellationToken);

        Assert.Equal((DecodeState.Ok, 64, 48), (a.State, a.Width, a.Height));
        Assert.Null(a.PHash);
        Assert.Null(a.Thumb);
    }

    [Fact]
    public async Task Video_analysis_returns_t256()
    {
        using var img = Image.Gaussnoise(640, 360, seed: 6).Cast(Enums.BandFormat.Uchar);
        var png = File.ReadAllBytes(TestImages.Save(img, _dir, "frame640.png"));

        var a = await Analyzer(video: new FakeVideoProbe(Clip, png)).AnalyzeVideoAsync(Path.Combine(_dir, "v.mp4"), Limits,
            TestContext.Current.CancellationToken);

        Assert.Equal(DecodeState.Ok, a.State);
        Assert.NotNull(a.Thumb);
        Assert.Equal((256, 144), (a.Thumb.Width, a.Thumb.Height));
        using var back = TestImages.Webp(a.Thumb);
        Assert.Equal(3, back.Bands);
    }

    [Fact]
    public async Task Video_without_frame_has_no_t256()
    {
        var a = await Analyzer(video: new FakeVideoProbe(Clip, null)).AnalyzeVideoAsync(Path.Combine(_dir, "v.mp4"), Limits,
            TestContext.Current.CancellationToken);

        Assert.Null(a.Thumb);
    }

    // ---------------------------------------------------------------- ffmpeg image decode fallback (Task 5)

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "formats", name);

    /// <summary>Noise as ffmpeg's RGBA output (alpha <paramref name="alpha"/>), and the same pixels as an RGB(A) PNG.</summary>
    private (byte[] Rgba, string Png) NoiseFrame(int w, int h, int alpha = 255)
    {
        using var grey = Image.Gaussnoise(w, h, seed: 9).Cast(Enums.BandFormat.Uchar);
        using var rgb = grey.Bandjoin(grey.Invert(), grey).Copy(interpretation: Enums.Interpretation.Srgb);
        using var rgba = rgb.Bandjoin(alpha);
        var png = Path.Combine(_dir, $"same-{w}x{h}-{alpha}.png");
        (alpha == 255 ? rgb : rgba).Pngsave(png);
        return (rgba.WriteToMemory<byte>(), png);
    }

    private string CopyFixture(string name, string? to = null)
    {
        var p = Path.Combine(_dir, to ?? name);
        File.Copy(Fixture(name), p, overwrite: true);
        return p;
    }

    [Fact]
    public async Task Bmp_that_libvips_cannot_open_is_decoded_by_the_ffmpeg_fallback()
    {
        using var ff = new FakeFfmpeg();
        var (rgba, png) = NoiseFrame(64, 48);
        ff.Answers(FakeFfmpeg.Probe(64, 48), rgba);
        var p = CopyFixture("sample.bmp", "a.bmp");

        var a = await Analyzer(fallback: ff.Decoder()).AnalyzeImageAsync(p, "bmp", Limits, TestContext.Current.CancellationToken);

        Assert.Equal((DecodeState.Ok, 64, 48, 1), (a.State, a.Width, a.Height, a.FrameCount));
        Assert.Equal($"ffmpeg/{FakeFfmpeg.DecoderVersion}/bmp", a.PixelHashDecoder);
        // The same pixels give the same hashes as the libvips path reading them from a PNG.
        Assert.Equal(PixelHashReader.Compute(png, ImageProbe.Read(png), Limits.PixelLimit, Limits.AnimationWorkCap), a.PixelHash);
        Assert.Equal(PHashReader.Compute(png)!.Value.Hash, a.PHash);
        Assert.NotNull(a.Thumb);
        Assert.Equal((64, 48), (a.Thumb.Width, a.Thumb.Height));
        using var back = TestImages.Webp(a.Thumb);
        Assert.Equal(3, back.Bands);   // an opaque alpha band is dropped
    }

    [Fact]
    public async Task Translucent_fallback_frame_keeps_alpha_in_the_t256()
    {
        using var ff = new FakeFfmpeg();
        var (rgba, _) = NoiseFrame(64, 48, alpha: 128);
        ff.Answers(FakeFfmpeg.Probe(64, 48), rgba);

        var a = await Analyzer(fallback: ff.Decoder()).AnalyzeImageAsync(CopyFixture("sample.bmp", "a.bmp"), "bmp", Limits,
            TestContext.Current.CancellationToken);

        Assert.NotNull(a.PixelHash);
        using var back = TestImages.Webp(a.Thumb!);
        Assert.Equal(4, back.Bands);
    }

    [Fact]
    public async Task Without_a_fallback_bmp_is_unsupported()
    {
        var a = await Analyzer().AnalyzeImageAsync(CopyFixture("sample.bmp"), "bmp", Limits, TestContext.Current.CancellationToken);

        Assert.Equal(DecodeState.Unsupported, a.State);
    }

    [Fact]
    public async Task Formats_outside_the_fallback_never_reach_ffmpeg()
    {
        using var ff = new FakeFfmpeg();
        using var img = Noise();
        var p = TestImages.Save(img, _dir, "t.png");
        var bytes = await File.ReadAllBytesAsync(p, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(p, bytes[..100], TestContext.Current.CancellationToken);

        var a = await Analyzer(fallback: ff.Decoder()).AnalyzeImageAsync(p, "png", Limits, TestContext.Current.CancellationToken);

        Assert.Equal(DecodeState.Unsupported, a.State);
        Assert.Empty(ff.Runner.Calls);
    }

    [Fact]
    public async Task Heic_that_libvips_cannot_decode_falls_back_with_the_header_icc()
    {
        using var ff = new FakeFfmpeg();
        var p3 = TestImages.DisplayP3ProfileBytes();
        var p = Path.Combine(_dir, "p3.heic");
        await File.WriteAllBytesAsync(p, HeifFiles.Build(crop: (16, 16), icc: p3), TestContext.Current.CancellationToken);
        Assert.Equal("heifload", ImageProbe.Read(p).Loader);   // libvips reads the header but has no HEVC decoder
        var (rgba, _) = NoiseFrame(16, 16);
        ff.Answers(FakeFfmpeg.Probe(16, 16, "hevc", nbFrames: "1", frameSideData: [FakeFfmpeg.Side("ICC profile")]), rgba);

        var a = await Analyzer(fallback: ff.Decoder()).AnalyzeImageAsync(p, "heic", Limits, TestContext.Current.CancellationToken);

        Assert.Equal((DecodeState.Ok, $"ffmpeg/{FakeFfmpeg.DecoderVersion}/hevc"), (a.State, a.PixelHashDecoder));
        Assert.Equal(new DecodedFrame(16, 16, rgba, true, $"ffmpeg/{FakeFfmpeg.DecoderVersion}/hevc", true, p3).ComputePixelHash(), a.PixelHash);
        Assert.NotNull(a.PHash);
        Assert.NotNull(a.Thumb);
    }

    [Fact]
    public async Task Unknown_icc_gives_the_fallback_no_pixel_hash_but_a_phash()
    {
        using var ff = new FakeFfmpeg();
        var (rgba, _) = NoiseFrame(64, 48);
        ff.Answers(FakeFfmpeg.Probe(64, 48, "jpegxl", frameSideData: [FakeFfmpeg.Side("ICC profile")]), rgba);

        var a = await Analyzer(fallback: ff.Decoder()).AnalyzeImageAsync(CopyFixture("sample.jxl"), "jxl", Limits,
            TestContext.Current.CancellationToken);

        Assert.Equal(DecodeState.Ok, a.State);
        Assert.Null(a.PixelHash);
        Assert.Null(a.PixelHashDecoder);
        Assert.NotNull(a.PHash);
        Assert.NotNull(a.Thumb);
    }

    [Fact]
    public async Task Multi_frame_fallback_has_a_phash_and_t256_but_no_pixel_hash()
    {
        using var ff = new FakeFfmpeg();
        var (rgba, _) = NoiseFrame(64, 48);
        ff.Answers(FakeFfmpeg.Probe(64, 48, "hevc", nbFrames: "5"), rgba);

        var a = await Analyzer(fallback: ff.Decoder()).AnalyzeImageAsync(CopyFixture("sample.heic"), "heic", Limits,
            TestContext.Current.CancellationToken);

        Assert.Equal((DecodeState.Ok, 5), (a.State, a.FrameCount));
        Assert.Null(a.PixelHash);
        Assert.NotNull(a.PHash);
        Assert.NotNull(a.Thumb);
    }

    [Fact]
    public async Task Fallback_over_the_pixel_limit_keeps_the_size_without_decoding()
    {
        using var ff = new FakeFfmpeg();
        ff.Answers(FakeFfmpeg.Probe(640, 480));

        var a = await Analyzer(fallback: ff.Decoder()).AnalyzeImageAsync(CopyFixture("sample.bmp"), "bmp", Limits with { PixelLimit = 640 * 480 - 1 },
            TestContext.Current.CancellationToken);

        Assert.Equal((DecodeState.Ok, 640, 480, 1), (a.State, a.Width, a.Height, a.FrameCount));
        Assert.Null(a.PixelHash);
        Assert.Null(a.PHash);
        Assert.Null(a.Thumb);
        Assert.Single(ff.Runner.Calls);   // the probe only
    }

    [Fact]
    public async Task Fallback_over_the_decode_memory_budget_is_not_decoded()
    {
        using var ff = new FakeFfmpeg();
        ff.Answers(FakeFfmpeg.Probe(64, 48));
        var gate = new DecodeMemoryGate(FfmpegImageDecoder.DecodePeakBytes(64, 48) - 1);

        var a = await Analyzer(gate, fallback: ff.Decoder()).AnalyzeImageAsync(CopyFixture("sample.bmp"), "bmp", Limits,
            TestContext.Current.CancellationToken);

        Assert.Equal((DecodeState.Ok, 64, 48), (a.State, a.Width, a.Height));
        Assert.Null(a.PixelHash);
        Assert.Null(a.PHash);
        Assert.Single(ff.Runner.Calls);
    }

    // ffmpeg's frame arrives in this process: the decode takes the gate (DecodePeakBytes: at least the RGBA frame plus the rows
    // libvips holds) before ffmpeg runs, and the marker only for libvips' shrink of the frame, never while waiting.
    [Fact]
    public async Task Fallback_decode_waits_for_the_gate_weighted_by_its_peak_without_holding_the_marker()
    {
        var ct = TestContext.Current.CancellationToken;
        var weight = FfmpegImageDecoder.GateBytes(64, 48);   // the frame here and ffmpeg's own canvases
        Assert.True(weight >= 64L * 48 * 4 + 64L * 4 * 1280);
        using var ff = new FakeFfmpeg();
        var (rgba, _) = NoiseFrame(64, 48);
        ff.Answers(FakeFfmpeg.Probe(64, 48), rgba);
        var p = CopyFixture("sample.bmp");

        var tight = new DecodeMemoryGate(weight);
        var hold = await tight.EnterAsync(1, ct);
        var marker = new RecordingMarker();
        var waiting = Analyzer(tight, marker, fallback: ff.Decoder()).AnalyzeImageAsync(p, "bmp", Limits, ct);
        Assert.False(waiting.IsCompleted);
        Assert.Single(ff.Runner.Calls);       // probed; ffmpeg's decode waits for the gate
        Assert.Equal(0, marker.Open);
        Assert.Equal(["enter", "exit"], marker.Log);   // libvips' header probe only
        hold.Dispose();
        var a = await waiting.WaitAsync(TimeSpan.FromSeconds(30), ct);
        Assert.NotNull(a.PixelHash);
        Assert.Equal(["enter", "exit", "enter", "exit"], marker.Log);   // then libvips' shrink of the frame

        // One byte more budget: fits beside the held byte.
        var roomy = new DecodeMemoryGate(weight + 1);
        using var hold2 = await roomy.EnterAsync(1, ct);
        ff.Answers(FakeFfmpeg.Probe(64, 48), rgba);
        var done = await Analyzer(roomy, fallback: ff.Decoder()).AnalyzeImageAsync(p, "bmp", Limits, ct).WaitAsync(TimeSpan.FromSeconds(30), ct);
        Assert.NotNull(done.PixelHash);
    }

    // Review r1 Important 1: the pixel hash reads the whole w*h*4 frame, so it runs while the fallback's lease is held.
    [Fact]
    public async Task Fallback_pixel_hash_is_computed_while_the_gate_lease_is_held()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ff = new FakeFfmpeg();
        var (rgba, _) = NoiseFrame(64, 48);
        ff.Answers(FakeFfmpeg.Probe(64, 48), rgba);
        var gate = new DecodeMemoryGate(FfmpegImageDecoder.DecodePeakBytes(64, 48));   // the fallback's lease fills it
        Task<IDisposable>? other = null;
        var enters = 0;
        // libvips cannot open the BMP (enter 1); its shrink of ffmpeg's frame (enter 2) runs under the lease: queue behind it.
        var marker = new RecordingMarker(onEnter: _ => { if (++enters == 2) other = gate.EnterAsync(1, ct); });
        bool? leaseHeldWhileHashing = null;
        var analyzer = new MediaAnalyzer(gate, marker, fallback: ff.Decoder())
        {
            PixelHashOf = frame =>
            {
                leaseHeldWhileHashing = other is { IsCompleted: false };
                return frame.ComputePixelHash();
            },
        };

        var a = await analyzer.AnalyzeImageAsync(CopyFixture("sample.bmp"), "bmp", Limits, ct);

        Assert.NotNull(a.PixelHash);
        Assert.True(leaseHeldWhileHashing);
        (await other!.WaitAsync(TimeSpan.FromSeconds(5), ct)).Dispose();
    }

    // Review r1 Minor 10: HEIC's libvips lease (header read, decode failed) is released before the fallback asks for its own.
    // The gate holds either lease alone but not both, so holding the first while asking for the second would never finish.
    [Fact]
    public async Task Heic_fallback_after_a_failed_libvips_decode_does_not_hold_both_leases()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ff = new FakeFfmpeg();
        var p = Path.Combine(_dir, "tight.heic");
        await File.WriteAllBytesAsync(p, HeifFiles.Build(crop: (16, 16)), ct);
        var libvipsPeak = ImageReads.DecodePeakBytes(ImageProbe.Read(p));
        var fallbackPeak = FfmpegImageDecoder.DecodePeakBytes(64, 64);   // the header claims the coded 64 x 64 (crop 16 x 16)
        var gate = new DecodeMemoryGate(Math.Max(libvipsPeak, fallbackPeak));
        var (rgba, _) = NoiseFrame(16, 16);
        ff.Answers(FakeFfmpeg.Probe(16, 16, "hevc", nbFrames: "1"), rgba);

        var a = await Analyzer(gate, fallback: ff.Decoder()).AnalyzeImageAsync(p, "heic", Limits, ct).WaitAsync(TimeSpan.FromSeconds(30), ct);

        Assert.Equal((DecodeState.Ok, $"ffmpeg/{FakeFfmpeg.DecoderVersion}/hevc"), (a.State, a.PixelHashDecoder));
        Assert.NotNull(a.PixelHash);
        Assert.NotNull(a.Thumb);
    }

    // Review r1 Important 2: the header's ICC profile is attached to ffmpeg's frame, so the t256 is converted to sRGB (and the
    // pHash taken) exactly as libvips' own path does for the same pixels in a file tagged with that profile.
    [Fact]
    public async Task Fallback_with_a_header_icc_converts_like_the_libvips_path()
    {
        var ct = TestContext.Current.CancellationToken;
        var p3 = TestImages.DisplayP3ProfileBytes();
        var (rgba, _) = NoiseFrame(16, 16);
        using var raw = NetVips.Image.NewFromMemory(rgba, 16, 16, 4, Enums.BandFormat.Uchar);
        using var rgb = raw.ExtractBand(0, n: 3).Copy(interpretation: Enums.Interpretation.Srgb);
        using var tagged = rgb.Mutate(m => m.Set(GValue.BlobType, "icc-profile-data", p3));
        var png = Path.Combine(_dir, "p3.png");
        tagged.Pngsave(png);
        var viaLibvips = await Analyzer().AnalyzeImageAsync(png, "png", Limits, ct);

        using var ff = new FakeFfmpeg();
        var heic = Path.Combine(_dir, "p3.heic");
        await File.WriteAllBytesAsync(heic, HeifFiles.Build(crop: (16, 16), icc: p3), ct);
        ff.Answers(FakeFfmpeg.Probe(16, 16, "hevc", nbFrames: "1", frameSideData: [FakeFfmpeg.Side("ICC profile")]), rgba);
        var viaFallback = await Analyzer(fallback: ff.Decoder()).AnalyzeImageAsync(heic, "heic", Limits, ct);

        Assert.Equal(viaLibvips.Thumb!.Data, viaFallback.Thumb!.Data);
        Assert.Equal(viaLibvips.PHash, viaFallback.PHash);
        // Not the untagged pixels passed through as sRGB.
        using var plain = new FakeFfmpeg();
        plain.Answers(FakeFfmpeg.Probe(16, 16, "bmp"), rgba);
        var untagged = await Analyzer(fallback: plain.Decoder()).AnalyzeImageAsync(CopyFixture("sample.bmp"), "bmp", Limits, ct);
        Assert.NotEqual(untagged.Thumb!.Data, viaFallback.Thumb.Data);
    }

    // Review r1 Minor 1: libvips read the HEIC header, ffprobe then failed: the header's size is kept, as before the fallback.
    [Fact]
    public async Task Heic_ffprobe_cannot_read_keeps_the_libvips_header_size()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ff = new FakeFfmpeg();
        var p = Path.Combine(_dir, "unprobed.heic");
        await File.WriteAllBytesAsync(p, HeifFiles.Build(crop: (16, 16)), ct);
        ff.Runner.Returns(new ProcessResult(1, [], "Invalid data", TimedOut: false));

        var a = await Analyzer(fallback: ff.Decoder()).AnalyzeImageAsync(p, "heic", Limits, ct);

        Assert.Equal((DecodeState.Unsupported, 16, 16, 1), (a.State, a.Width, a.Height, a.FrameCount));
        Assert.Null(a.PixelHash);
    }

    [Fact]
    public async Task Failed_fallback_decode_is_unsupported_and_keeps_the_probed_size()
    {
        using var ff = new FakeFfmpeg();
        ff.Answers(FakeFfmpeg.Probe(64, 48), new byte[10]);

        var a = await Analyzer(fallback: ff.Decoder()).AnalyzeImageAsync(CopyFixture("sample.bmp"), "bmp", Limits,
            TestContext.Current.CancellationToken);

        Assert.Equal((DecodeState.Unsupported, 64, 48), (a.State, a.Width, a.Height));
        Assert.Null(a.PixelHash);
        Assert.Null(a.Thumb);
    }

    [Fact]
    public async Task File_ffprobe_cannot_read_is_unsupported()
    {
        using var ff = new FakeFfmpeg();
        ff.Runner.Returns(new ProcessResult(1, [], "Invalid data", TimedOut: false));

        var a = await Analyzer(fallback: ff.Decoder()).AnalyzeImageAsync(CopyFixture("sample.bmp"), "bmp", Limits,
            TestContext.Current.CancellationToken);

        Assert.Equal(DecodeState.Unsupported, a.State);
        Assert.Null(a.Width);
    }

    // ---------------------------------------------------------------- vector (Task 6)

    private static readonly ImageAnalysis VectorUnsupported = new(null, null, null, null, null, null, false, DecodeState.Unsupported);

    // Spec §7.6: one render at 1,024 px on white feeds the pHash (low-detail rule) and the t256; no pixel hash. The size is
    // the SVG's own (libvips' header at scale 1), not the render's.
    [Fact]
    public async Task Vector_analysis_has_phash_and_t256_without_pixel_hash()
    {
        var svg = SvgFiles.Detailed(320, 240);
        var p = SvgFiles.Save(svg, _dir, "d.svg");

        var a = await Analyzer().AnalyzeVectorAsync(p, Limits, TestContext.Current.CancellationToken);

        Assert.Equal((DecodeState.Ok, 320, 240, 1), (a.State, a.Width, a.Height, a.FrameCount));
        Assert.Null(a.PixelHash);
        Assert.Null(a.PixelHashDecoder);
        Assert.False(a.LowDetail);
        Assert.NotNull(a.Thumb);
        Assert.Equal((256, 192), (a.Thumb.Width, a.Thumb.Height));
        using var render = SvgRenderer.Render(svg, SvgRenderer.RenderSide, SvgRenderer.Timeout)!;
        using var small = render.ThumbnailImage(256, height: 256, size: Enums.Size.Down);
        using var mem = small.CopyMemory();
        Assert.Equal(PHashReader.FromThumbnail(mem)!.Value.Hash, a.PHash);
    }

    [Fact]
    public async Task Flat_vector_is_low_detail()
    {
        var p = SvgFiles.Save(SvgFiles.Flat(100, 100), _dir, "flat.svg");

        var a = await Analyzer().AnalyzeVectorAsync(p, Limits, TestContext.Current.CancellationToken);

        Assert.Equal(DecodeState.Ok, a.State);
        Assert.NotNull(a.PHash);
        Assert.True(a.LowDetail);
    }

    // The render waits for the gate without the marker, then parses and draws inside it, weighted by
    // SvgRenderer.EstimateBytes; over the gate's whole budget nothing runs and the file is unsupported.
    [Fact]
    public async Task Vector_holds_marker_and_gate()
    {
        var svg = SvgFiles.HalfRed(200, 100);
        var p = SvgFiles.Save(svg, _dir, "held.svg");
        var ct = TestContext.Current.CancellationToken;
        var weight = SvgRenderer.EstimateBytes(svg, SvgPreScan.Scan(svg, SvgScanLimits.Default, TestContext.Current.CancellationToken));

        var tight = new DecodeMemoryGate(weight);
        var hold = await tight.EnterAsync(1, ct);
        var marker = new RecordingMarker(onEnter: key => Assert.Equal(p, key));
        var waiting = Analyzer(tight, marker).AnalyzeVectorAsync(p, Limits, ct);
        Assert.False(waiting.IsCompleted);
        Assert.Equal(0, marker.Open);
        hold.Dispose();
        var a = await waiting.WaitAsync(TimeSpan.FromSeconds(30), ct);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.Equal(["enter", "exit"], marker.Log);

        var small = new DecodeMemoryGate(weight - 1);
        var none = new RecordingMarker();
        Assert.Equal(VectorUnsupported, await Analyzer(small, none).AnalyzeVectorAsync(p, Limits, ct).WaitAsync(TimeSpan.FromSeconds(30), ct));
        Assert.Empty(none.Log);
    }

    [Fact]
    public async Task Vector_render_over_the_timeout_is_unsupported()
    {
        var p = SvgFiles.Save(SvgFiles.Slow(), _dir, "slow.svg");
        var analyzer = new MediaAnalyzer(new DecodeMemoryGate(), new NoMarker())
        {
            SvgTimeout = TimeSpan.FromMilliseconds(50), SvgLimits = SvgScanLimits.None, SvgSlots = new SemaphoreSlim(1, 1),
        };

        var a = await analyzer.AnalyzeVectorAsync(p, Limits, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Equal(VectorUnsupported, a);
    }

    // ts-ahp.31: the analysis waits for the font warm-up before its render timeout starts, and the App can start the
    // warm-up itself (at library open), with the analyzer's gate and slots.
    [Fact]
    public async Task Vector_analysis_waits_for_the_font_warm_up_before_its_timeout_starts()
    {
        var p = SvgFiles.Save(SvgFiles.HalfRed(20, 10), _dir, "after-warm-up.svg");
        var warmUp = new SvgFontWarmUp($"warm-up-{Guid.NewGuid():N}", TimeSpan.FromSeconds(60), SvgFiles.Slow());
        var slots = new SemaphoreSlim(1, 1);
        var analyzer = new MediaAnalyzer(new DecodeMemoryGate(), new NoMarker()) { SvgTimeout = TimeSpan.FromMilliseconds(300), SvgSlots = slots, SvgWarmUp = warmUp };
        _ = warmUp.WhenReady(new DecodeMemoryGate(), slots);   // under way, holding the only slot for about 2 s

        var a = await analyzer.AnalyzeVectorAsync(p, Limits, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(120),
            TestContext.Current.CancellationToken);

        Assert.Equal((DecodeState.Ok, 20, 10), (a.State, a.Width, a.Height));
    }

    [Fact]
    public async Task WarmUpSvgFontsAsync_runs_the_warm_up_with_the_analyzer_slots()
    {
        var slots = new SemaphoreSlim(1, 1);
        var warmUp = new SvgFontWarmUp($"warm-up-{Guid.NewGuid():N}", TimeSpan.FromSeconds(60), SvgFiles.Slow());
        var analyzer = new MediaAnalyzer(new DecodeMemoryGate(), new NoMarker()) { SvgSlots = slots, SvgWarmUp = warmUp };

        var warming = analyzer.WarmUpSvgFontsAsync(TestContext.Current.CancellationToken);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (slots.CurrentCount == 1 && !warming.IsCompleted && sw.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(5, TestContext.Current.CancellationToken);
        Assert.Equal(0, slots.CurrentCount);

        await warming.WaitAsync(TimeSpan.FromSeconds(120), TestContext.Current.CancellationToken);
        Assert.True(warmUp.WhenReady(new DecodeMemoryGate(), slots).IsCompletedSuccessfully);
        Assert.Equal(1, slots.CurrentCount);
    }

    // Fix round 1, I2: no render slot within the timeout is a distinct outcome: unsupported for now, analysed again later.
    [Fact]
    public async Task Vector_without_a_free_render_slot_is_busy()
    {
        var p = SvgFiles.Save(SvgFiles.HalfRed(10, 10), _dir, "busy.svg");
        var marker = new RecordingMarker();
        var analyzer = new MediaAnalyzer(new DecodeMemoryGate(), marker) { SvgTimeout = TimeSpan.FromMilliseconds(50), SvgSlots = new SemaphoreSlim(0, 1) };

        var a = await analyzer.AnalyzeVectorAsync(p, Limits, TestContext.Current.CancellationToken);

        Assert.Equal(VectorUnsupported with { Busy = true }, a);
        Assert.Empty(marker.Log);
    }

    // Fix round 1, C1: an SVG the pre-scan refuses is unsupported, not busy, and native code never sees it.
    [Fact]
    public async Task Vector_the_pre_scan_refuses_is_unsupported_without_native_work()
    {
        var p = SvgFiles.Save(Encoding.UTF8.GetBytes($"<svg xmlns=\"http://www.w3.org/2000/svg\"><text>{new string('x', 100_000)}</text></svg>"), _dir, "long.svg");
        var marker = new RecordingMarker();

        Assert.Equal(VectorUnsupported, await Analyzer(marker: marker).AnalyzeVectorAsync(p, Limits, TestContext.Current.CancellationToken));
        Assert.Empty(marker.Log);
    }

    [Fact]
    public async Task Vector_over_the_size_cap_is_unsupported_without_reading()
    {
        var p = Path.Combine(_dir, "big.svg");
        using (var f = File.Create(p))
        {
            f.SetLength(SvgRenderer.MaxBytes + 1);
        }

        var marker = new RecordingMarker();
        Assert.Equal(VectorUnsupported, await Analyzer(marker: marker).AnalyzeVectorAsync(p, Limits, TestContext.Current.CancellationToken));
        Assert.Empty(marker.Log);
    }

    [Fact]
    public async Task Broken_vector_is_unsupported()
    {
        var p = SvgFiles.Save("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\""u8.ToArray(), _dir, "cut.svg");

        Assert.Equal(VectorUnsupported, await Analyzer().AnalyzeVectorAsync(p, Limits, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Vector_cancelled_before_any_native_work()
    {
        var p = SvgFiles.Save(SvgFiles.HalfRed(10, 10), _dir, "c.svg");
        var marker = new RecordingMarker();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Analyzer(marker: marker).AnalyzeVectorAsync(p, Limits, new CancellationToken(true)));
        Assert.Empty(marker.Log);
    }

    // ---------------------------------------------------------------- capability (M1b Task 6b)

    [Fact]
    public void Capability_names_engines_and_versions()
    {
        using var ff = new FakeFfmpeg();
        var svg = $"svg/on/{SvgPreScan.RulesVersion}";
        var lib = $"{ThumbSpec.GeneratorVersion}|libvips/{VipsSetup.LibvipsVersion}";
        var gate = new DecodeMemoryGate();

        // The ffmpeg build comes from the tools the probe and the fallback run.
        var full = new MediaAnalyzer(gate, new NoMarker(), new VideoProbe(ff.Tools, ff.Runner), ff.Decoder());
        Assert.Equal($"{lib}|ffmpeg/{FakeFfmpeg.DecoderVersion}|video/on|fallback/on|{svg}", full.Capability);
        Assert.Equal($"{lib}|ffmpeg/{FakeFfmpeg.DecoderVersion}|video/off|fallback/on|{svg}",
            new MediaAnalyzer(gate, new NoMarker(), fallback: ff.Decoder()).Capability);
        Assert.Equal($"{lib}|ffmpeg/{FakeFfmpeg.DecoderVersion}|video/on|fallback/off|{svg}",
            new MediaAnalyzer(gate, new NoMarker(), new VideoProbe(ff.Tools, ff.Runner)).Capability);

        // Task 11b passes no probe and no fallback while ffmpeg is missing or changed: none of it counts.
        var none = new MediaAnalyzer(gate, new NoMarker());
        Assert.Equal($"{lib}|ffmpeg/none|video/off|fallback/off|{svg}", none.Capability);

        // Tools that are not Ready run nothing, so they name no build.
        var tampered = FfmpegTools.Locate(ff.Dir, new FfmpegManifest("9.1", "00", "00", "cfg"));
        Assert.Equal($"{lib}|ffmpeg/none|video/off|fallback/on|{svg}",
            new MediaAnalyzer(gate, new NoMarker(), fallback: new FfmpegImageDecoder(tampered, ff.Runner)).Capability);

        // A probe without tools (tests) reads videos all the same, so it changes the capability.
        Assert.Equal($"{lib}|ffmpeg/none|video/on|fallback/off|{svg}",
            new MediaAnalyzer(gate, new NoMarker(), new FakeVideoProbe(null, null)).Capability);
    }

    [Fact]
    public void Capability_is_computed_when_first_read()
    {
        var reads = 0;
        var analyzer = new MediaAnalyzer(new DecodeMemoryGate(), new NoMarker())
        {
            LibvipsVersionOf = () =>
            {
                reads++;
                return "x.y.z";
            },
        };
        Assert.Equal(0, reads);   // building an analyzer does not load libvips

        Assert.Contains("|libvips/x.y.z|", analyzer.Capability, StringComparison.Ordinal);
        Assert.Equal(analyzer.Capability, analyzer.Capability);
        Assert.Equal(1, reads);
    }
}
