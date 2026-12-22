using System.Globalization;
using System.Text.Json.Nodes;
using NetVips;
using Curio.Core.Import;
using Curio.Media.Imaging;
using Curio.Media.Video;
using Curio.TestSupport;

namespace Curio.Media.Tests;

public sealed class FfmpegImageDecoderTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const long Limit = 268_000_000;

    private readonly FakeFfmpeg _ff = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-ffimg-").FullName;

    public void Dispose()
    {
        _ff.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private FfmpegImageDecoder Decoder() => _ff.Decoder();

    private string Image(string name = "a.bmp") => Path.Combine(_dir, name);

    private static ProcessResult Ok(byte[] stdout) => FakeFfmpeg.Ok(stdout);

    private static ProcessResult Json(JsonNode json) => FakeFfmpeg.Json(json);

    private static JsonObject Probe(int width, int height, string codec = "bmp", string? nbFrames = null, int frames = 1,
        JsonArray? streamSideData = null, JsonArray? frameSideData = null, int defaultDisposition = 0) =>
        FakeFfmpeg.Probe(width, height, codec, nbFrames, frames, streamSideData, frameSideData, defaultDisposition);

    private static JsonObject Side(string type, params (string Key, JsonNode Value)[] fields) => FakeFfmpeg.Side(type, fields);

    /// <summary>Opaque RGBA pixels with distinct values.</summary>
    private static byte[] Rgba(int width, int height, byte alpha = 255)
    {
        var px = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            px[i * 4] = (byte)(i * 37);
            px[i * 4 + 1] = (byte)(i * 11 + 5);
            px[i * 4 + 2] = (byte)(200 - i);
            px[i * 4 + 3] = alpha;
        }

        return px;
    }

    [Fact]
    public void Fallback_formats_are_bmp_jxl_heic_and_avif()
    {
        Assert.Equal(["avif", "bmp", "heic", "jxl"], FfmpegImageDecoder.FallbackExts.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Args_are_safe()
    {
        _ff.Runner.Returns(Json(Probe(3, 2))).Returns(Ok(Rgba(3, 2)));
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, Image());

        await Decoder().DecodeAsync(relative, Limit, Ct);

        var input = "file:" + Path.GetFullPath(Image());
        // The file's header gives no size, so both runs are capped at the default (final review K-2), and the probe, which
        // decodes a frame, gets the longer timeout of that many pixels.
        var cap = FfmpegImageDecoder.DefaultProbeCap(Limit, 1L << 30).ToString(CultureInfo.InvariantCulture);
        Assert.Collection(_ff.Runner.Calls,
            probe =>
            {
                Assert.Equal(_ff.Tools.FfprobePath, probe.Exe);
                Assert.True(Path.IsPathFullyQualified(probe.Exe));
                Assert.Equal(["-v", "error", "-hide_banner", "-protocol_whitelist", "file,pipe", "-of", "json", "-show_streams",
                    "-show_stream_groups", "-show_frames", "-read_intervals", "%+#2", "-threads", "2", "-max_pixels", cap, input], probe.Args);
                Assert.Equal(FfmpegMemory.TimeoutFor(TimeSpan.FromSeconds(10), long.Parse(cap, CultureInfo.InvariantCulture)), probe.Timeout);
            },
            decode =>
            {
                Assert.Equal(_ff.Tools.FfmpegPath, decode.Exe);
                Assert.Equal(["-v", "error", "-nostdin", "-hide_banner", "-protocol_whitelist", "file,pipe", "-threads", "2", "-max_pixels", cap, "-i", input,
                    "-filter_complex", "[0:0]scale=flags=bicubic+accurate_rnd+bitexact,format=rgba[frame]", "-map", "[frame]",
                    "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgba", "-"], decode.Args);
                Assert.Equal(TimeSpan.FromSeconds(20), decode.Timeout);
                Assert.Equal(3 * 2 * 4 + 1, decode.MaxStdoutBytes);
            });
        Assert.DoesNotContain(_ff.Runner.Calls.SelectMany(c => c.Args), a => a.Contains("enable_drefs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_path_with_a_percent_sign_is_not_passed_to_ffmpeg()
    {
        Assert.Null(await Decoder().DecodeAsync(Image("100%.bmp"), Limit, Ct));
        Assert.Null(await Decoder().ProbeAsync(Image("a%d.bmp"), "bmp", Ct));
        Assert.Empty(_ff.Runner.Calls);
    }

    [Fact]
    public async Task Nothing_runs_without_working_tools()
    {
        var tampered = FfmpegTools.Locate(_ff.Dir, new FfmpegManifest("9.1", "00", "00", "cfg"));
        Assert.Equal(FfmpegStatus.Tampered, tampered.Status);

        Assert.Null(await new FfmpegImageDecoder(tampered, _ff.Runner).DecodeAsync(Image(), Limit, Ct));
        Assert.Empty(_ff.Runner.Calls);
    }

    [Fact]
    public async Task Parses_rawvideo_frame()
    {
        var px = Rgba(3, 2);
        _ff.Runner.Returns(Json(Probe(3, 2))).Returns(Ok(px));

        var frame = await Decoder().DecodeAsync(Image(), Limit, Ct);

        Assert.NotNull(frame);
        Assert.Equal((3, 2, true, $"ffmpeg/{FakeFfmpeg.DecoderVersion}/bmp", true, false), (frame.Width, frame.Height, frame.OpaqueAlpha, frame.DecoderId,
            frame.ProfileKnown, frame.MultiFrame));
        Assert.Equal(px, frame.Rgba);
        Assert.Null(frame.IccProfile);
    }

    [Fact]
    public async Task Opaque_frame_hashes_like_the_same_pixels_read_by_libvips()
    {
        var px = Rgba(3, 2);
        _ff.Runner.Returns(Json(Probe(3, 2))).Returns(Ok(px));
        var frame = await Decoder().DecodeAsync(Image(), Limit, Ct);

        // The same pixels as an RGB PNG, hashed by the libvips path: alpha dropped when opaque, no profile.
        using var rgba = NetVips.Image.NewFromMemory(px, 3, 2, 4, Enums.BandFormat.Uchar);
        using var rgb = rgba.ExtractBand(0, n: 3).Copy(interpretation: Enums.Interpretation.Srgb);
        var png = Path.Combine(_dir, "same.png");
        rgb.Pngsave(png);
        var header = ImageProbe.Read(png);

        Assert.Equal(PixelHashReader.Compute(png, header, Limit, long.MaxValue), frame!.ComputePixelHash());
    }

    [Fact]
    public async Task Translucent_alpha_is_kept_in_the_pixel_hash()
    {
        _ff.Runner.Returns(Json(Probe(3, 2))).Returns(Ok(Rgba(3, 2, alpha: 128)));
        _ff.Runner.Returns(Json(Probe(3, 2))).Returns(Ok(Rgba(3, 2)));

        var translucent = await Decoder().DecodeAsync(Image(), Limit, Ct);
        var opaque = await Decoder().DecodeAsync(Image(), Limit, Ct);

        Assert.False(translucent!.OpaqueAlpha);
        Assert.NotNull(translucent.ComputePixelHash());
        Assert.NotEqual(opaque!.ComputePixelHash(), translucent.ComputePixelHash());
    }

    [Fact]
    public async Task Refuses_over_pixel_limit_without_decoding()
    {
        _ff.Runner.Returns(Json(Probe(300, 200)));

        Assert.Null(await Decoder().DecodeAsync(Image(), 300 * 200 - 1, Ct));

        Assert.Single(_ff.Runner.Calls);   // the probe only
    }

    [Fact]
    public async Task Probe_reports_size_codec_and_frames()
    {
        _ff.Runner.Returns(Json(Probe(300, 200, "jpegxl")));

        var info = await Decoder().ProbeAsync(Image("a.jxl"), "jxl", Ct);

        Assert.Equal(new FfmpegImageInfo(300, 200, "jpegxl", 1, MultiFrame: false, HasIccProfile: false, Map: "0:0") { MaxPixels = FfmpegImageDecoder.DefaultProbeCap(268_000_000, 1L << 30) }, info);
    }

    [Fact]
    public async Task Unknown_icc_means_profile_unknown()
    {
        var icc = new JsonArray(Side("ICC profile", ("size", 3144)));
        _ff.Runner.Returns(Json(Probe(3, 2, "jpegxl", frameSideData: icc))).Returns(Ok(Rgba(3, 2)));

        var frame = await Decoder().DecodeAsync(Image("a.jxl"), Limit, Ct);

        Assert.NotNull(frame);
        Assert.False(frame.ProfileKnown);
        Assert.Null(frame.ComputePixelHash());
    }

    [Fact]
    public async Task Icc_on_the_stream_is_also_unknown()
    {
        var icc = new JsonArray(Side("ICC Profile"));
        _ff.Runner.Returns(Json(Probe(3, 2, "hevc", streamSideData: icc))).Returns(Ok(Rgba(3, 2)));

        var frame = await Decoder().DecodeAsync(Image("a.heic"), Limit, Ct);

        Assert.False(frame!.ProfileKnown);
    }

    [Fact]
    public async Task Header_icc_from_libvips_makes_the_profile_known_and_enters_the_hash()
    {
        var icc = new JsonArray(Side("ICC profile"));
        var p3 = TestImages.DisplayP3ProfileBytes();
        var decoder = Decoder();
        _ff.Runner.Returns(Json(Probe(3, 2, "hevc", frameSideData: icc)));
        var info = await decoder.ProbeAsync(Image("a.heic"), "heic", Ct);
        Assert.True(info!.HasIccProfile);
        _ff.Runner.Returns(Ok(Rgba(3, 2))).Returns(Ok(Rgba(3, 2)));

        var tagged = await decoder.DecodeAsync(Image("a.heic"), info, Limit, p3, Ct);
        var untagged = await decoder.DecodeAsync(Image("a.heic"), info with { HasIccProfile = false }, Limit, null, Ct);

        Assert.True(tagged!.ProfileKnown);
        Assert.Equal(p3, tagged.IccProfile);
        Assert.NotNull(tagged.ComputePixelHash());
        Assert.NotEqual(untagged!.ComputePixelHash(), tagged.ComputePixelHash());
    }

    [Fact]
    public async Task Wrong_length_output_is_unsupported()
    {
        _ff.Runner.Returns(Json(Probe(3, 2))).Returns(Ok(new byte[3 * 2 * 4 - 1]));
        _ff.Runner.Returns(Json(Probe(3, 2))).Returns(Ok(new byte[3 * 2 * 4 + 1]));

        Assert.Null(await Decoder().DecodeAsync(Image(), Limit, Ct));
        Assert.Null(await Decoder().DecodeAsync(Image(), Limit, Ct));
    }

    [Fact]
    public async Task Failed_or_timed_out_runs_are_unsupported()
    {
        _ff.Runner.Returns(new ProcessResult(1, [], "bad", TimedOut: false));
        _ff.Runner.Returns(Json(Probe(3, 2))).Returns(new ProcessResult(-1, Rgba(3, 2), "", TimedOut: true));
        _ff.Runner.Returns(Json(Probe(3, 2))).Returns(new ProcessResult(1, Rgba(3, 2), "error", TimedOut: false));
        _ff.Runner.Returns(Ok("not json"u8.ToArray()));

        for (var i = 0; i < 4; i++)
        {
            Assert.Null(await Decoder().DecodeAsync(Image(), Limit, Ct));
        }
    }

    [Theory]
    [InlineData("3", 1)]    // nb_frames
    [InlineData(null, 2)]   // two frames read from the stream
    public async Task Multi_frame_has_no_pixel_hash(string? nbFrames, int framesRead)
    {
        _ff.Runner.Returns(Json(Probe(3, 2, "hevc", nbFrames: nbFrames, frames: framesRead))).Returns(Ok(Rgba(3, 2)));

        var frame = await Decoder().DecodeAsync(Image("a.heic"), Limit, Ct);

        Assert.NotNull(frame);   // frame 0, for the pHash and t256
        Assert.True(frame.MultiFrame);
        Assert.Null(frame.ComputePixelHash());
    }

    [Fact]
    public async Task Container_cropping_and_display_rotation_set_the_output_size()
    {
        // A 64x64 coded HEVC image cropped to 32x16 (HEIF clap) and turned a quarter (irot): ffmpeg outputs 16x32.
        var side = new JsonArray(
            Side("Frame Cropping", ("crop_top", 0), ("crop_bottom", 48), ("crop_left", 0), ("crop_right", 32)),
            Side("Display Matrix", ("rotation", 90)));
        _ff.Runner.Returns(Json(Probe(64, 64, "hevc", nbFrames: "1", streamSideData: side, defaultDisposition: 1))).Returns(Ok(Rgba(16, 32)));

        var frame = await Decoder().DecodeAsync(Image("a.heic"), Limit, Ct);

        Assert.Equal((16, 32), (frame?.Width, frame?.Height));
        Assert.Equal(16 * 32 * 4 + 1, _ff.Runner.Calls[1].MaxStdoutBytes);
    }

    [Fact]
    public async Task The_decoded_frame_size_wins_over_the_stream_size()
    {
        // libjxl applies the file's orientation: the decoded frame is 2x3 while the stream header says 3x2.
        var json = Probe(3, 2, "jpegxl");
        json["frames"]![0]!["width"] = 2;
        json["frames"]![0]!["height"] = 3;
        _ff.Runner.Returns(Json(json)).Returns(Ok(Rgba(2, 3)));

        var frame = await Decoder().DecodeAsync(Image("a.jxl"), Limit, Ct);

        Assert.Equal((2, 3), (frame?.Width, frame?.Height));
    }

    [Fact]
    public async Task The_primary_image_is_the_default_stream()
    {
        // A HEIC whose first item is a 4x3 thumbnail and whose second, the primary (disposition default), is 8x6.
        var json = Probe(4, 3, "hevc", nbFrames: "1");
        var primary = json["streams"]![0]!.DeepClone();
        primary["index"] = 1;
        primary["width"] = 8;
        primary["height"] = 6;
        primary["disposition"]!["default"] = 1;
        json["streams"]!.AsArray().Add(primary);
        json["frames"]!.AsArray().Add(new JsonObject { ["media_type"] = "video", ["stream_index"] = 1, ["width"] = 8, ["height"] = 6 });
        _ff.Runner.Returns(Json(json)).Returns(Ok(Rgba(8, 6)));

        var frame = await Decoder().DecodeAsync(Image("a.heic"), Limit, Ct);

        Assert.Equal((8, 6, false), (frame?.Width, frame?.Height, frame?.MultiFrame));
        Assert.Equal(FfmpegImageDecoder.ToRgba("0:1"), _ff.Runner.Calls[1].Args[_ff.Runner.Calls[1].Args.ToList().IndexOf("-filter_complex") + 1]);
    }

    /// <summary>Two 64x64 HEVC tiles composed into a 100x50 grid (the primary item) turned a quarter.</summary>
    private static JsonObject GridProbe()
    {
        var json = Probe(64, 64, "hevc", nbFrames: "1");
        var tile2 = json["streams"]![0]!.DeepClone();
        tile2["index"] = 1;
        json["streams"]!.AsArray().Add(tile2);
        json["frames"]!.AsArray().Add(new JsonObject { ["media_type"] = "video", ["stream_index"] = 1, ["width"] = 64, ["height"] = 64 });
        json["stream_groups"] = new JsonArray(new JsonObject
        {
            ["index"] = 0, ["type"] = "Tile Grid", ["nb_streams"] = 2,
            ["components"] = new JsonArray(new JsonObject
            {
                ["nb_tiles"] = 2, ["coded_width"] = 128, ["coded_height"] = 64, ["width"] = 100, ["height"] = 50,
                ["subcomponents"] = new JsonArray(new JsonObject { ["stream_index"] = 0 }, new JsonObject { ["stream_index"] = 1 }),
            }),
            ["disposition"] = new JsonObject { ["default"] = 1 },
            ["side_data_list"] = new JsonArray(Side("Display Matrix", ("rotation", -90))),
        });
        return json;
    }

    [Fact]
    public async Task A_tile_grid_is_decoded_whole_and_turned()
    {
        // Two 64x64 tiles composed into a 100x50 grid (the primary item) with a quarter turn: ffmpeg outputs 50x100.
        var json = GridProbe();
        _ff.Runner.Returns(Json(json)).Returns(Ok(Rgba(50, 100)));

        var frame = await Decoder().DecodeAsync(Image("a.heic"), Limit, Ct);

        Assert.Equal((50, 100, false, $"ffmpeg/{FakeFfmpeg.DecoderVersion}/hevc"), (frame?.Width, frame?.Height, frame?.MultiFrame, frame?.DecoderId));
        var args = _ff.Runner.Calls[1].Args.ToList();
        Assert.StartsWith("[0:g:0]scale=", args[args.IndexOf("-filter_complex") + 1]);
    }

    // Review r1 Minor 2: ffmpeg picks its decoder by content, so the probe's codec must be one the sniffed format uses.
    [Theory]
    [InlineData("bmp", "bmp", true)]
    [InlineData("jxl", "jpegxl", true)]
    [InlineData("jxl", "jpegxl_anim", true)]
    [InlineData("heic", "hevc", true)]
    [InlineData("avif", "av1", true)]
    [InlineData("heic", "mjpeg", false)]   // a JPEG item in a HEIF
    [InlineData("heic", "h264", false)]
    [InlineData("heic", "av1", false)]
    [InlineData("jxl", "mjpeg", false)]
    [InlineData("bmp", "png", false)]
    [InlineData("avif", "hevc", false)]
    [InlineData("png", "png", false)]      // not a fallback format at all
    public async Task Only_the_sniffed_formats_codecs_are_decoded(string ext, string codec, bool decoded)
    {
        _ff.Runner.Returns(Json(Probe(3, 2, codec)));

        var info = await Decoder().ProbeAsync(Image("a." + ext), ext, Ct);

        Assert.Equal(decoded, info is not null);
    }

    [Fact]
    public void Expected_codecs_cover_every_fallback_format_and_the_lossy_ones_are_recomputed()
    {
        Assert.Equal(FfmpegImageDecoder.FallbackExts.Order(StringComparer.Ordinal),
            FfmpegImageDecoder.ExpectedCodecs.Keys.Order(StringComparer.Ordinal));
        foreach (var (ext, codecs) in FfmpegImageDecoder.ExpectedCodecs)
        {
            foreach (var codec in codecs)
            {
                Assert.Equal(ext != "bmp", DecoderIds.IsLossyLoader(codec));
            }
        }
    }

    [Fact]
    public async Task A_tile_grid_with_a_tile_of_another_codec_is_not_decoded()
    {
        var json = GridProbe();
        json["streams"]![1]!["codec_name"] = "mjpeg";
        _ff.Runner.Returns(Json(json));

        Assert.Null(await Decoder().ProbeAsync(Image("a.heic"), "heic", Ct));
    }

    // Review r1 Minor 3: ffmpeg's autorotate turns by the decoded frame's display matrix (the container's, copied onto the
    // frame, or the codec's own, e.g. a HEVC display-orientation SEI, which replaces it).
    [Theory]
    [InlineData(null, 90, 2, 3)]   // only the frame has a matrix (SEI): a quarter turn swaps the size
    [InlineData(90, 0, 3, 2)]      // the frame's matrix wins over the stream's
    [InlineData(90, null, 2, 3)]   // no frame matrix: the stream's
    public async Task The_first_frames_display_matrix_sets_the_output_size(int? streamRotation, int? frameRotation, int width, int height)
    {
        var json = Probe(3, 2, "hevc", nbFrames: "1",
            streamSideData: streamRotation is { } s ? [Side("Display Matrix", ("rotation", s))] : null,
            frameSideData: frameRotation is { } f ? [Side("3x3 displaymatrix", ("rotation", f))] : null);
        _ff.Runner.Returns(Json(json)).Returns(Ok(Rgba(width, height)));

        var frame = await Decoder().DecodeAsync(Image("a.heic"), Limit, Ct);

        Assert.Equal((width, height), (frame?.Width, frame?.Height));
    }

    // Review r1 Minor 5: a multi-frame file without nb_frames still records a frame count (at least the frames seen).
    [Fact]
    public async Task Multi_frame_without_nb_frames_counts_the_frames_seen()
    {
        _ff.Runner.Returns(Json(Probe(3, 2, "jpegxl_anim", frames: 2)));

        var info = await Decoder().ProbeAsync(Image("a.jxl"), "jxl", Ct);

        Assert.Equal((2, true), (info?.FrameCount, info?.MultiFrame));
    }

    // Review r1 Minor 4: the decoder id's version is the one DecoderVersions.Ffmpeg is built from, so the recompute
    // (PixelHashRecompute) leaves ids made by the running ffmpeg alone.
    [Fact]
    public async Task Decoder_id_version_is_the_tools_decoder_version()
    {
        _ff.Runner.Returns(Json(Probe(3, 2))).Returns(Ok(Rgba(3, 2)));

        var frame = await Decoder().DecodeAsync(Image(), Limit, Ct);

        Assert.True(DecoderIds.TryParse(frame!.DecoderId, out var engine, out var version, out var codec));
        Assert.Equal((DecoderIds.Ffmpeg, _ff.Tools.DecoderVersion, "bmp"), (engine, version, codec));
        Assert.Equal(FakeFfmpeg.DecoderVersion, version);
    }

    [Fact]
    public void Decode_peak_counts_the_frame_its_buffering_and_libvips_rows()
    {
        const int w = 4000, h = 3000;
        Assert.True(FfmpegImageDecoder.DecodePeakBytes(w, h) >= (long)w * h * 4 + (long)w * 4 * 1280);
        Assert.Equal(long.MaxValue, FfmpegImageDecoder.DecodePeakBytes(int.MaxValue, int.MaxValue));
    }
}
