using System.Security.Cryptography;
using System.Text;
using Curio.Core.Import;
using Curio.Media.Video;
using Curio.TestSupport;

namespace Curio.Media.Tests.Video;

public sealed class VideoProbeTests : IDisposable
{
    private static readonly string Ext = OperatingSystem.IsWindows() ? ".exe" : "";
    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 1, 2, 3];
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _dir = Directory.CreateTempSubdirectory("ts-probe-").FullName;
    private readonly FfmpegTools _tools;
    private readonly FakeProcessRunner _runner = new();

    public VideoProbeTests()
    {
        // Stand-in exes, checked against a manifest of their own hashes: Ready without running anything.
        var ffmpeg = Path.Combine(_dir, "ffmpeg" + Ext);
        var ffprobe = Path.Combine(_dir, "ffprobe" + Ext);
        File.WriteAllText(ffmpeg, "fake ffmpeg");
        File.WriteAllText(ffprobe, "fake ffprobe");
        _tools = FfmpegTools.Locate(_dir, new FfmpegManifest("9.1", Sha(ffmpeg), Sha(ffprobe), "cfg"));
        Assert.Equal(FfmpegStatus.Ready, _tools.Status);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private VideoProbe Probe() => new(_tools, _runner);

    private string Video(string name = "clip.mp4") => Path.Combine(_dir, name);

    private static string Recorded(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "video", "probe", name + ".json"));

    private static ProcessResult Ok(string json) => new(0, Encoding.UTF8.GetBytes(json), "", TimedOut: false);

    private static ProcessResult Empty => new(0, [], "", TimedOut: false);

    [Fact]
    public async Task A_chosen_time_without_a_frame_gives_none_instead_of_the_first_one()
    {
        _runner.Returns(Empty);
        _runner.Returns(Ok(""));   // never asked for

        Assert.Null(await ((IVideoProbe)Probe()).GrabExactFramePngAsync(Video(), 9_000, 768, Ct));

        Assert.Single(_runner.Calls);
    }

    [Fact]
    public async Task Probe_args_use_full_path_whitelist_and_file_prefix()
    {
        _runner.Returns(Ok(Recorded("tiny.mp4")));
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, Video());

        await Probe().ProbeAsync(relative, Ct);

        var call = Assert.Single(_runner.Calls);
        Assert.Equal(_tools.FfprobePath, call.Exe);
        Assert.True(Path.IsPathFullyQualified(call.Exe));
        Assert.Equal(["-v", "error", "-hide_banner", "-protocol_whitelist", "file,pipe", "-of", "json", "-show_format", "-show_streams",
            "-threads", "2", "-max_pixels", FfmpegMemory.MostGrabPixels.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "file:" + Path.GetFullPath(Video())], call.Args);
        Assert.Equal(VideoProbe.ProbeTimeout, call.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(10), VideoProbe.ProbeTimeout);
        Assert.Equal(4L << 20, call.MaxStdoutBytes);
    }

    [Theory]
    [InlineData("tiny.mp4", 1000L, 64, 48, true, 10, "h264")]
    [InlineData("tiny.webm", 1000L, 64, 48, false, null, "vp9")]
    [InlineData("short.mp4", 400L, 64, 48, false, 4, "h264")]
    [InlineData("rotated.mp4", 400L, 48, 64, false, 4, "h264")]
    [InlineData("cover-first.mp4", 400L, 64, 48, false, 4, "h264")]   // stream 0 is cover art
    public async Task Probe_parses_recorded_json(string name, long duration, int width, int height, bool audio, int? frames, string codec)
    {
        _runner.Returns(Ok(Recorded(name)));

        var info = await Probe().ProbeAsync(Video(name), Ct);

        Assert.Equal(new VideoInfo(duration, width, height, audio, frames, codec), info);
    }

    [Theory]
    [InlineData("90", 48, 64)]
    [InlineData("-90", 48, 64)]
    [InlineData("270", 48, 64)]
    [InlineData("180", 64, 48)]
    public async Task Probe_swaps_size_for_a_rotate_tag(string rotate, int width, int height)
    {
        // Older muxers write the rotation as a "rotate" tag instead of a display matrix.
        var json = Recorded("short.mp4").Replace("\"handler_name\": \"VideoHandler\"", $"\"handler_name\": \"VideoHandler\", \"rotate\": \"{rotate}\"",
            StringComparison.Ordinal);
        Assert.Contains("rotate", json, StringComparison.Ordinal);
        _runner.Returns(Ok(json));

        var info = await Probe().ProbeAsync(Video(), Ct);

        Assert.Equal((width, height), (info!.Width, info.Height));
    }

    [Fact]
    public async Task Probe_returns_null_on_timeout_or_nonzero_exit()
    {
        _runner.Returns(new ProcessResult(-1, Encoding.UTF8.GetBytes(Recorded("tiny.mp4")), "", TimedOut: true))
            .Returns(new ProcessResult(1, Encoding.UTF8.GetBytes(Recorded("tiny.mp4")), "Invalid data", TimedOut: false))
            .Returns(Ok("{\"streams\": [ {\"codec_type\": \"vid"));

        Assert.Null(await Probe().ProbeAsync(Video(), Ct));
        Assert.Null(await Probe().ProbeAsync(Video(), Ct));
        Assert.Null(await Probe().ProbeAsync(Video(), Ct));   // cut off: not JSON
    }

    [Theory]
    [InlineData("audio-only.m4a")]
    [InlineData("cover-art.m4a")]
    public async Task Probe_returns_null_without_a_video_stream(string name)
    {
        _runner.Returns(Ok(Recorded(name)));

        Assert.Null(await Probe().ProbeAsync(Video(name), Ct));
    }

    [Fact]
    public async Task Probe_and_frame_refuse_a_path_with_a_percent_sign()
    {
        // ffmpeg's image2 demuxer reads "%d" as a sequence pattern and would open sibling files.
        var path = Video("clip%d.mp4");
        using var trace = CapturingTraceListener.Attach();

        Assert.Null(await Probe().ProbeAsync(path, Ct));
        Assert.Null(await Probe().GrabFramePngAsync(path, 0, 256, Ct));

        Assert.Empty(_runner.Calls);
        Assert.Equal(2, trace.Lines.Count(l => l.Contains(path, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Probe_and_frame_run_nothing_when_the_tools_are_not_ready()
    {
        File.Delete(Path.Combine(_dir, "ffprobe" + Ext));
        var missing = FfmpegTools.Locate(_dir, expected: null);
        Assert.Equal(FfmpegStatus.Missing, missing.Status);
        var probe = new VideoProbe(missing, _runner);

        Assert.Null(await probe.ProbeAsync(Video(), Ct));
        Assert.Null(await probe.GrabFramePngAsync(Video(), 0, 256, Ct));
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public async Task A_lower_pixel_limit_bounds_the_frame_grab()
    {
        _runner.ReturnsStdout(Png);

        await new VideoProbe(_tools, _runner, () => 1_000_000).GrabFramePngAsync(Video(), 0, 256, Ct);

        var args = Assert.Single(_runner.Calls).Args.ToList();
        Assert.Equal("1000000", args[args.IndexOf("-max_pixels") + 1]);
        Assert.True(args.IndexOf("-max_pixels") < args.IndexOf("-i"));
    }

    [Fact]
    public async Task Frame_args_seek_and_scale()
    {
        _runner.ReturnsStdout(Png);

        var png = await Probe().GrabFramePngAsync(Video(), 1234, 512, Ct);

        Assert.Equal(Png, png);
        var call = Assert.Single(_runner.Calls);
        Assert.Equal(_tools.FfmpegPath, call.Exe);
        Assert.Equal(["-v", "error", "-nostdin", "-hide_banner", "-protocol_whitelist", "file,pipe", "-ss", "1.234",
            "-threads", "2", "-max_pixels", "53687091", "-i", "file:" + Path.GetFullPath(Video()), "-map", "0:V:0", "-frames:v", "1",
            "-vf", "scale=w='min(512,iw)':h='min(512,ih)':force_original_aspect_ratio=decrease",
            "-f", "image2pipe", "-c:v", "png", "-"], call.Args);
        Assert.Equal(VideoProbe.FrameTimeout, call.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(20), VideoProbe.FrameTimeout);
        Assert.Equal(64L << 20, call.MaxStdoutBytes);
    }

    [Theory]
    [InlineData(3840, 2160, 20)]
    [InlineData(2160, 3840, 20)]
    [InlineData(4096, 2160, 60)]
    [InlineData(7680, 4320, 60)]
    public async Task A_frame_grab_of_a_probed_video_waits_by_its_size(int width, int height, int seconds)
    {
        _runner.Returns(Ok($$"""{"streams":[{"codec_type":"video","width":{{width}},"height":{{height}}}]}"""))
            .Returns(Empty).ReturnsStdout(Png);
        var probe = Probe();
        await probe.ProbeAsync(Video(), Ct);

        await probe.GrabFramePngAsync(Video(), 9_000, 256, Ct);

        Assert.Equal([TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(seconds)], _runner.Calls.Skip(1).Select(c => c.Timeout));
    }

    [Fact]
    public async Task Frame_retries_at_zero_when_seek_returns_nothing()
    {
        _runner.Returns(Empty).ReturnsStdout(Png);

        var png = await Probe().GrabFramePngAsync(Video(), 90_000, 256, Ct);

        Assert.Equal(Png, png);
        Assert.Equal(["90", "0"], _runner.Calls.Select(c => c.Args[c.Args.ToList().IndexOf("-ss") + 1]));
    }

    [Fact]
    public async Task Frame_at_zero_is_not_retried()
    {
        _runner.Returns(Empty);

        Assert.Null(await Probe().GrabFramePngAsync(Video(), 0, 256, Ct));
        Assert.Single(_runner.Calls);
    }

    [Fact]
    public async Task Frame_returns_null_on_timeout_or_failure()
    {
        _runner.Returns(new ProcessResult(-1, Png, "", TimedOut: true))                // not retried: it already took 20 s
            .Returns(new ProcessResult(1, [], "decode error", TimedOut: false))          // retried at 0 ...
            .Returns(new ProcessResult(1, [], "decode error", TimedOut: false))          // ... and fails again
            .Returns(new ProcessResult(-1, Png, "", TimedOut: false));                   // output cut at the cap

        Assert.Null(await Probe().GrabFramePngAsync(Video(), 5000, 256, Ct));
        Assert.Null(await Probe().GrabFramePngAsync(Video(), 5000, 256, Ct));
        Assert.Null(await Probe().GrabFramePngAsync(Video(), 0, 256, Ct));
        Assert.Equal(4, _runner.Calls.Count);
    }

    [Theory]
    [InlineData(null, 0L)]
    [InlineData(0L, 0L)]
    [InlineData(400L, 0L)]
    [InlineData(999L, 0L)]
    [InlineData(1000L, 100L)]
    [InlineData(65_432L, 6_543L)]
    public void Automatic_frame_is_ten_percent_or_zero(long? duration, long expected) =>
        Assert.Equal(expected, VideoFrames.AutomaticFrameMs(duration));
}
