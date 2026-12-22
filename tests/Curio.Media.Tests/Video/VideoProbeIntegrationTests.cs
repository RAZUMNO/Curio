using NetVips;
using Curio.Core.Import;
using Curio.Media.Imaging;
using Curio.Media.Video;
using Curio.TestSupport;

namespace Curio.Media.Tests.Video;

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

    // Final review L-1: over 53.6 MP (8192 x 6784) the probe's pixel cap refused the file, so it was stored unsupported.
    [Theory]
    [InlineData("large.mp4", 1, "h264")]
    [InlineData("large.webm", null, "vp9")]
    public async Task A_video_over_the_frame_cap_is_probed_and_stored_without_a_thumbnail(string name, int? frames, string codec)
    {
        var probe = Probe();

        var info = await probe.ProbeAsync(Fixture(name), Ct);
        var analysis = await Analyzer(probe).AnalyzeVideoAsync(Fixture(name), Limits, Ct);

        Assert.Equal(new VideoInfo(1000, 8192, 6784, false, frames, codec), info);
        Assert.Equal((DecodeState.Ok, 8192, 6784, 1000L), (analysis.State, analysis.Width, analysis.Height, analysis.DurationMs));
        Assert.Null(analysis.Thumb);
    }

    [Fact]
    public async Task A_lower_pixel_limit_leaves_the_probe_and_only_drops_the_thumbnail()
    {
        var probe = new VideoProbe(TestFfmpeg.Require(), new ProcessRunner(), () => 1000);

        var analysis = await Analyzer(probe).AnalyzeVideoAsync(Fixture("tiny.mp4"), Limits with { PixelLimit = 1000 }, Ct);

        Assert.Equal((DecodeState.Ok, 64, 48, 10), (analysis.State, analysis.Width, analysis.Height, analysis.FrameCount));
        Assert.Null(analysis.Thumb);
    }

    private static readonly AnalysisLimits Limits = new(268_000_000, 2_000_000_000, 0.02);

    private static MediaAnalyzer Analyzer(VideoProbe probe) => new(new DecodeMemoryGate(), new NoMarker(), probe);

    private sealed class NoMarker : IDecodeMarker
    {
        public IDisposable Enter(string key) => new Noop();
        private sealed class Noop : IDisposable { public void Dispose() { } }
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
