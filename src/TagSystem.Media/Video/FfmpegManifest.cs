using System.Text.Json;
using System.Text.Json.Serialization;

namespace TagSystem.Media.Video;

/// <summary>
/// What the bundled ffmpeg build must be (spec §9.3): its version, the SHA-256 (lowercase hex) of both exes and the hash
/// of the build recipe. <c>scripts/ffmpeg/build.sh</c> writes it as <c>ffmpeg-manifest.json</c>; the build embeds it into
/// this assembly, so a swapped exe next to the app is caught.
/// </summary>
public sealed record FfmpegManifest(string Version, string FfmpegSha256, string FfprobeSha256, string ConfigHash)
{
    /// <summary>The logical name of the embedded resource (see <c>TagSystem.Media.csproj</c>).</summary>
    public const string ResourceName = "ffmpeg-manifest.json";

    private static readonly Lazy<FfmpegManifest?> EmbeddedManifest = new(() =>
        Read(typeof(FfmpegManifest).Assembly.GetManifestResourceStream(ResourceName)));

    /// <summary>The manifest embedded at build time, or null in a build made without the ffmpeg folder.</summary>
    public static FfmpegManifest? Embedded => EmbeddedManifest.Value;

    /// <summary>Reads a manifest from <paramref name="stream"/> (disposing it); null for a null stream.</summary>
    public static FfmpegManifest? Read(Stream? stream)
    {
        if (stream is null)
            return null;
        using (stream)
            return JsonSerializer.Deserialize(stream, FfmpegJson.Default.FfmpegManifest);
    }
}

[JsonSerializable(typeof(FfmpegManifest))]
public sealed partial class FfmpegJson : JsonSerializerContext;
