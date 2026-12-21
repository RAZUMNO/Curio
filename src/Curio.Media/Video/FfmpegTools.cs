using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;

namespace Curio.Media.Video;

public enum FfmpegStatus
{
    /// <summary>Both exes are present (and, with a manifest, match its hashes).</summary>
    Ready,
    /// <summary>An exe is absent from the folder.</summary>
    Missing,
    /// <summary>An exe's SHA-256 differs from the manifest.</summary>
    Tampered,
}

/// <summary>
/// The bundled ffmpeg and ffprobe (spec §9.3). They are started by the full paths given here, never found through
/// <c>PATH</c>, and with a manifest only when both exes hash to what the build recorded.
/// </summary>
public sealed class FfmpegTools
{
    private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(10);

    private FfmpegTools(FfmpegStatus status, string ffmpegPath, string ffprobePath, string? version, string? configHash = null)
    {
        Status = status;
        FfmpegPath = ffmpegPath;
        FfprobePath = ffprobePath;
        Version = version;
        DecoderVersion = DecoderVersionOf(version, configHash);
    }

    public FfmpegStatus Status { get; }

    /// <summary>Full path of ffmpeg(.exe) in the located folder (whether or not it exists).</summary>
    public string FfmpegPath { get; }

    /// <summary>Full path of ffprobe(.exe) in the located folder (whether or not it exists).</summary>
    public string FfprobePath { get; }

    /// <summary>The manifest's version, or (without a manifest) what <c>ffmpeg -version</c> reports; null when unknown.</summary>
    public string? Version { get; }

    /// <summary>
    /// The version part of the ffmpeg image decode fallback's pixel-hash decoder ids (<c>ffmpeg/&lt;this&gt;/&lt;codec&gt;</c>), and
    /// the value to compare stored ids with (<c>DecoderVersions.Ffmpeg</c>): see <see cref="DecoderVersionOf"/>.
    /// </summary>
    public string DecoderVersion { get; }

    /// <summary>
    /// Looks for ffmpeg and ffprobe in <paramref name="folder"/> only. With <paramref name="expected"/> both exes are hashed
    /// (about 20 ms for 25 MB) and compared; without one (tests) both only need to exist and the version is read by running
    /// <c>ffmpeg -version</c>. Blocking: call it on a worker thread.
    /// </summary>
    public static FfmpegTools Locate(string folder, FfmpegManifest? expected)
    {
        var dir = Path.GetFullPath(folder);
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        var ffmpeg = Path.Combine(dir, "ffmpeg" + exe);
        var ffprobe = Path.Combine(dir, "ffprobe" + exe);

        if (!File.Exists(ffmpeg) || !File.Exists(ffprobe))
            return new FfmpegTools(FfmpegStatus.Missing, ffmpeg, ffprobe, null);

        if (expected is not null)
        {
            var intact = HashMatches(ffmpeg, expected.FfmpegSha256) && HashMatches(ffprobe, expected.FfprobeSha256);
            return new FfmpegTools(intact ? FfmpegStatus.Ready : FfmpegStatus.Tampered, ffmpeg, ffprobe, expected.Version,
                expected.ConfigHash);
        }

        return new FfmpegTools(FfmpegStatus.Ready, ffmpeg, ffprobe, ReadVersion(ffmpeg));
    }

    /// <summary>
    /// Tools that are not to be used, <see cref="FfmpegStatus.Missing"/>, whatever is in <paramref name="folder"/>: for a build
    /// that embeds no manifest, where nothing can be hash-checked (<c>PlatformFactory</c>). Runs nothing and reads no file.
    /// </summary>
    public static FfmpegTools Unavailable(string folder)
    {
        var dir = Path.GetFullPath(folder);
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        return new FfmpegTools(FfmpegStatus.Missing, Path.Combine(dir, "ffmpeg" + exe), Path.Combine(dir, "ffprobe" + exe), null);
    }

    /// <summary>
    /// <paramref name="version"/> (<c>unknown</c> when null), followed, when the tools come from a manifest, by <c>+</c> and the
    /// first 8 characters of its <see cref="FfmpegManifest.ConfigHash"/> in lowercase: that hash covers the build recipe and
    /// every dependency pin (<c>scripts/ffmpeg/versions.sh</c>, <c>build.sh</c>), so a new libjxl or dav1d under the same FFmpeg
    /// release changes the decoder ids and the lossy ones are recomputed (spec §6.1). Any <c>/</c> becomes <c>_</c>, as the id
    /// separates its parts with <c>/</c>. E.g. <c>9.1+65d3f1c0</c>; <c>9.1</c> without a manifest.
    /// </summary>
    internal static string DecoderVersionOf(string? version, string? configHash)
    {
        var value = version ?? "unknown";
        if (!string.IsNullOrEmpty(configHash))
        {
            value += "+" + configHash[..Math.Min(8, configHash.Length)].ToLowerInvariant();
        }

        return value.Replace('/', '_');
    }

    /// <summary>The version word of <c>ffmpeg -version</c>'s first line ("ffmpeg version 9.1 Copyright …" → "9.1").</summary>
    internal static string? ParseVersion(string output)
    {
        const string prefix = "ffmpeg version ";
        var firstLine = output.Split('\n', 2)[0].TrimEnd('\r');
        if (!firstLine.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        var version = firstLine[prefix.Length..].Split(' ', 2)[0];
        return version.Length == 0 ? null : version;
    }

    private static bool HashMatches(string path, string expectedHex)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        var actual = Convert.ToHexStringLower(SHA256.HashData(stream));
        return string.Equals(actual, expectedHex, StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadVersion(string ffmpeg)
    {
        try
        {
            // Locate is synchronous by contract (worker thread); this branch only runs without a manifest (tests).
            var result = new ProcessRunner()
                .RunAsync(ffmpeg, ["-hide_banner", "-version"], VersionTimeout, 1 << 16, CancellationToken.None)
                .GetAwaiter().GetResult();
            return result.ExitCode == 0 ? ParseVersion(Encoding.UTF8.GetString(result.Stdout)) : null;
        }
        catch (Win32Exception)
        {
            return null; // not executable
        }
    }
}
