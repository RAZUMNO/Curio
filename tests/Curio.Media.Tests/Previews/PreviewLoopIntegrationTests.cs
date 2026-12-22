using NetVips;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Media.Imaging;
using Curio.Media.Previews;
using Curio.Media.Video;
using Curio.TestSupport;

namespace Curio.Media.Tests.Previews;

/// <summary>Preview loops made with a real ffmpeg (<see cref="TestFfmpeg"/>).</summary>
public sealed class PreviewLoopIntegrationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-loopint-").FullName;

    static PreviewLoopIntegrationTests() => VipsSetup.EnsureInitialized();

    public void Dispose() => Directory.Delete(_dir, true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly FileType Mp4 = new("video/mp4", "mp4", MediaKind.Video);
    private static readonly FileType Webm = new("video/webm", "webm", MediaKind.Video);
    private static readonly FileType Png = new("image/png", "png", MediaKind.Image);

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "video", name);

    private static PreviewLoopMaker Maker() => new(new DecodeMemoryGate(), new RecordingMarker(), TestFfmpeg.Require(), new ProcessRunner());

    private static (int Width, int Height, int Frames) Read(EncodedThumb thumb)
    {
        using var img = Image.NewFromBuffer(thumb.Data, "n=-1");
        var height = img.Contains("page-height") ? (int)img.Get("page-height") : img.Height;
        return (img.Width, height, img.Height / height);
    }

    [Theory]
    [InlineData("tiny.mp4")]
    [InlineData("tiny.webm")]
    [InlineData("rotated.mp4")]
    [InlineData("cover-first.mp4")]
    public async Task Real_video_loop_has_frames(string name)
    {
        var tools = TestFfmpeg.Require();
        var info = (await new VideoProbe(tools, new ProcessRunner()).ProbeAsync(Fixture(name), Ct))!;

        var loop = await Maker().MakeAsync(Fixture(name), name.EndsWith("webm", StringComparison.Ordinal) ? Webm : Mp4, info.FrameCount,
            info.DurationMs, Ct);

        Assert.NotNull(loop);
        var expected = PreviewLoopMaker.Fit(info.Width!.Value, info.Height!.Value);
        Assert.Equal(expected, (loop.Width, loop.Height));
        Assert.Equal(expected, (Read(loop).Width, Read(loop).Height));
    }

    [Fact]
    public async Task A_stream_over_max_pixels_gives_no_frame()
    {
        var tools = TestFfmpeg.Require();
        var fixture = Fixture("tiny.mp4");   // 64 x 48

        Assert.NotNull(await new VideoProbe(tools, new ProcessRunner()).GrabFramePngAsync(fixture, 0, 256, Ct));
        Assert.Null(await new VideoProbe(tools, new ProcessRunner(), () => 100).GrabFramePngAsync(fixture, 0, 256, Ct));
    }

    [Fact]
    public async Task Broken_video_makes_no_loop()
    {
        Assert.Null(await Maker().MakeAsync(Fixture("broken.mkv"), new("video/x-matroska", "mkv", MediaKind.Video), null, null, Ct));
    }

    private string Apng(string name, int delayNumerator)
    {
        byte[] Frame(double value)
        {
            using var img = TestImages.Solid(400, 200, value, value, value);
            return img.PngsaveBuffer();
        }

        var apng = PngFiles.Apng(Frame(10), Frame(200));
        // fcTL: the delay numerator is at byte 20 of its data (the denominator 10 follows).
        foreach (var at in Enumerable.Range(0, apng.Length - 4).Where(i => apng.AsSpan(i, 4).SequenceEqual("fcTL"u8)))
        {
            apng[at + 4 + 20] = (byte)(delayNumerator >> 8);
            apng[at + 4 + 21] = (byte)delayNumerator;
            PngFiles.FixCrc(apng, at - 4);
        }

        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, apng);
        return path;
    }

    [Fact]
    public async Task Real_apng_loop_moves()
    {
        var loop = await Maker().MakeAsync(Apng("a.png", 2), Png, 1, null, Ct);

        Assert.NotNull(loop);
        // Two pictures of 200 ms each: the encoder keeps a picture that repeats once, with the longer delay.
        Assert.Equal((256, 128, 2), Read(loop));
        using var img = Image.NewFromBuffer(loop.Data, "n=-1");
        Assert.Equal([200, 200], (int[])img.Get("delay"));
    }

    [Fact]
    public async Task An_apng_frame_that_lasts_for_hours_is_cut_at_10_seconds_in_time()
    {
        // Without an output limit ffmpeg writes out the whole 6,553 s before it ends, past the frame timeout.
        var loop = await Maker().MakeAsync(Apng("e.png", 65535), Png, 2, null, Ct);

        Assert.NotNull(loop);
        Assert.Equal((256, 128, 1), Read(loop));   // one picture for the whole loop, which the encoder stores as a still
    }

    [Fact]
    public async Task An_apng_whose_frames_take_no_time_plays_at_10_frames_a_second()
    {
        var loop = await Maker().MakeAsync(Apng("z.png", 0), Png, 2, null, Ct);

        Assert.NotNull(loop);
        using var img = Image.NewFromBuffer(loop.Data, "n=-1");
        Assert.Equal([100, 100], (int[])img.Get("delay"));
    }
}
