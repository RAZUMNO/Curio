using TagSystem.Media.Video;

namespace TagSystem.TestSupport;

/// <summary>
/// The ffmpeg/ffprobe that tests run against. <c>TAGSYSTEM_FFMPEG_DIR</c> (set by CI to the bundled build) wins;
/// otherwise the folder of an <c>ffmpeg</c> on <c>PATH</c> (tests only: the app never looks at <c>PATH</c>).
/// Tests that need one call <see cref="Require"/>: it skips when none is found, but fails on CI (<c>CI=true</c>),
/// where a missing ffmpeg means the pipeline is broken.
/// </summary>
public static class TestFfmpeg
{
    public const string DirVariable = "TAGSYSTEM_FFMPEG_DIR";

    private static readonly Lazy<FfmpegTools?> Found = new(Find);

    public static bool OnCi => string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>The located tools (any status), or null when there is no candidate folder at all.</summary>
    public static FfmpegTools? Tools => Found.Value;

    public static FfmpegTools Require()
    {
        var tools = Tools;
        if (tools is { Status: FfmpegStatus.Ready })
            return tools;
        var dir = Environment.GetEnvironmentVariable(DirVariable);
        var message = tools is null
            ? $"no ffmpeg: set {DirVariable}"
            : $"ffmpeg in '{Path.GetDirectoryName(tools.FfmpegPath)}' is {tools.Status}: set {DirVariable}";
        // A folder that was named explicitly but is unusable is a broken setup, not a missing optional tool.
        if (OnCi || !string.IsNullOrEmpty(dir))
            Assert.Fail(message);
        Assert.Skip(message);
        return null!; // unreachable: Assert.Skip throws
    }

    /// <summary>
    /// As <see cref="Require()"/>, and the version at least <paramref name="major"/>.<paramref name="minor"/> (the image decode
    /// fallback needs 7.1: ffprobe's stream groups and HEIF items). An older ffmpeg (a system one found on <c>PATH</c>) skips,
    /// but fails on CI, which runs the bundled build.
    /// </summary>
    public static FfmpegTools Require(int major, int minor)
    {
        var tools = Require();
        if (VersionAtLeast(major, minor))
            return tools;
        var message = $"ffmpeg {tools.Version ?? "(unknown version)"} is older than {major}.{minor}: set {DirVariable} to the bundled build";
        if (OnCi)
            Assert.Fail(message);
        Assert.Skip(message);
        return null!; // unreachable: Assert.Skip throws
    }

    /// <summary>True when the located ffmpeg's version is at least <paramref name="major"/>.<paramref name="minor"/>.</summary>
    public static bool VersionAtLeast(int major, int minor) => IsAtLeast(Tools?.Version, major, minor);

    /// <summary>
    /// Compares a version as ffmpeg reports it ("9.1", "6.1.1-3ubuntu5", "n7.1"). A git snapshot ("N-118000-g…")
    /// carries no release number and counts as not at least anything.
    /// </summary>
    public static bool IsAtLeast(string? version, int major, int minor)
    {
        if (string.IsNullOrEmpty(version))
            return false;
        var text = version.StartsWith('n') ? version[1..] : version;
        var parts = text.Split('.', '-');
        if (parts.Length < 2 || !int.TryParse(parts[0], out var actualMajor) || !int.TryParse(parts[1], out var actualMinor))
            return false;
        return actualMajor > major || (actualMajor == major && actualMinor >= minor);
    }

    private static FfmpegTools? Find()
    {
        var dir = Environment.GetEnvironmentVariable(DirVariable);
        if (!string.IsNullOrEmpty(dir))
            return FfmpegTools.Locate(dir, expected: null);
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var folder in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (File.Exists(Path.Combine(folder, name)))
                return FfmpegTools.Locate(folder, expected: null);
        }
        return null;
    }
}
