using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Curio.Media.Video;
using Curio.TestSupport;

namespace Curio.Media.Tests.Video;

public sealed class FfmpegToolsTests : IDisposable
{
    private static readonly string Ext = OperatingSystem.IsWindows() ? ".exe" : "";
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-ffmpeg-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Fake(string name, string content)
    {
        var path = Path.Combine(_dir, name + Ext);
        File.WriteAllText(path, content);
        return path;
    }

    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private FfmpegManifest ManifestOfFakes() =>
        new("9.1", Sha(Path.Combine(_dir, "ffmpeg" + Ext)), Sha(Path.Combine(_dir, "ffprobe" + Ext)), "cfg");

    [Fact]
    public void Missing_when_an_exe_is_absent()
    {
        Fake("ffmpeg", "fake ffmpeg");
        var manifest = new FfmpegManifest("9.1", Sha(Path.Combine(_dir, "ffmpeg" + Ext)), new string('0', 64), "cfg");

        Assert.Equal(FfmpegStatus.Missing, FfmpegTools.Locate(_dir, manifest).Status);
        Assert.Equal(FfmpegStatus.Missing, FfmpegTools.Locate(_dir, expected: null).Status);
    }

    [Fact]
    public void Tampered_when_a_hash_differs()
    {
        Fake("ffmpeg", "fake ffmpeg");
        Fake("ffprobe", "fake ffprobe");
        var manifest = ManifestOfFakes();
        File.AppendAllText(Path.Combine(_dir, "ffprobe" + Ext), "patched");

        var tools = FfmpegTools.Locate(_dir, manifest);

        Assert.Equal(FfmpegStatus.Tampered, tools.Status);
    }

    [Fact]
    public void Ready_when_hashes_match()
    {
        var ffmpeg = Fake("ffmpeg", "fake ffmpeg");
        var ffprobe = Fake("ffprobe", "fake ffprobe");
        var manifest = ManifestOfFakes() with { FfmpegSha256 = Sha(ffmpeg).ToUpperInvariant() };

        var tools = FfmpegTools.Locate(_dir, manifest);

        Assert.Equal(FfmpegStatus.Ready, tools.Status);
        Assert.Equal(ffmpeg, tools.FfmpegPath);
        Assert.Equal(ffprobe, tools.FfprobePath);
        Assert.Equal("9.1", tools.Version);
    }

    [Fact]
    public void Paths_are_full_paths_in_the_given_folder()
    {
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, _dir);

        var tools = FfmpegTools.Locate(relative, expected: null);

        Assert.Equal(Path.Combine(_dir, "ffmpeg" + Ext), tools.FfmpegPath);
        Assert.Equal(Path.Combine(_dir, "ffprobe" + Ext), tools.FfprobePath);
        Assert.Null(tools.Version);
    }

    [Fact]
    public void Unavailable_is_missing_even_when_exes_are_there_and_runs_nothing()
    {
        File.WriteAllText(Path.Combine(_dir, "ffmpeg" + Ext), "x");   // present, but nothing can check it
        File.WriteAllText(Path.Combine(_dir, "ffprobe" + Ext), "x");

        var tools = FfmpegTools.Unavailable(_dir);

        Assert.Equal(FfmpegStatus.Missing, tools.Status);
        Assert.Equal(Path.Combine(_dir, "ffmpeg" + Ext), tools.FfmpegPath);
        Assert.Equal(Path.Combine(_dir, "ffprobe" + Ext), tools.FfprobePath);
        Assert.Null(tools.Version);
    }

    [Theory]
    [InlineData("ffmpeg version 6.1.1-3ubuntu5 Copyright (c) 2000-2023 the FFmpeg developers\nbuilt with gcc", "6.1.1-3ubuntu5")]
    [InlineData("ffmpeg version 9.1 Copyright (c) 2000-2026 the FFmpeg developers", "9.1")]
    [InlineData("ffmpeg version N-118000-g0123abcd Copyright", "N-118000-g0123abcd")]
    [InlineData("something else", null)]
    [InlineData("", null)]
    public void Version_is_read_from_the_first_line_of_ffmpeg_version(string output, string? expected)
        => Assert.Equal(expected, FfmpegTools.ParseVersion(output));

    // Review r1 Minors 4 and 8: one value names the running decoders in pixel-hash ids and in DecoderVersions. With a
    // manifest it carries the build recipe's hash (versions.sh and build.sh: every dependency pin), so a new libjxl or dav1d
    // under the same FFmpeg release recomputes the lossy ffmpeg hashes; without one (tests) it is the plain version.
    [Theory]
    [InlineData("9.1", "65d3f1c0f6426e20ef364b5984e2bb6029f7305231c675b81dc58f8767f9b9b1", "9.1+65d3f1c0")]
    [InlineData("9.1", "65D3F1C0F6426E20", "9.1+65d3f1c0")]
    [InlineData("9.1", null, "9.1")]
    [InlineData("9.1", "", "9.1")]
    [InlineData("N-1/2", null, "N-1_2")]
    [InlineData(null, null, "unknown")]
    [InlineData(null, "abc/def0123", "unknown+abc_def0")]
    public void Decoder_version_is_the_version_and_the_recipe_hash(string? version, string? configHash, string expected)
        => Assert.Equal(expected, FfmpegTools.DecoderVersionOf(version, configHash));

    [Fact]
    public void Decoder_version_of_located_tools_follows_the_manifest()
    {
        Fake("ffmpeg", "fake ffmpeg");
        Fake("ffprobe", "fake ffprobe");
        var manifest = ManifestOfFakes() with { ConfigHash = new string('3', 64) };

        Assert.Equal("9.1+33333333", FfmpegTools.Locate(_dir, manifest).DecoderVersion);
        Assert.Equal("unknown", FfmpegTools.Locate(Path.Combine(_dir, "none"), expected: null).DecoderVersion);
    }

    [Fact]
    public void Decoder_version_without_a_manifest_is_the_plain_version()
    {
        var tools = TestFfmpeg.Require();

        Assert.Equal(tools.Version, tools.DecoderVersion);
    }

    [Fact]
    public void Manifest_round_trips_json()
    {
        var manifest = new FfmpegManifest("9.1", new string('a', 64), new string('b', 64), new string('c', 64));

        var json = JsonSerializer.Serialize(manifest, FfmpegJson.Default.FfmpegManifest);

        Assert.Equal(manifest, JsonSerializer.Deserialize(json, FfmpegJson.Default.FfmpegManifest));
    }

    [Fact]
    public void Manifest_reads_the_json_that_build_sh_writes()
    {
        // The exact shape scripts/ffmpeg/build.sh writes into ffmpeg-manifest.json.
        const string json = """
            {
              "Version": "9.1",
              "FfmpegSha256": "1111111111111111111111111111111111111111111111111111111111111111",
              "FfprobeSha256": "2222222222222222222222222222222222222222222222222222222222222222",
              "ConfigHash": "3333333333333333333333333333333333333333333333333333333333333333"
            }
            """;

        var manifest = FfmpegManifest.Read(new MemoryStream(Encoding.UTF8.GetBytes(json)));

        Assert.Equal(new FfmpegManifest("9.1", new string('1', 64), new string('2', 64), new string('3', 64)), manifest);
        Assert.Null(FfmpegManifest.Read(null));
    }

    [Fact]
    public void Embedded_manifest_matches_the_build_output()
    {
        // CI downloads the ffmpeg build to artifacts/ffmpeg before `dotnet build`, which embeds its manifest;
        // a local build without that folder embeds none.
        var embedded = FfmpegManifest.Embedded;
        if (embedded is null && TestFfmpeg.OnCi)
            Assert.Fail("CI built Curio.Media without artifacts/ffmpeg/ffmpeg-manifest.json");
        Assert.SkipWhen(embedded is null, "this build embedded no ffmpeg manifest (artifacts/ffmpeg is missing)");
        var dir = Environment.GetEnvironmentVariable(TestFfmpeg.DirVariable);
        Assert.SkipWhen(dir is null, $"{TestFfmpeg.DirVariable} is not set");

        using (var stream = File.OpenRead(Path.Combine(dir, "ffmpeg-manifest.json")))
            Assert.Equal(FfmpegManifest.Read(stream), embedded);
        Assert.Equal(FfmpegStatus.Ready, FfmpegTools.Locate(dir, embedded).Status);
    }

    [Theory]
    [InlineData("9.1", 7, 1, true)]
    [InlineData("7.1", 7, 1, true)]
    [InlineData("7.0.2", 7, 1, false)]
    [InlineData("6.1.1-3ubuntu5", 7, 1, false)]
    [InlineData("n7.1.1", 7, 1, true)]
    [InlineData("10.0", 7, 1, true)]
    [InlineData("N-118000-g0123abcd", 7, 1, false)]
    [InlineData(null, 7, 1, false)]
    public void Test_helper_compares_versions(string? version, int major, int minor, bool expected)
        => Assert.Equal(expected, TestFfmpeg.IsAtLeast(version, major, minor));

    [Fact]
    public async Task Ffprobe_runs_from_the_located_folder()
    {
        var tools = TestFfmpeg.Require();

        var result = await new ProcessRunner().RunAsync(tools.FfprobePath, ["-hide_banner", "-version"],
            TimeSpan.FromSeconds(10), 1 << 20, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.NotNull(tools.Version);
        Assert.StartsWith($"ffprobe version {tools.Version} ", Encoding.UTF8.GetString(result.Stdout));
    }
}

/// <summary>Changes the process-wide PATH, so it runs alone.</summary>
[CollectionDefinition(nameof(PathChangingCollection), DisableParallelization = true)]
public sealed class PathChangingCollection;

[Collection(nameof(PathChangingCollection))]
public sealed class FfmpegToolsPathTests : IDisposable
{
    private readonly string _empty = Directory.CreateTempSubdirectory("ts-ffmpeg-empty-").FullName;
    private readonly string _onPath = Directory.CreateTempSubdirectory("ts-ffmpeg-path-").FullName;

    public void Dispose()
    {
        Directory.Delete(_empty, recursive: true);
        Directory.Delete(_onPath, recursive: true);
    }

    [Fact]
    public void Never_uses_PATH()
    {
        var ext = OperatingSystem.IsWindows() ? ".exe" : "";
        var fake = Path.Combine(_onPath, "ffmpeg" + ext);
        File.WriteAllText(fake, "fake");
        File.WriteAllText(Path.Combine(_onPath, "ffprobe" + ext), "fake");
        var manifest = new FfmpegManifest("9.1", Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(fake))),
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(fake))), "cfg");
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", _onPath + Path.PathSeparator + oldPath);
        try
        {
            Assert.Equal(FfmpegStatus.Missing, FfmpegTools.Locate(_empty, manifest).Status);
            Assert.Equal(FfmpegStatus.Missing, FfmpegTools.Locate(_empty, expected: null).Status);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
        }
    }
}
