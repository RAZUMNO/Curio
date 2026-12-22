using System.Text.Json.Nodes;
using NetVips;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Media.Imaging;
using Curio.Media.Previews;
using Curio.Media.Video;
using Curio.TestSupport;

namespace Curio.Media.Tests.Previews;

public sealed class PreviewLoopMakerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-loop-").FullName;
    private readonly FakeFfmpeg _ffmpeg = new();

    static PreviewLoopMakerTests() => VipsSetup.EnsureInitialized();

    public void Dispose()
    {
        _ffmpeg.Dispose();
        Directory.Delete(_dir, true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly FileType Gif = new("image/gif", "gif", MediaKind.Image);
    private static readonly FileType Webp = new("image/webp", "webp", MediaKind.Image);
    private static readonly FileType Png = new("image/png", "png", MediaKind.Image);
    private static readonly FileType Jpg = new("image/jpeg", "jpg", MediaKind.Image);
    private static readonly FileType Mp4 = new("video/mp4", "mp4", MediaKind.Video);

    private PreviewLoopMaker Maker(DecodeMemoryGate? gate = null, IDecodeMarker? marker = null, bool ffmpeg = true,
        long? pixelLimit = null, long? workCap = null) =>
        new(gate ?? new DecodeMemoryGate(), marker ?? new RecordingMarker(), ffmpeg ? _ffmpeg.Tools : null, _ffmpeg.Runner,
            pixelLimit is { } p ? () => p : null, workCap is { } c ? () => c : null);

    /// <summary>An animation of solid frames, each clearly unlike its neighbours.</summary>
    private string Animation(string name, int w, int h, int frames, int delayMs, int? orientation = null)
    {
        var pages = new Image[frames];
        try
        {
            for (var i = 0; i < frames; i++)
            {
                using var black = Image.Black(w, h, bands: 3);
                using var lit = black + new double[] { i * 67 % 251, i * 131 % 241, i * 29 % 239 };
                pages[i] = lit.Cast(Enums.BandFormat.Uchar);
            }

            using var stack = Image.Arrayjoin(pages, across: 1);
            using var srgb = stack.Copy(interpretation: Enums.Interpretation.Srgb);
            using var tagged = srgb.Mutate(m =>
            {
                m.Set(GValue.GIntType, "page-height", h);
                m.Set(GValue.ArrayIntType, "delay", Enumerable.Repeat(delayMs, frames).ToArray());
                m.Set(GValue.GIntType, "loop", 1);   // plays once: the loop must still repeat for ever
                if (orientation is { } o) m.Set(GValue.GIntType, "orientation", o);
            });
            var path = Path.Combine(_dir, name);
            tagged.WriteToFile(path);
            return path;
        }
        finally
        {
            foreach (var page in pages) page?.Dispose();
        }
    }

    private static (int Width, int Height, int Frames, int[] Delays, int Loop) Read(EncodedThumb thumb)
    {
        using var img = Image.NewFromBuffer(thumb.Data, "n=-1");
        var height = img.Contains("page-height") ? (int)img.Get("page-height") : img.Height;
        var pages = img.Contains("n-pages") ? (int)img.Get("n-pages") : 1;
        return (img.Width, height, pages, img.Contains("delay") ? (int[])img.Get("delay") : [],
            img.Contains("loop") ? (int)img.Get("loop") : -1);
    }

    [Fact]
    public async Task Gif_loop_is_10fps_and_fits_256()
    {
        var p = Animation("a.gif", 600, 300, 40, 50);

        var loop = await Maker().MakeAsync(p, Gif, 40, null, Ct);

        Assert.NotNull(loop);
        Assert.Equal((256, 128), (loop.Width, loop.Height));
        var back = Read(loop);
        Assert.Equal((256, 128, 20, 0), (back.Width, back.Height, back.Frames, back.Loop));
        Assert.Equal(Enumerable.Repeat(100, 20), back.Delays);
        using var img = Image.NewFromBuffer(loop.Data);
        Assert.False(img.Contains("exif-data"));
        Assert.False(img.Contains("icc-profile-data"));
    }

    [Fact]
    public async Task Cuts_at_10_seconds()
    {
        var p = Animation("long.gif", 40, 30, 150, 100);

        var loop = await Maker().MakeAsync(p, Gif, 150, null, Ct);

        var back = Read(loop!);
        Assert.Equal((40, 30, 100), (back.Width, back.Height, back.Frames));
        Assert.Equal(10_000, back.Delays.Sum());
    }

    [Fact]
    public async Task A_30_fps_animation_loops_its_first_10_seconds()
    {
        var p = Animation("fast.gif", 40, 30, 400, 30);   // 12 s

        var loop = await Maker().MakeAsync(p, Gif, 400, null, Ct);

        Assert.Equal(10_000, Read(loop!).Delays.Sum());
    }

    [Fact]
    public void At_most_600_source_frames_are_read_for_at_most_100_loop_frames()
    {
        var (frames, ticks) = PreviewLoopMaker.Timing([.. Enumerable.Repeat(11, 2000)], 1, long.MaxValue);

        Assert.Equal(600, frames);
        Assert.Equal(66, ticks.Length);   // 600 x 11 ms = 6.6 s
        Assert.InRange(ticks[^1], 590, 599);
    }

    [Theory]
    [InlineData(0, 20)]       // no delay plays as 100 ms, as browsers do
    [InlineData(5000, 100)]   // 2 x 5 s: capped at 10 s, each frame repeated
    [InlineData(16_000_000, 100)]   // the longest a WebP can hold
    public async Task Extreme_delays_stay_bounded(int delayMs, int expectedTicks)
    {
        var frames = delayMs == 0 ? 20 : 2;
        var p = Animation("odd.webp", 32, 32, frames, delayMs);

        var loop = await Maker().MakeAsync(p, Webp, frames, null, Ct);

        var back = Read(loop!);
        Assert.True(back.Frames <= expectedTicks);
        // A first frame that outlasts the whole loop leaves one picture, which the encoder stores as a still.
        Assert.Equal(delayMs >= 10_000 ? 0 : expectedTicks * 100, back.Delays.Sum());
    }

    [Fact]
    public async Task Webp_animation_loop()
    {
        var p = Animation("a.webp", 300, 600, 8, 200);

        var loop = await Maker().MakeAsync(p, Webp, 8, null, Ct);

        var back = Read(loop!);
        Assert.Equal((128, 256, 0), (back.Width, back.Height, back.Loop));
        Assert.Equal(1600, back.Delays.Sum());
    }

    [Fact]
    public async Task Rotated_animation_is_turned_frame_by_frame()
    {
        var p = Animation("rot.webp", 120, 60, 6, 100, orientation: 6);

        var loop = await Maker().MakeAsync(p, Webp, 6, null, Ct);

        var back = Read(loop!);
        Assert.Equal((60, 120, 6), (back.Width, back.Height, back.Frames));
    }

    [Fact]
    public async Task Stills_and_other_types_make_no_loop()
    {
        using var img = TestImages.Solid(64, 48, 1, 2, 3);
        var jpg = Path.Combine(_dir, "s.jpg");
        img.Jpegsave(jpg);
        var png = Path.Combine(_dir, "s.png");
        img.Pngsave(png);
        var gif = Path.Combine(_dir, "s.gif");
        img.Gifsave(gif);

        Assert.Null(await Maker().MakeAsync(jpg, Jpg, 1, null, Ct));
        Assert.Null(await Maker().MakeAsync(png, Png, 1, null, Ct));
        Assert.Null(await Maker().MakeAsync(gif, Gif, 1, null, Ct));
        Assert.Null(await Maker().MakeAsync(gif, new FileType("image/svg+xml", "svg", MediaKind.Vector), 1, null, Ct));
        Assert.Empty(_ffmpeg.Runner.Calls);
    }

    [Fact]
    public async Task A_broken_or_vanished_animation_makes_no_loop()
    {
        var whole = Animation("t.gif", 200, 200, 20, 100);
        var bytes = File.ReadAllBytes(whole);
        var cut = Path.Combine(_dir, "cut.gif");
        File.WriteAllBytes(cut, bytes[..(bytes.Length / 2)]);
        var junk = Path.Combine(_dir, "junk.webp");
        File.WriteAllBytes(junk, [1, 2, 3, 4]);

        // A GIF cut short keeps the frames that are whole (libvips counts only those), or makes none.
        if (await Maker().MakeAsync(cut, Gif, 20, null, Ct) is { } partial) Assert.InRange(Read(partial).Delays.Sum(), 100, 1900);
        Assert.Null(await Maker().MakeAsync(junk, Webp, 2, null, Ct));
        Assert.Null(await Maker().MakeAsync(Path.Combine(_dir, "gone.gif"), Gif, 2, null, Ct));
    }

    [Fact]
    public async Task The_work_cap_bounds_the_frames_decoded()
    {
        var p = Animation("w.gif", 100, 100, 30, 100);

        var loop = await Maker(workCap: 5 * 100 * 100).MakeAsync(p, Gif, 30, null, Ct);

        Assert.Equal(500, Read(loop!).Delays.Sum());
    }

    [Fact]
    public async Task Respects_gate_and_marker()
    {
        var p = Animation("g.gif", 200, 200, 10, 100);
        var marker = new RecordingMarker();

        Assert.NotNull(await Maker(marker: marker).MakeAsync(p, Gif, 10, null, Ct));
        Assert.NotEmpty(marker.Log);
        Assert.Equal(0, marker.Open);

        Assert.Null(await Maker(gate: new DecodeMemoryGate(1024)).MakeAsync(p, Gif, 10, null, Ct));

        // The decode waits for the gate, and holds no marker while it waits.
        var gate = new DecodeMemoryGate();
        var waiting = new RecordingMarker();
        Task<EncodedThumb?> made;
        using (await gate.EnterAsync(gate.BudgetBytes, Ct))
        {
            made = Task.Run(() => Maker(gate: gate, marker: waiting).MakeAsync(p, Gif, 10, null, Ct), Ct);
            await Task.Delay(300, Ct);
            Assert.False(made.IsCompleted);
            Assert.Equal(0, waiting.Open);
        }

        Assert.NotNull(await made);
    }

    [Fact]
    public async Task Cancellation_throws()
    {
        var p = Animation("c.gif", 50, 50, 4, 100);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Maker().MakeAsync(p, Gif, 4, null, cancelled.Token));
    }

    // ---- ffmpeg

    private static ProcessResult ProbeOf(int width, int height, double? seconds, int rotation = 0)
    {
        var stream = new JsonObject { ["index"] = 0, ["codec_type"] = "video", ["codec_name"] = "h264", ["width"] = width, ["height"] = height };
        if (rotation != 0)
            stream["side_data_list"] = new JsonArray(FakeFfmpeg.Side("Display Matrix", ("rotation", rotation)));
        var format = new JsonObject();
        if (seconds is { } s) format["duration"] = s.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return FakeFfmpeg.Json(new JsonObject { ["streams"] = new JsonArray(stream), ["format"] = format });
    }

    private static byte[] Frames(int w, int h, int count)
    {
        var bytes = new byte[w * h * 4 * count];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = i % 4 == 3 ? (byte)255 : (byte)(i / (w * h * 4) * 37);
        return bytes;
    }

    private static string Value(FakeProcessRunner.Call call, string option) => call.Args[call.Args.ToList().IndexOf(option) + 1];

    private static readonly string PixelLimit =
        new Curio.Core.Library.LibrarySettings().PixelLimit.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // What the default budget leaves for ffmpeg's canvases beside this process' copies of the frames of the runs.
    private static string CanvasLimit(int width, int height, int framesPerRun, int runs) =>
        ((new DecodeMemoryGate().BudgetBytes - 5L * width * height * 4 * framesPerRun * runs) / (5 * 4))
        .ToString(System.Globalization.CultureInfo.InvariantCulture);

    private IReadOnlyList<FakeProcessRunner.Call> Ffmpegs => [.. _ffmpeg.Runner.Calls.Where(c => c.Exe == _ffmpeg.Tools.FfmpegPath)];

    [Theory]
    [InlineData(60.0, new[] { "12", "24", "36", "48" })]
    [InlineData(8.0, new[] { "1.6", "4.8" })]
    [InlineData(1.5, new[] { "0" })]
    [InlineData(null, new[] { "0" })]
    public async Task Video_moments_by_duration(double? seconds, string[] expected)
    {
        _ffmpeg.Runner.Returns(ProbeOf(512, 256, seconds));
        foreach (var _ in expected) _ffmpeg.Runner.Returns(FakeFfmpeg.Ok(Frames(256, 128, 10)));

        var loop = await Maker().MakeAsync(Path.Combine(_dir, "v.mp4"), Mp4, null, seconds is { } s ? (long)(s * 1000) : null, Ct);

        Assert.Equal(expected, Ffmpegs.Select(c => Value(c, "-ss")));
        var back = Read(loop!);
        Assert.Equal((256, 128, 0), (back.Width, back.Height, back.Loop));
        Assert.Equal(expected.Length * 1000, back.Delays.Sum());
    }

    [Fact]
    public async Task Video_arguments_are_bounded()
    {
        var path = Path.Combine(_dir, "v.mp4");
        _ffmpeg.Runner.Returns(ProbeOf(1920, 1080, 1.0)).Returns(FakeFfmpeg.Ok(Frames(256, 144, 10)));

        await Maker().MakeAsync(path, Mp4, null, 1000, Ct);

        var call = Assert.Single(Ffmpegs);
        Assert.Equal(["-v", "error", "-nostdin", "-hide_banner", "-protocol_whitelist", "file,pipe", "-ss", "0", "-t", "1", "-threads", "2", "-max_pixels", CanvasLimit(256, 144, 10, 1), "-i", "file:" + path,
            "-map", "0:V:0", "-an", "-vf", "fps=10,scale=256:144", "-frames:v", "10", "-f", "rawvideo", "-pix_fmt", "rgba", "-"], call.Args);
        Assert.Equal(TimeSpan.FromSeconds(20), call.Timeout);
        Assert.Equal(256 * 144 * 4 * 10 + 1, call.MaxStdoutBytes);
    }

    [Theory]
    [InlineData(100, 50, 0, 100, 50)]        // never upscaled
    [InlineData(1920, 1080, 90, 144, 256)]   // the probe's size as displayed
    [InlineData(65535, 1, 0, 256, 1)]
    [InlineData(65535, 800, 0, 256, 3)]      // 52 MP: just within what the budget leaves for the canvases
    public async Task Video_frame_size_fits_256(int w, int h, int rotation, int outW, int outH)
    {
        _ffmpeg.Runner.Returns(ProbeOf(w, h, 1.0, rotation)).Returns(FakeFfmpeg.Ok(Frames(outW, outH, 1)));

        var loop = await Maker().MakeAsync(Path.Combine(_dir, "v.mp4"), Mp4, null, 1000, Ct);

        Assert.Equal((outW, outH), (loop?.Width, loop?.Height));
        Assert.Contains($"scale={outW}:{outH}", Value(Assert.Single(Ffmpegs), "-vf"));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(-5, 100)]
    [InlineData(65535, 65535)]   // over the pixel limit
    public async Task A_video_of_an_impossible_size_is_not_decoded(int w, int h)
    {
        _ffmpeg.Runner.Returns(ProbeOf(w, h, 5));

        Assert.Null(await Maker().MakeAsync(Path.Combine(_dir, "v.mp4"), Mp4, null, 5000, Ct));
        Assert.Empty(Ffmpegs);
    }

    [Fact]
    public async Task Output_that_is_not_whole_frames_is_left_out()
    {
        _ffmpeg.Runner.Returns(ProbeOf(64, 32, 8))
            .Returns(FakeFfmpeg.Ok(new byte[64 * 32 * 4 + 3]))
            .Returns(FakeFfmpeg.Ok(Frames(64, 32, 3)));

        var loop = await Maker().MakeAsync(Path.Combine(_dir, "v.mp4"), Mp4, null, 8000, Ct);

        Assert.Equal(300, Read(loop!).Delays.Sum());
    }

    // A clock the fake ffmpeg moves on by what each run "takes".
    private sealed class ManualTime : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }

    private sealed class SlowRuns(IProcessRunner inner, ManualTime time, TimeSpan each) : IProcessRunner
    {
        public async Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, long maxStdoutBytes, CancellationToken ct)
        {
            var result = await inner.RunAsync(exe, args, timeout, maxStdoutBytes, ct);
            if (args.Contains("rawvideo")) time.Advance(each);
            return result;
        }
    }

    [Theory]
    [InlineData(3840, 2160, 20)]
    [InlineData(7680, 4320, 60)]
    public async Task A_loop_moment_waits_by_the_videos_size(int w, int h, int seconds)
    {
        _ffmpeg.Runner.Returns(ProbeOf(w, h, 1.0)).Returns(FakeFfmpeg.Ok(Frames(256, 144, 10)));

        await Maker().MakeAsync(Path.Combine(_dir, "v.mp4"), Mp4, null, 1000, Ct);

        Assert.Equal(TimeSpan.FromSeconds(seconds), Assert.Single(Ffmpegs).Timeout);
    }

    [Fact]
    public async Task The_moments_of_a_large_video_share_two_minutes()
    {
        var time = new ManualTime();
        _ffmpeg.Runner.Returns(ProbeOf(7680, 4320, 60)).Returns(FakeFfmpeg.Ok(Frames(256, 144, 10)))
            .Returns(FakeFfmpeg.Ok(Frames(256, 144, 10))).Returns(FakeFfmpeg.Ok(Frames(256, 144, 10)));
        var maker = new PreviewLoopMaker(new DecodeMemoryGate(), new RecordingMarker(), _ffmpeg.Tools,
            new SlowRuns(_ffmpeg.Runner, time, TimeSpan.FromSeconds(50))) { Time = time };

        var loop = await maker.MakeAsync(Path.Combine(_dir, "v.mp4"), Mp4, null, 60_000, Ct);

        // 50 s each: the third gets the 20 s left, and there is no fourth.
        Assert.Equal([60, 60, 20], Ffmpegs.Select(c => (int)c.Timeout.TotalSeconds));
        Assert.Equal(3000, Read(loop!).Delays.Sum());
    }

    [Fact]
    public async Task A_timeout_stops_and_makes_no_loop()
    {
        _ffmpeg.Runner.Returns(ProbeOf(64, 32, 60)).Returns(new ProcessResult(-1, [], "", TimedOut: true));
        var marker = new RecordingMarker();

        Assert.Null(await Maker(marker: marker).MakeAsync(Path.Combine(_dir, "v.mp4"), Mp4, null, 60_000, Ct));
        Assert.Single(Ffmpegs);
        Assert.Equal(0, marker.Open);
    }

    [Fact]
    public async Task A_timeout_at_a_later_moment_keeps_the_moments_before_it()
    {
        _ffmpeg.Runner.Returns(ProbeOf(64, 32, 8)).Returns(FakeFfmpeg.Ok(Frames(64, 32, 3)))
            .Returns(new ProcessResult(-1, [], "", TimedOut: true));

        var loop = await Maker().MakeAsync(Path.Combine(_dir, "v.mp4"), Mp4, null, 8000, Ct);

        Assert.Equal(300, Read(loop!).Delays.Sum());
    }

    private sealed class NoSuchTool : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, long maxStdoutBytes, CancellationToken ct) =>
            Task.FromException<ProcessResult>(new System.ComponentModel.Win32Exception(2));
    }

    [Fact]
    public async Task An_ffmpeg_that_cannot_be_started_makes_no_loop()
    {
        var maker = new PreviewLoopMaker(new DecodeMemoryGate(), new RecordingMarker(), _ffmpeg.Tools, new NoSuchTool());

        Assert.Null(await maker.MakeAsync(Path.Combine(_dir, "v.mp4"), Mp4, null, 1000, Ct));
        Assert.Null(await maker.MakeAsync(Apng(), Png, 2, null, Ct));
    }

    [Fact]
    public async Task The_encode_runs_inside_the_marker_and_can_be_cancelled()
    {
        var p = Animation("e.gif", 256, 256, 40, 100);
        var marker = new RecordingMarker();
        using var cancel = new CancellationTokenSource();
        var open = -1;
        var maker = new PreviewLoopMaker(new DecodeMemoryGate(), marker, null, _ffmpeg.Runner)
        {
            BeforeEncode = image =>
            {
                open = marker.Open;
                image.SignalConnect(Enums.Signals.Eval, (_, _) => cancel.Cancel());   // once the encode is under way
            },
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => maker.MakeAsync(p, Gif, 40, null, cancel.Token));
        Assert.Equal(1, open);
        Assert.Equal(0, marker.Open);
    }

    [Fact]
    public async Task A_cancel_during_the_read_of_an_animation_stops_it()
    {
        var p = Animation("r.gif", 400, 400, 60, 100);
        var marker = new RecordingMarker();
        using var cancel = new CancellationTokenSource();
        var furthest = 0;
        var maker = new PreviewLoopMaker(new DecodeMemoryGate(), marker, null, _ffmpeg.Runner)
        {
            BeforeRead = image => image.SignalConnect(Enums.Signals.Eval, (_, progress) =>
            {
                furthest = Math.Max(furthest, progress.Percent);
                cancel.Cancel();
            }),
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => maker.MakeAsync(p, Gif, 60, null, cancel.Token));
        Assert.InRange(furthest, 0, 99);
        Assert.Equal(0, marker.Open);
    }

    private sealed class NeverEnds : IProcessRunner
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, long maxStdoutBytes, CancellationToken ct)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public async Task A_cancel_during_a_running_ffmpeg_stops_it_and_frees_the_gate()
    {
        var gate = new DecodeMemoryGate();
        var marker = new RecordingMarker();
        var runner = new NeverEnds();
        using var cancel = new CancellationTokenSource();
        var made = new PreviewLoopMaker(gate, marker, _ffmpeg.Tools, runner).MakeAsync(Apng(), Png, 2, null, cancel.Token);
        await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => made);
        (await gate.EnterAsync(gate.BudgetBytes, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct)).Dispose();
        Assert.Equal(0, marker.Open);
    }

    [Fact]
    public async Task Frames_from_ffmpeg_are_encoded_inside_the_marker()
    {
        var marker = new RecordingMarker();
        var open = -1;
        _ffmpeg.Runner.ReturnsStdout(Frames(256, 128, 2));
        var maker = new PreviewLoopMaker(new DecodeMemoryGate(), marker, _ffmpeg.Tools, _ffmpeg.Runner) { BeforeEncode = _ => open = marker.Open };

        Assert.NotNull(await maker.MakeAsync(Apng(), Png, 2, null, Ct));
        Assert.Equal(1, open);
    }

    [Fact]
    public async Task A_duration_that_lies_falls_back_to_the_start()
    {
        _ffmpeg.Runner.Returns(ProbeOf(64, 32, 1000))
            .ReturnsStdout([]).ReturnsStdout([]).ReturnsStdout([]).ReturnsStdout([])
            .ReturnsStdout(Frames(64, 32, 2));

        var loop = await Maker().MakeAsync(Path.Combine(_dir, "v.mp4"), Mp4, null, 1_000_000, Ct);

        Assert.NotNull(loop);
        Assert.Equal("0", Value(Ffmpegs[^1], "-ss"));
    }

    [Fact]
    public async Task A_video_waits_for_the_gate_before_ffmpeg_runs()
    {
        var gate = new DecodeMemoryGate();
        _ffmpeg.Runner.Returns(ProbeOf(64, 32, 1)).ReturnsStdout(Frames(64, 32, 2));
        Task<EncodedThumb?> made;
        using (await gate.EnterAsync(gate.BudgetBytes, Ct))
        {
            made = Task.Run(() => Maker(gate: gate).MakeAsync(Path.Combine(_dir, "v.mp4"), Mp4, null, 1000, Ct), Ct);
            await Task.Delay(300, Ct);
            Assert.Empty(Ffmpegs);
        }

        Assert.NotNull(await made);
        _ffmpeg.Runner.Returns(ProbeOf(64, 32, 1));
        Assert.Null(await Maker(gate: new DecodeMemoryGate(1024)).MakeAsync(Path.Combine(_dir, "v.mp4"), Mp4, null, 1000, Ct));
        Assert.Single(Ffmpegs);
    }

    private string Apng()
    {
        byte[] Frame(double value)
        {
            using var img = TestImages.Solid(400, 200, value, value, value);
            return img.PngsaveBuffer();
        }

        var path = Path.Combine(_dir, "a.png");
        File.WriteAllBytes(path, PngFiles.Apng(Frame(10), Frame(200)));
        return path;
    }

    [Fact]
    public async Task Apng_uses_ffmpeg()
    {
        var path = Apng();
        _ffmpeg.Runner.ReturnsStdout(Frames(256, 128, 2));

        var loop = await Maker().MakeAsync(path, Png, 1, null, Ct);

        var back = Read(loop!);
        Assert.Equal((256, 128, 2), (back.Width, back.Height, back.Frames));
        var call = Assert.Single(_ffmpeg.Runner.Calls);
        Assert.Equal(["-v", "error", "-nostdin", "-hide_banner", "-protocol_whitelist", "file,pipe", "-t", "10", "-f", "apng", "-default_fps", "10", "-threads", "2", "-max_pixels", CanvasLimit(256, 128, 100, 1), "-i", "file:" + path,
            "-map", "0:V:0", "-an", "-vf", "fps=10,scale=256:128", "-t", "10", "-frames:v", "100", "-f", "rawvideo", "-pix_fmt", "rgba", "-"], call.Args);
    }

    [Fact]
    public async Task An_apng_whose_canvases_are_over_the_budget_starts_no_process()
    {
        // 4000 x 4000: the loop's own frames fit the budget, ffmpeg's RGBA canvases (256 MB) do not.
        var still = File.ReadAllBytes(PngFiles.ZeroPng(_dir, "z.png", 4000, 4000, 8, 6));
        var path = Path.Combine(_dir, "big.png");
        File.WriteAllBytes(path, PngFiles.Apng(still, still));

        Assert.Null(await Maker(gate: new DecodeMemoryGate(200L << 20)).MakeAsync(path, Png, 2, null, Ct));
        Assert.Empty(_ffmpeg.Runner.Calls);
    }

    [Fact]
    public async Task A_video_whose_canvases_are_over_the_budget_is_not_decoded()
    {
        _ffmpeg.Runner.Returns(ProbeOf(4000, 4000, 1));

        Assert.Null(await Maker(gate: new DecodeMemoryGate(200L << 20)).MakeAsync(Path.Combine(_dir, "v.mp4"), Mp4, null, 1000, Ct));
        Assert.Empty(Ffmpegs);
    }

    [Fact]
    public async Task No_ffmpeg_skips_video()
    {
        var apng = Apng();
        var maker = Maker(ffmpeg: false);
        var video = Path.Combine(_dir, "v.mp4");

        Assert.Null(await maker.MakeAsync(video, Mp4, null, 5000, Ct));
        Assert.Null(await maker.MakeAsync(apng, Png, 1, null, Ct));
        Assert.Empty(_ffmpeg.Runner.Calls);
        Assert.True(maker.LacksDecoder(video, Mp4));
        Assert.True(maker.LacksDecoder(apng, Png));
        Assert.False(Maker().LacksDecoder(video, Mp4));
        var gif = Animation("n.gif", 20, 20, 3, 100);
        Assert.False(maker.LacksDecoder(gif, Gif));
        Assert.NotNull(await maker.MakeAsync(gif, Gif, 3, null, Ct));
    }
}
