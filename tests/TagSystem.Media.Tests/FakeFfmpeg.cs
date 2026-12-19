using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using TagSystem.Media.Imaging;
using TagSystem.Media.Video;
using TagSystem.TestSupport;

namespace TagSystem.Media.Tests;

/// <summary>
/// Stand-in ffmpeg and ffprobe exes, checked against a manifest of their own hashes (Ready, version 9.1, without running
/// anything), and a <see cref="FakeProcessRunner"/> that answers in their place.
/// </summary>
internal sealed class FakeFfmpeg : IDisposable
{
    private static readonly string Ext = OperatingSystem.IsWindows() ? ".exe" : "";

    public FakeFfmpeg()
    {
        Dir = Directory.CreateTempSubdirectory("ts-fakeff-").FullName;
        var ffmpeg = Path.Combine(Dir, "ffmpeg" + Ext);
        var ffprobe = Path.Combine(Dir, "ffprobe" + Ext);
        File.WriteAllText(ffmpeg, "fake ffmpeg");
        File.WriteAllText(ffprobe, "fake ffprobe");
        Tools = FfmpegTools.Locate(Dir, new FfmpegManifest("9.1", Sha(ffmpeg), Sha(ffprobe), "1a2b3c4d" + new string('0', 56)));
        Assert.Equal(FfmpegStatus.Ready, Tools.Status);
    }

    /// <summary>The version part of the decoder ids these tools give (<see cref="FfmpegTools.DecoderVersion"/>).</summary>
    public const string DecoderVersion = "9.1+1a2b3c4d";

    public string Dir { get; }

    public FfmpegTools Tools { get; }

    public FakeProcessRunner Runner { get; } = new();

    public FfmpegImageDecoder Decoder() => new(Tools, Runner);

    /// <summary>Queues ffprobe's <paramref name="probe"/> answer, then ffmpeg's <paramref name="rgba"/> output.</summary>
    public FakeFfmpeg Answers(JsonNode probe, byte[]? rgba = null)
    {
        Runner.Returns(Json(probe));
        if (rgba is not null) Runner.Returns(Ok(rgba));
        return this;
    }

    public static ProcessResult Ok(byte[] stdout) => new(0, stdout, "", TimedOut: false);

    public static ProcessResult Json(JsonNode json) => Ok(Encoding.UTF8.GetBytes(json.ToJsonString()));

    /// <summary>ffprobe's answer for one still: a stream and its first decoded frame, as the decoder asks for them.</summary>
    public static JsonObject Probe(int width, int height, string codec = "bmp", string? nbFrames = null, int frames = 1,
        JsonArray? streamSideData = null, JsonArray? frameSideData = null, int defaultDisposition = 0)
    {
        var stream = new JsonObject
        {
            ["index"] = 0, ["codec_name"] = codec, ["codec_type"] = "video", ["width"] = width, ["height"] = height,
            ["disposition"] = new JsonObject { ["default"] = defaultDisposition, ["attached_pic"] = 0 },
        };
        if (nbFrames is not null) stream["nb_frames"] = nbFrames;
        if (streamSideData is not null) stream["side_data_list"] = streamSideData;
        var frameList = new JsonArray();
        for (var i = 0; i < frames; i++)
        {
            var frame = new JsonObject { ["media_type"] = "video", ["stream_index"] = 0, ["width"] = width, ["height"] = height };
            if (frameSideData is not null) frame["side_data_list"] = frameSideData.DeepClone();
            frameList.Add(frame);
        }

        return new JsonObject { ["frames"] = frameList, ["stream_groups"] = new JsonArray(), ["streams"] = new JsonArray(stream) };
    }

    public static JsonObject Side(string type, params (string Key, JsonNode Value)[] fields)
    {
        var o = new JsonObject { ["side_data_type"] = type };
        foreach (var (k, v) in fields) o[k] = v;
        return o;
    }

    public void Dispose() => Directory.Delete(Dir, recursive: true);

    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
}
