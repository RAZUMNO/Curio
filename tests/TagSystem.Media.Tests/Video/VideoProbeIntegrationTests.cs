using NetVips;
using TagSystem.Core.Import;
using TagSystem.Media.Imaging;
using TagSystem.Media.Video;
using TagSystem.TestSupport;

namespace TagSystem.Media.Tests.Video;

/// <summary>The probe against a real ffmpeg (<see cref="TestFfmpeg"/>) and the committed fixtures.</summary>
public sealed class VideoProbeIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "video", name);

    private static VideoProbe Probe() => new(TestFfmpeg.Require(), new ProcessRunner());

    [Theory]
    [InlineData("tiny.mp4", 1000L, 64, 48, true, 10, "h264")]
    [InlineData("tiny.webm", 1000L, 64, 48, false, null, "vp9")]
    [InlineData("short.mp4", 400L, 64, 48, false, 4, "h264")]
    [InlineData("rotated.mp4", 400L, 48, 64, false, 4, "h264")]
    [InlineData("cover-first.mp4", 400L, 64, 48, false, 4, "h264")]   // stream 0 is cover art
    public async Task Every_fixture_probes_as_expected(string name, long duration, int width, int height, bool audio, int? frames, string codec)
    {
        var info = await Probe().ProbeAsync(Fixture(name), Ct);

        Assert.Equal(new VideoInfo(duration, width, height, audio, frames, codec), info);
    }

    [Theory]
    [InlineData("tiny.mp4", 100L)]
    [InlineData("tiny.webm", 100L)]
    [InlineData("short.mp4", 0L)]
    public async Task Frame_is_a_png_within_max_side(string name, long atMs)
    {
        var png = await Probe().GrabFramePngAsync(Fixture(name), atMs, 32, Ct);

        using var frame = Decode(png);
        Assert.Equal((32, 24), (frame.Width, frame.Height));
    }

    [Fact]
    public async Task Frame_is_never_upscaled()
    {
        using var frame = Decode(await Probe().GrabFramePngAsync(Fixture("tiny.mp4"), 0, 1024, Ct));

        Assert.Equal((64, 48), (frame.Width, frame.Height));
    }

    [Fact]
    public async Task Rotated_frame_is_portrait()
    {
        using var frame = Decode(await Probe().GrabFramePngAsync(Fixture("rotated.mp4"), 0, 1024, Ct));

        Assert.Equal((48, 64), (frame.Width, frame.Height));
    }

    [Fact]
    public async Task Cover_art_before_the_video_is_neither_probed_nor_grabbed()
    {
        // cover-first.mp4: stream 0 is a 16x16 PNG cover (attached_pic), stream 1 the 64x48 video.
        var probe = Probe();

        var info = await probe.ProbeAsync(Fixture("cover-first.mp4"), Ct);
        using var frame = Decode(await probe.GrabFramePngAsync(Fixture("cover-first.mp4"), 0, 1024, Ct));

        Assert.Equal((64, 48), (info!.Width, info.Height));
        Assert.Equal((64, 48), (frame.Width, frame.Height));
    }

    [Fact]
    public async Task Seek_past_the_end_falls_back_to_the_first_frame()
    {
        using var frame = Decode(await Probe().GrabFramePngAsync(Fixture("short.mp4"), 60_000, 1024, Ct));

        Assert.Equal((64, 48), (frame.Width, frame.Height));
    }

    [Fact]
    public async Task Broken_file_has_no_info_or_no_frame()
    {
        var probe = Probe();
        var info = await probe.ProbeAsync(Fixture("broken.mkv"), Ct);
        var frame = info is null ? null : await probe.GrabFramePngAsync(Fixture("broken.mkv"), VideoFrames.AutomaticFrameMs(info.DurationMs), 256, Ct);

        Assert.True(info is null || frame is null, $"broken.mkv probed as {info} and gave a {frame?.Length}-byte frame");
    }

    private static Image Decode(byte[]? png)
    {
        Assert.NotNull(png);
        VipsSetup.EnsureInitialized();
        var image = Image.NewFromBuffer(png, failOn: Enums.FailOn.Error);
        Assert.Equal("pngload_buffer", image.Get("vips-loader"));
        return image;
    }
}
