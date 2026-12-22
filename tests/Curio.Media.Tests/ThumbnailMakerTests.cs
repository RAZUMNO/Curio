using NetVips;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Media.Imaging;
using Curio.Media.Video;
using Curio.TestSupport;

namespace Curio.Media.Tests;

public sealed class ThumbnailMakerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-tm-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    static ThumbnailMakerTests() => VipsSetup.EnsureInitialized();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly FileType Png = new("image/png", "png", MediaKind.Image);
    private static readonly FileType Jpg = new("image/jpeg", "jpg", MediaKind.Image);
    private static readonly FileType Gif = new("image/gif", "gif", MediaKind.Image);
    private static readonly FileType Tiff = new("image/tiff", "tiff", MediaKind.Image);
    private static readonly FileType Mp4 = new("video/mp4", "mp4", MediaKind.Video);

    private static readonly VideoInfo Clip = new(5000, 1920, 1080, HasAudio: true, FrameCount: 150, VideoCodec: "h264");

    private static ThumbnailMaker Maker(DecodeMemoryGate? gate = null, IDecodeMarker? marker = null, IVideoProbe? video = null,
        long? pixelLimit = null, long? workCap = null, FfmpegImageDecoder? fallback = null) =>
        new(gate ?? new DecodeMemoryGate(), marker ?? new RecordingMarker(), video, fallback,
            pixelLimit: pixelLimit is { } limit ? () => limit : null,
            animationWorkCap: workCap is { } cap ? () => cap : null) { SvgSlots = new SemaphoreSlim(2, 2) };   // no slot shared with other tests

    private string NoisePng(string name, int w, int h)
    {
        using var grey = Image.Gaussnoise(w, h, seed: 12).Cast(Enums.BandFormat.Uchar);
        using var rgb = grey.Bandjoin(grey, grey).Copy(interpretation: Enums.Interpretation.Srgb);
        var p = Path.Combine(_dir, name);
        rgb.Pngsave(p, compression: 1);
        return p;
    }

    [Theory]
    [InlineData(ThumbSpec.LargeSide, 768, 576)]
    [InlineData(ThumbSpec.SmallSide, 256, 192)]
    public async Task Makes_768_from_a_large_image(int maxSide, int width, int height)
    {
        var p = NoisePng("large.png", 2000, 1500);

        var thumb = await Maker().MakeAsync(p, Png, maxSide, null, Ct);

        Assert.NotNull(thumb);
        Assert.Equal((width, height), (thumb.Width, thumb.Height));
        using var back = TestImages.Webp(thumb);
    }

    [Fact]
    public async Task Small_image_is_not_upscaled()
    {
        var p = NoisePng("small.png", 300, 200);

        var thumb = await Maker().MakeAsync(p, Png, ThumbSpec.LargeSide, null, Ct);

        Assert.Equal((300, 200), (thumb?.Width, thumb?.Height));
    }

    [Fact]
    public async Task Orientation_is_applied()
    {
        using var img = TestImages.Solid(300, 200, 40, 160, 220);
        using var tagged = img.Mutate(m => m.Set(GValue.GIntType, "orientation", 6));
        var p = Path.Combine(_dir, "rot.jpg");
        tagged.Jpegsave(p);

        var thumb = await Maker().MakeAsync(p, Jpg, ThumbSpec.SmallSide, null, Ct);

        Assert.NotNull(thumb);
        Assert.Equal(256, thumb.Height);
        Assert.InRange(thumb.Width, 170, 171);
    }

    private string ThreeFrameGif(int d0 = 100, int d1 = 200, int d2 = 300)
    {
        using var red = TestImages.Solid(40, 30, 255, 0, 0);
        using var green = TestImages.Solid(40, 30, 0, 255, 0);
        using var blue = TestImages.Solid(40, 30, 0, 0, 255);
        using var stacked = Image.Arrayjoin([red, green, blue], across: 1);
        using var anim = stacked.Mutate(m =>
        {
            m.Set(GValue.GIntType, "page-height", 30);
            m.Set(GValue.ArrayIntType, "delay", new[] { d0, d1, d2 });
        });
        return TestImages.Save(anim, _dir, $"rgb-{d0}-{d1}-{d2}.gif");
    }

    [Fact]
    public async Task Frame_delays_are_read_from_the_header_inside_the_marker()
    {
        var marker = new RecordingMarker();
        var maker = new ThumbnailMaker(new DecodeMemoryGate(), marker);

        var delays = await ((IThumbnailMaker)maker).ReadFrameDelaysAsync(ThreeFrameGif(), Gif, Ct);

        Assert.Equal([100, 200, 300], delays!);
        Assert.Equal(["enter", "exit"], marker.Log);
    }

    [Fact]
    public async Task Frame_delays_stop_at_the_frames_that_can_be_shown()
    {
        // 40 x 30 frames: a cap of 2,500 pixels shows frames 0 and 1.
        IThumbnailMaker maker = new ThumbnailMaker(new DecodeMemoryGate(), new RecordingMarker(), animationWorkCap: () => 2_500);

        Assert.Equal([100, 200], (await maker.ReadFrameDelaysAsync(ThreeFrameGif(), Gif, Ct))!);
    }

    [Fact]
    public async Task A_still_or_unreadable_file_has_no_frame_delays()
    {
        IThumbnailMaker maker = new ThumbnailMaker(new DecodeMemoryGate(), new RecordingMarker());
        using var img = TestImages.Solid(40, 30, 1, 2, 3);
        var still = TestImages.Save(img, _dir, "still.png");
        var broken = Path.Combine(_dir, "broken.gif");
        File.WriteAllBytes(broken, [.. "GIF89a"u8, 1, 2]);

        Assert.Null(await maker.ReadFrameDelaysAsync(still, Png, Ct));
        Assert.Null(await maker.ReadFrameDelaysAsync(broken, Gif, Ct));
    }

    /// <summary>0 red, 1 green, 2 blue: the channel that is lit in the middle of the thumbnail.</summary>
    private static int FrameShown(EncodedThumb? thumb)
    {
        Assert.NotNull(thumb);
        Assert.Equal((40, 30), (thumb.Width, thumb.Height));
        using var back = TestImages.Webp(thumb);
        var px = back.Getpoint(20, 15);
        var lit = Enumerable.Range(0, 3).Where(i => px[i] > 180).ToArray();
        Assert.Single(lit);
        Assert.All(Enumerable.Range(0, 3).Except(lit), i => Assert.True(px[i] < 80, string.Join(",", px)));
        return lit[0];
    }

    // Frames end at 100, 300 and 600 ms: atMs picks the frame on screen at that time; past the end, the last frame.
    [Theory]
    [InlineData(null, 0)]
    [InlineData(0L, 0)]
    [InlineData(99L, 0)]
    [InlineData(100L, 1)]
    [InlineData(150L, 1)]
    [InlineData(299L, 1)]
    [InlineData(300L, 2)]
    [InlineData(599L, 2)]
    [InlineData(10_000L, 2)]
    public async Task Animation_atMs_selects_frame(long? atMs, int frame)
    {
        var p = ThreeFrameGif();

        var thumb = await Maker().MakeAsync(p, Gif, ThumbSpec.LargeSide, atMs, Ct);

        Assert.Equal(frame, FrameShown(thumb));
    }

    // Delays of 10 ms or less count as 100 ms, as browsers show them (AnimationTiming): frames end at 100, 200 and 300 ms.
    [Theory]
    [InlineData(0, 50L, 0)]
    [InlineData(0, 150L, 1)]
    [InlineData(0, 250L, 2)]
    [InlineData(10, 99L, 0)]
    [InlineData(10, 100L, 1)]
    [InlineData(10, 299L, 2)]
    public async Task Tiny_delays_count_as_100_ms(int delay, long atMs, int frame)
    {
        var p = ThreeFrameGif(delay, delay, delay);

        var thumb = await Maker().MakeAsync(p, Gif, ThumbSpec.LargeSide, atMs, Ct);

        Assert.Equal(frame, FrameShown(thumb));
    }

    // Showing frame N decodes frames 0..N: (N + 1) x 1,200 pixels must stay within the work cap, else the last frame within it.
    [Theory]
    [InlineData(3600L, 2)]
    [InlineData(3599L, 1)]
    [InlineData(2400L, 1)]
    [InlineData(2399L, 0)]
    [InlineData(1L, 0)]
    public async Task Animation_frame_stays_within_the_work_cap(long workCap, int frame)
    {
        var p = ThreeFrameGif();

        var thumb = await Maker(workCap: workCap).MakeAsync(p, Gif, ThumbSpec.LargeSide, 10_000, Ct);

        Assert.Equal(frame, FrameShown(thumb));
    }

    [Fact]
    public async Task Video_uses_automatic_frame_when_atMs_is_null()
    {
        using var img = Image.Gaussnoise(640, 360, seed: 6).Cast(Enums.BandFormat.Uchar);
        var png = File.ReadAllBytes(TestImages.Save(img, _dir, "frame.png"));
        var probe = new FakeVideoProbe(Clip, png);
        var path = Path.Combine(_dir, "clip.mp4");

        var automatic = await Maker(video: probe).MakeAsync(path, Mp4, ThumbSpec.LargeSide, null, Ct);
        var chosen = await Maker(video: probe).MakeAsync(path, Mp4, ThumbSpec.SmallSide, 1234, Ct);

        Assert.Equal([(path, 500L, 768), (path, 1234L, 256)], probe.FrameRequests);   // 10% of 5 s, then the chosen time
        Assert.Equal((640, 360), (automatic?.Width, automatic?.Height));                // never upscaled
        Assert.Equal((256, 144), (chosen?.Width, chosen?.Height));                      // fit even if the frame comes bigger
    }

    [Fact]
    public async Task Video_without_ffmpeg_or_frame_renders_nothing()
    {
        var path = Path.Combine(_dir, "clip.mp4");
        using var img = Image.Gaussnoise(64, 48, seed: 6).Cast(Enums.BandFormat.Uchar);
        var jpeg = File.ReadAllBytes(TestImages.Save(img, _dir, "frame.jpg"));

        Assert.Null(await Maker().MakeAsync(path, Mp4, ThumbSpec.SmallSide, null, Ct));
        Assert.Null(await Maker(video: new FakeVideoProbe(null, null)).MakeAsync(path, Mp4, ThumbSpec.SmallSide, null, Ct));
        Assert.Null(await Maker(video: new FakeVideoProbe(Clip, null)).MakeAsync(path, Mp4, ThumbSpec.SmallSide, null, Ct));
        Assert.Null(await Maker(video: new FakeVideoProbe(Clip, jpeg)).MakeAsync(path, Mp4, ThumbSpec.SmallSide, null, Ct));   // not a PNG
    }

    [Fact]
    public async Task Video_thumbnail_from_the_real_ffmpeg_is_upright()
    {
        var probe = new VideoProbe(TestFfmpeg.Require(), new ProcessRunner());
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "video", "rotated.mp4");

        var thumb = await Maker(video: probe).MakeAsync(path, Mp4, ThumbSpec.SmallSide, null, Ct);

        Assert.Equal((48, 64), (thumb?.Width, thumb?.Height));   // displayed size of the rotated fixture
    }

    // The same refusal rules as the analysis: over the pixel limit only a bounded shrink-on-load read (baseline JPEG, WebP) runs.
    [Fact]
    public async Task Refuses_over_the_pixel_limit()
    {
        var png = NoisePng("limit.png", 64, 48);
        using var img = TestImages.Solid(64, 48, 1, 2, 3);
        var jpg = Path.Combine(_dir, "limit.jpg");
        img.Jpegsave(jpg);

        Assert.Null(await Maker(pixelLimit: 100).MakeAsync(png, Png, ThumbSpec.SmallSide, null, Ct));
        Assert.NotNull(await Maker(pixelLimit: 100).MakeAsync(jpg, Jpg, ThumbSpec.SmallSide, null, Ct));
        Assert.NotNull(await Maker(pixelLimit: 64 * 48).MakeAsync(png, Png, ThumbSpec.SmallSide, null, Ct));
    }

    [Fact]
    public async Task Refuses_over_the_gate_budget()
    {
        var p = NoisePng("budget.png", 64, 48);
        var marker = new RecordingMarker();

        var thumb = await Maker(new DecodeMemoryGate(1000), marker).MakeAsync(p, Png, ThumbSpec.SmallSide, null, Ct);

        Assert.Null(thumb);
        Assert.Equal(["enter", "exit"], marker.Log);   // the probe only
    }

    [Fact]
    public async Task Refuses_float_samples_wrong_loaders_and_broken_files()
    {
        using var grey = Image.Gaussnoise(32, 32, seed: 3);
        using var f = grey.Cast(Enums.BandFormat.Float).Copy(interpretation: Enums.Interpretation.Bw);
        var tif = Path.Combine(_dir, "f.tif");
        f.Tiffsave(tif);
        var png = NoisePng("ok.png", 32, 32);
        var cut = Path.Combine(_dir, "cut.png");
        File.WriteAllBytes(cut, File.ReadAllBytes(png)[..100]);

        Assert.Null(await Maker().MakeAsync(tif, Tiff, ThumbSpec.SmallSide, null, Ct));
        Assert.Null(await Maker().MakeAsync(png, Jpg, ThumbSpec.SmallSide, null, Ct));
        Assert.Null(await Maker().MakeAsync(cut, Png, ThumbSpec.SmallSide, null, Ct));
        Assert.Null(await Maker().MakeAsync(Path.Combine(_dir, "missing.png"), Png, ThumbSpec.SmallSide, null, Ct));
    }

    [Fact]
    public async Task Other_kinds_render_nothing()
    {
        var p = NoisePng("any.png", 32, 32);

        Assert.Null(await Maker().MakeAsync(p, Png with { Kind = MediaKind.Other }, ThumbSpec.SmallSide, null, Ct));
    }

    // ---------------------------------------------------------------- vector (Task 6)

    private static readonly FileType Svg = new("image/svg+xml", "svg", MediaKind.Vector);

    // Spec §7.6: the same render as the analysis (longest side 1,024 px, transparency on white), fit in maxSide.
    [Theory]
    [InlineData(ThumbSpec.LargeSide, 768, 384)]
    [InlineData(ThumbSpec.SmallSide, 256, 128)]
    [InlineData(2048, 1024, 512)]   // never above the render's size
    public async Task Svg_renders_fit_on_white(int maxSide, int width, int height)
    {
        var p = SvgFiles.Save(SvgFiles.HalfRed(200, 100), _dir, "half.svg");

        var thumb = await Maker().MakeAsync(p, Svg, maxSide, null, Ct);

        Assert.NotNull(thumb);
        Assert.Equal((width, height), (thumb.Width, thumb.Height));
        using var img = Image.NewFromBuffer(thumb.Data);
        Assert.Equal(3, img.Bands);   // flattened: no alpha
        Assert.All(img.Getpoint(width - 4, height / 2), v => Assert.True(v >= 250, $"{v}"));
        var red = img.Getpoint(4, height / 2);
        Assert.True(red[0] >= 240 && red[1] <= 20 && red[2] <= 20, string.Join(",", red));
    }

    [Fact]
    public async Task Svg_render_waits_for_the_gate_then_holds_the_marker()
    {
        var p = SvgFiles.Save(SvgFiles.HalfRed(200, 100), _dir, "gate.svg");
        var gate = new DecodeMemoryGate();
        var hold = await gate.EnterAsync(gate.BudgetBytes, Ct);
        var marker = new RecordingMarker(onEnter: key => Assert.Equal(p, key));

        var pending = Maker(gate, marker).MakeAsync(p, Svg, ThumbSpec.LargeSide, null, Ct);
        Assert.False(pending.IsCompleted);
        Assert.Equal(0, marker.Open);
        hold.Dispose();
        var thumb = await pending.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.NotNull(thumb);
        Assert.Equal(["enter", "exit"], marker.Log);
    }

    [Fact]
    public async Task Svg_that_cannot_render_gives_nothing()
    {
        var cut = SvgFiles.Save("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\""u8.ToArray(), _dir, "cut.svg");
        var big = Path.Combine(_dir, "big.svg");
        using (var f = File.Create(big))
        {
            f.SetLength(SvgRenderer.MaxBytes + 1);
        }

        Assert.Null(await Maker().MakeAsync(cut, Svg, ThumbSpec.LargeSide, null, Ct));
        Assert.Null(await Maker().MakeAsync(big, Svg, ThumbSpec.LargeSide, null, Ct));
        Assert.Null(await Maker().MakeAsync(Path.Combine(_dir, "missing.svg"), Svg, ThumbSpec.LargeSide, null, Ct));
    }

    // ts-ahp.31: the thumbnail's render waits for the font warm-up before its timeout starts.
    [Fact]
    public async Task Svg_thumbnail_waits_for_the_font_warm_up_before_its_timeout_starts()
    {
        var p = SvgFiles.Save(SvgFiles.HalfRed(200, 100), _dir, "after-warm-up.svg");
        var warmUp = new SvgFontWarmUp($"warm-up-{Guid.NewGuid():N}", TimeSpan.FromSeconds(60), SvgFiles.Slow());
        var slots = new SemaphoreSlim(1, 1);
        var maker = new ThumbnailMaker(new DecodeMemoryGate(), new RecordingMarker()) { SvgSlots = slots, SvgTimeout = TimeSpan.FromMilliseconds(300), SvgWarmUp = warmUp };
        _ = warmUp.WhenReady(new DecodeMemoryGate(), slots);   // under way, holding the only slot for about 2 s

        Assert.NotNull(await maker.MakeAsync(p, Svg, ThumbSpec.LargeSide, null, Ct).WaitAsync(TimeSpan.FromSeconds(120), Ct));
    }

    // Fix round 1, I2: no render slot free within the timeout is "no thumbnail now", not a failure: the next request renders.
    [Fact]
    public async Task Svg_without_a_free_render_slot_gives_nothing_now_and_renders_later()
    {
        var p = SvgFiles.Save(SvgFiles.HalfRed(200, 100), _dir, "busy.svg");
        var slots = new SemaphoreSlim(0, 1);
        var marker = new RecordingMarker();
        var maker = new ThumbnailMaker(new DecodeMemoryGate(), marker) { SvgSlots = slots, SvgTimeout = TimeSpan.FromMilliseconds(50) };

        Assert.Null(await maker.MakeAsync(p, Svg, ThumbSpec.LargeSide, null, Ct));
        Assert.Empty(marker.Log);
        slots.Release();
        Assert.NotNull(await maker.MakeAsync(p, Svg, ThumbSpec.LargeSide, null, Ct));
    }

    // Fix round 1, C1: what the pre-scan refuses gets no thumbnail and reaches no native code.
    [Fact]
    public async Task Svg_the_pre_scan_refuses_gives_nothing_without_native_work()
    {
        var p = SvgFiles.Save(System.Text.Encoding.UTF8.GetBytes("<!DOCTYPE svg [<!ENTITY a \"b\">]><svg xmlns=\"http://www.w3.org/2000/svg\" width=\"9\" height=\"9\"/>"),
            _dir, "entity.svg");
        var marker = new RecordingMarker();

        Assert.Null(await Maker(marker: marker).MakeAsync(p, Svg, ThumbSpec.LargeSide, null, Ct));
        Assert.Empty(marker.Log);
    }

    // The decode runs inside the marker: the file is overwritten as soon as the marker is left, so a pixel read that
    // happened after it (a lazy pipeline evaluated outside) would see zeros and fail.
    [Fact]
    public async Task Holds_the_marker_while_decoding()
    {
        var p = NoisePng("held.png", 600, 400);
        var length = new FileInfo(p).Length;
        var exits = 0;
        var marker = new RecordingMarker(onExit: key =>
        {
            Assert.Equal(p, key);
            if (++exits == 2) File.WriteAllBytes(key, new byte[length]);
        });

        var thumb = await Maker(marker: marker).MakeAsync(p, Png, ThumbSpec.SmallSide, null, Ct);

        Assert.NotNull(thumb);
        Assert.Equal((256, 171), (thumb.Width, thumb.Height));
        Assert.Equal(["enter", "exit", "enter", "exit"], marker.Log);   // the probe, then the decode
    }

    [Fact]
    public async Task Waits_for_the_gate_without_holding_the_marker()
    {
        var p = NoisePng("wait.png", 64, 48);
        var gate = new DecodeMemoryGate();
        var hold = await gate.EnterAsync(gate.BudgetBytes, Ct);
        var marker = new RecordingMarker();

        var pending = Maker(gate, marker).MakeAsync(p, Png, ThumbSpec.SmallSide, null, Ct);
        Assert.False(pending.IsCompleted);
        Assert.Equal(0, marker.Open);
        hold.Dispose();
        var thumb = await pending.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.NotNull(thumb);
        Assert.Equal(0, marker.Open);
    }

    [Fact]
    public async Task Video_frame_decode_takes_the_gate_and_the_marker()
    {
        using var img = Image.Gaussnoise(160, 90, seed: 7).Cast(Enums.BandFormat.Uchar);
        var png = File.ReadAllBytes(TestImages.Save(img, _dir, "frame.png"));
        var gate = new DecodeMemoryGate();
        var hold = await gate.EnterAsync(gate.BudgetBytes, Ct);
        var marker = new RecordingMarker();
        var path = Path.Combine(_dir, "v.mp4");

        var pending = Maker(gate, marker, new FakeVideoProbe(Clip, png)).MakeAsync(path, Mp4, ThumbSpec.SmallSide, null, Ct);
        Assert.False(pending.IsCompleted);
        Assert.Equal(0, marker.Open);
        hold.Dispose();
        var thumb = await pending.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal((160, 90), (thumb?.Width, thumb?.Height));
        Assert.Equal(["enter", "exit", "enter", "exit"], marker.Log);   // the PNG header, then the decode
    }

    // ---------------------------------------------------------------- ffmpeg image decode fallback (Task 5)

    private static readonly FileType Bmp = new("image/bmp", "bmp", MediaKind.Image);
    private static readonly FileType Heic = new("image/heic", "heic", MediaKind.Image);

    private string Fixture(string name)
    {
        var p = Path.Combine(_dir, name);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "formats", name), p, overwrite: true);
        return p;
    }

    private static byte[] NoiseRgba(int w, int h)
    {
        using var grey = Image.Gaussnoise(w, h, seed: 4).Cast(Enums.BandFormat.Uchar);
        using var rgba = grey.Bandjoin(grey, grey, 255);
        return rgba.WriteToMemory<byte>();
    }

    [Fact]
    public async Task Bmp_renders_through_the_ffmpeg_fallback()
    {
        using var ff = new FakeFfmpeg();
        ff.Answers(FakeFfmpeg.Probe(640, 480), NoiseRgba(640, 480));
        var marker = new RecordingMarker();

        var thumb = await Maker(marker: marker, fallback: ff.Decoder()).MakeAsync(Fixture("sample.bmp"), Bmp, ThumbSpec.SmallSide, null, Ct);

        Assert.NotNull(thumb);
        Assert.Equal((256, 192), (thumb.Width, thumb.Height));
        using var back = TestImages.Webp(thumb);
        Assert.Equal(["enter", "exit", "enter", "exit"], marker.Log);   // libvips' header probe, then its shrink of the frame
        Assert.Equal(0, marker.Open);
    }

    [Fact]
    public async Task Heic_libvips_cannot_decode_renders_through_the_fallback()
    {
        using var ff = new FakeFfmpeg();
        ff.Answers(FakeFfmpeg.Probe(16, 16, "hevc", nbFrames: "1"), NoiseRgba(16, 16));

        var thumb = await Maker(fallback: ff.Decoder()).MakeAsync(Fixture("sample.heic"), Heic, ThumbSpec.LargeSide, null, Ct);

        Assert.Equal((16, 16), (thumb?.Width, thumb?.Height));
    }

    // Review r1 Important 2: libvips reads the HEIC header's ICC profile (inside the marker) and the fallback's frame carries it,
    // so the thumbnail is converted to sRGB exactly as libvips renders the same pixels from a file tagged with that profile.
    [Fact]
    public async Task Heic_fallback_thumbnail_is_converted_with_the_header_icc_like_libvips()
    {
        var p3 = TestImages.DisplayP3ProfileBytes();
        using var grey = Image.Gaussnoise(16, 16, seed: 4).Cast(Enums.BandFormat.Uchar);
        using var rgb = grey.Bandjoin(grey.Invert(), grey).Copy(interpretation: Enums.Interpretation.Srgb);
        using var rgba = rgb.Bandjoin(255);
        var pixels = rgba.WriteToMemory<byte>();
        using var tagged = rgb.Mutate(m => m.Set(GValue.BlobType, "icc-profile-data", p3));
        var png = Path.Combine(_dir, "p3.png");
        tagged.Pngsave(png);
        var viaLibvips = await Maker().MakeAsync(png, Png, ThumbSpec.LargeSide, null, Ct);

        using var ff = new FakeFfmpeg();
        var heic = Path.Combine(_dir, "p3.heic");
        await File.WriteAllBytesAsync(heic, HeifFiles.Build(crop: (16, 16), icc: p3), Ct);
        ff.Answers(FakeFfmpeg.Probe(16, 16, "hevc", nbFrames: "1", frameSideData: [FakeFfmpeg.Side("ICC profile")]), pixels);
        var marker = new RecordingMarker();
        var viaFallback = await Maker(marker: marker, fallback: ff.Decoder()).MakeAsync(heic, Heic, ThumbSpec.LargeSide, null, Ct);

        Assert.Equal(viaLibvips!.Data, viaFallback!.Data);
        Assert.Equal(0, marker.Open);
        // libvips' header probe, its failed decode, its read of the header's profile, then its shrink of ffmpeg's frame.
        Assert.Equal(["enter", "exit", "enter", "exit", "enter", "exit", "enter", "exit"], marker.Log);
    }

    [Fact]
    public async Task Fallback_over_the_pixel_limit_renders_nothing()
    {
        using var ff = new FakeFfmpeg();
        ff.Answers(FakeFfmpeg.Probe(640, 480));

        Assert.Null(await Maker(pixelLimit: 640 * 480 - 1, fallback: ff.Decoder()).MakeAsync(Fixture("sample.bmp"), Bmp, ThumbSpec.SmallSide, null, Ct));
        Assert.Single(ff.Runner.Calls);
    }

    [Fact]
    public async Task Failed_fallback_renders_nothing()
    {
        using var ff = new FakeFfmpeg();
        ff.Answers(FakeFfmpeg.Probe(640, 480), new byte[7]);

        Assert.Null(await Maker(fallback: ff.Decoder()).MakeAsync(Fixture("sample.bmp"), Bmp, ThumbSpec.SmallSide, null, Ct));
    }

    [Fact]
    public async Task Without_a_fallback_bmp_renders_nothing()
    {
        Assert.Null(await Maker().MakeAsync(Fixture("sample.bmp"), Bmp, ThumbSpec.SmallSide, null, Ct));
    }
}
