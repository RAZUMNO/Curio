using System.Security.Cryptography;
using Curio.Core.Files;
using Curio.Media.Video;
using Curio.TestSupport;

namespace Curio.App.Tests;

public sealed class SelfTestsTests : IDisposable
{
    // Also pinned in .github/workflows/ci.yml.
    private const string ExpectedVideo = "duration=1000 frame=64x48";

    private readonly string _dir = Directory.CreateTempSubdirectory("curio-selftests-").FullName;
    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string VideoFixtures => Path.Combine(RepoPaths.Root, "tests", "fixtures", "video");

    private string Out => _out.ToString().Trim();

    private string Error => _error.ToString().Trim();

    private void AssertOneLineReason()
    {
        Assert.Empty(Out);
        Assert.NotEmpty(Error);
        Assert.DoesNotContain('\n', Error);
    }

    private Task<int> Run(params string[] args) => SelfTests.RunAsync(args, _out, _error, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Media_self_test_prints_its_line()
    {
        var code = await Run("--self-test-media", Path.Combine(RepoPaths.Root, "tests", "fixtures", "aot-sample.png"));
        Assert.Equal((0, ""), (code, Error));
        Assert.StartsWith("pixel=", Out);
        Assert.EndsWith(" blocked=ok", Out);
    }

    [Fact]
    public async Task A_failure_is_one_line_without_the_temp_folder()
    {
        var code = await Run("--self-test-media", Path.Combine(_dir, "absent.png"));
        Assert.Equal(1, code);
        AssertOneLineReason();
        Assert.DoesNotContain(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar + "curio", Error);
    }

    [Theory]
    [InlineData("--self-test-recycle")]
    [InlineData("--self-test-video")]
    [InlineData("--self-test-thumbs", "extra")]
    [InlineData("--self-test-tag-search", "extra")]
    [InlineData("--self-test-update-list", "list")]
    [InlineData("--self-test-update-list", "list", "sig", "key", "extra")]
    [InlineData("--self-test-nonsense")]
    public async Task A_wrong_call_exits_2_instead_of_opening_the_window(params string[] args)
    {
        Assert.True(SelfTests.Handles(args));
        Assert.Equal(2, await Run(args));
        AssertOneLineReason();
    }

    [Fact]
    public void Ordinary_arguments_are_not_self_tests()
    {
        Assert.False(SelfTests.Handles([]));
        Assert.False(SelfTests.Handles(["--demo-items", "5"]));
    }

    [Fact]
    public async Task Thumbs_self_test_round_trips()
    {
        Assert.Equal((0, "webp=ok", ""), (await Run("--self-test-thumbs"), Out, Error));
    }

    [Fact]
    public async Task Tag_search_self_test_walks_with_a_set()
    {
        Assert.Equal((0, "tag search ok: 334 of 1000", ""), (await Run("--self-test-tag-search"), Out, Error));
    }

    private static string UpdateFixture(string name) => Path.Combine(RepoPaths.Root, "tests", "fixtures", "updates", name);

    [Fact]
    public async Task The_sample_list_passes_the_self_test()
    {
        var code = await Run("--self-test-update-list", UpdateFixture("releases.win.json"),
            UpdateFixture("releases.win.json.sig"), UpdateFixture("test-key.pub"));
        Assert.Equal((0, "list=ok version=0.1.0", ""), (code, Out, Error));
    }

    [Fact]
    public async Task The_sample_list_fails_with_the_built_in_keys()
    {
        var code = await Run("--self-test-update-list", UpdateFixture("releases.win.json"),
            UpdateFixture("releases.win.json.sig"));
        Assert.Equal(1, code);
        AssertOneLineReason();
        Assert.Contains("NotSigned", Error);
    }

    [Fact]
    public async Task Video_self_test_with_test_ffmpeg()
    {
        var tools = TestFfmpeg.Require();
        var code = await SelfTests.VideoAsync(VideoFixtures, () => tools, _out, _error, TestContext.Current.CancellationToken);
        Assert.Equal((0, ExpectedVideo, ""), (code, Out, Error));
    }

    [Fact]
    public async Task Video_self_test_missing_tools_exits_2()
    {
        var code = await SelfTests.VideoAsync(VideoFixtures, () => FfmpegTools.Unavailable(_dir), _out, _error,
            TestContext.Current.CancellationToken);
        Assert.Equal(2, code);
        AssertOneLineReason();
        Assert.Contains("missing", Error);
        Assert.DoesNotContain(_dir, Error);
    }

    [Fact]
    public async Task Video_self_test_tampered_tools_exit_2()
    {
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        File.WriteAllText(Path.Combine(_dir, "ffmpeg" + exe), "not ffmpeg");
        File.WriteAllText(Path.Combine(_dir, "ffprobe" + exe), "not ffprobe");
        var wrong = Convert.ToHexStringLower(SHA256.HashData("something else"u8));
        var manifest = new FfmpegManifest("9.1", wrong, wrong, "config");

        var code = await SelfTests.VideoAsync(VideoFixtures, () => FfmpegTools.Locate(_dir, manifest), _out, _error,
            TestContext.Current.CancellationToken);

        Assert.Equal(2, code);
        AssertOneLineReason();
        Assert.Contains("changed", Error);
    }

    [Fact]
    public async Task Video_self_test_without_the_fixture_fails()
    {
        var tools = TestFfmpeg.Require();
        var code = await SelfTests.VideoAsync(_dir, () => tools, _out, _error, TestContext.Current.CancellationToken);
        Assert.Equal(1, code);
        AssertOneLineReason();
        Assert.Contains("tiny.mp4", Error);
    }

    [Fact]
    public void Recycle_self_test()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Recycle Bin exists on Windows only.");
        var other = Path.Combine(_dir, "keep.txt");
        File.WriteAllText(other, "keep");

        var code = SelfTests.Recycle(_dir, _out, _error);

        Assert.Equal((0, "recycled=ok", ""), (code, Out, Error));
        Assert.Equal([other], Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public void Recycle_self_test_is_refused_off_windows()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Off Windows only.");
        var code = SelfTests.Recycle(_dir, _out, _error);
        Assert.NotEqual(0, code);
        AssertOneLineReason();
        Assert.Contains("Windows", Error);
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public void Recycle_self_test_refuses_a_missing_folder()
    {
        var bin = new FakeBin(RecycleResult.Recycled);
        var absent = Path.Combine(_dir, "absent");
        Assert.NotEqual(0, SelfTests.Recycle(absent, _out, _error, bin));
        AssertOneLineReason();
        Assert.Empty(bin.Asked);
        Assert.False(Directory.Exists(absent));
    }

    [Fact]
    public void Recycle_self_test_touches_only_the_file_it_made()
    {
        var other = Path.Combine(_dir, "keep.txt");
        File.WriteAllText(other, "keep");
        var bin = new FakeBin(RecycleResult.Recycled);

        Assert.Equal((0, "recycled=ok"), (SelfTests.Recycle(_dir, _out, _error, bin), Out));

        var asked = Assert.Single(bin.Asked);
        Assert.Equal(_dir, Path.GetDirectoryName(asked));
        Assert.StartsWith("curio-recycle-selftest-", Path.GetFileName(asked));
        Assert.Equal("keep", File.ReadAllText(other));
    }

    [Theory]
    // Kept by the bin: the self-test's own file is removed again.
    [InlineData(RecycleResult.NoRecycleBin, false)]
    [InlineData(RecycleResult.Failed, false)]
    // Claims to have recycled but the file is still there.
    [InlineData(RecycleResult.Recycled, false)]
    // Gone, but not into the bin.
    [InlineData(RecycleResult.DeletedPermanently, true)]
    public void Recycle_self_test_fails_and_cleans_up(RecycleResult result, bool removes)
    {
        var bin = new FakeBin(result, removes);
        Assert.Equal(1, SelfTests.Recycle(_dir, _out, _error, bin));
        AssertOneLineReason();
        Assert.Contains(result.ToString(), Error);
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    /// <summary>A bin that answers <paramref name="result"/>; "recycling" deletes the file when it should be gone.</summary>
    private sealed class FakeBin(RecycleResult result, bool? removes = null) : IRecycleBin
    {
        public List<string> Asked { get; } = [];

        public RecycleResult TryRecycle(string path)
        {
            Asked.Add(path);
            if (removes ?? result == RecycleResult.Recycled)
            {
                File.Delete(path);
            }

            return result;
        }

        public RecycleVolumeState ProbeVolume(string path) => RecycleVolumeState.Available;
    }
}
