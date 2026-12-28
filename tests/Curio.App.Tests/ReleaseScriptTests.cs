using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Curio.Data.Tests;
using Curio.Online.Updates;
using Xunit;

namespace Curio.App.Tests;

/// <summary>
/// Making a release (MU spec §8): <c>scripts/release.ps1</c> and the workflow that runs it. The script runs here in a small
/// copy of the repository with its own local <c>origin</c>, so nothing is ever published and no key of ours is used.
/// </summary>
public sealed partial class ReleaseScriptTests : IDisposable
{
    private const string Version = "0.2.0";

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void The_vpk_tool_and_the_Velopack_package_have_one_version()
    {
        var package = XDocument.Load(Path.Combine(RepoPaths.Root, "Directory.Packages.props")).Descendants("PackageVersion")
            .Single(e => (string?)e.Attribute("Include") == "Velopack").Attribute("Version")!.Value;
        var tools = JsonNode.Parse(Read(".config", "dotnet-tools.json"))!;

        Assert.Equal(package, (string?)tools["tools"]!["vpk"]!["version"]);
    }

    [Fact]
    public void The_release_workflow_starts_by_hand_and_gives_the_key_to_one_step()
    {
        var workflow = Read(".github", "workflows", "release.yml");

        var on = Block(workflow, "on:", 0);
        Assert.Equal(["workflow_dispatch"], Keys(on, 2));

        var jobs = Block(workflow, "jobs:", 0);
        Assert.Equal(["ffmpeg", "build", "publish"], Keys(jobs, 2));
        Assert.All(Keys(jobs, 2), job => Assert.Contains("github.ref == 'refs/heads/main'", Block(jobs, $"  {job}:", 2)));

        // Writing and the key are for the last job, which waits for an approval.
        var publish = Block(jobs, "  publish:", 2);
        Assert.Contains("environment: release", publish);
        Assert.Contains("contents: write", publish);
        Assert.Single(workflow.Split('\n'), line => line.TrimEnd().EndsWith(": write", StringComparison.Ordinal));
        Assert.Equal(1, Count(workflow, "environment:"));

        Assert.Equal(1, Count(workflow, "secrets."));
        var keyed = Assert.Single(publish.Split("\n      - "), step => step.Contains("secrets.CURIO_UPDATE_KEY"));
        Assert.Contains("-Phase Sign", keyed);

        // What a person types reaches the script as a variable, never as part of its text.
        Assert.All(workflow.Split('\n').Where(line => line.Contains("run:")), line => Assert.DoesNotContain("${{", line));
    }

    [Fact]
    public void Every_action_of_the_release_workflow_is_pinned_by_commit()
    {
        // Every workflow, not only the release's: what runs on main can write the caches and artifacts a release meets.
        var used = Directory.GetFiles(Path.Combine(RepoPaths.Root, ".github", "workflows"), "*.yml")
            .SelectMany(file => Uses().Matches(File.ReadAllText(file)).Select(m => m.Groups[1].Value))
            .ToList();

        Assert.Contains(used, action => action.StartsWith("actions/checkout@", StringComparison.Ordinal));
        Assert.All(used.Where(action => !action.StartsWith("./", StringComparison.Ordinal)),
            action => Assert.Matches("@[0-9a-f]{40}$", action));
    }

    [Fact]
    public void A_release_builds_FFmpeg_from_the_pinned_sources_and_no_cache()
    {
        var release = Read(".github", "workflows", "release.yml");
        var ffmpeg = Read(".github", "workflows", "ffmpeg.yml");

        Assert.Contains("cache: false", Block(Block(release, "jobs:", 0), "  ffmpeg:", 2));
        Assert.DoesNotContain("actions/cache", release);
        // The one step restores and saves, so leaving it out does neither.
        Assert.Equal(1, Count(ffmpeg, "uses: actions/cache"));
        var step = Assert.Single(ffmpeg.Split("\n      - "), step => step.Contains("uses: actions/cache"));
        Assert.Contains("if: inputs.cache\n", step);
    }

    [Fact]
    public void CI_and_the_release_run_the_same_self_tests()
    {
        var ci = Read(".github", "workflows", "ci.yml");
        var script = Read("scripts", "release.ps1");
        var tests = Read("scripts", "self-tests.ps1");

        Assert.Contains("scripts/self-tests.ps1 -App", ci);
        Assert.Contains("self-tests.ps1", script);
        Assert.DoesNotContain("--self-test-", ci);

        var known = SelfTestCase().Matches(File.ReadAllText(Path.Combine(RepoPaths.AppSource, "SelfTests.cs")))
            .Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(known);
        Assert.All(known, name => Assert.Contains($"'{name}'", tests));
    }

    [Fact]
    public void The_script_uploads_to_the_repository_the_app_asks() =>
        Assert.Contains($"'{ReleaseFeed.Repository}'", Read("scripts", "release.ps1"));

    [Theory]
    [InlineData("a working copy with changes", "uncommitted changes")]
    [InlineData("a new file that is not committed", "uncommitted changes")]
    [InlineData("a version that is not newer", "not newer than v0.2.0")]
    [InlineData("a version other than the program's", "Directory.Build.props says 0.3.0")]
    [InlineData("a version of another form", "not a version")]
    [InlineData("no notes", "docs/releases/0.2.0.md")]
    [InlineData("no FFmpeg", "a CI run on main")]
    [InlineData("a changed FFmpeg", "ffprobe.exe is not the file")]
    [InlineData("FFmpeg of other scripts", "not made from today's scripts/ffmpeg")]
    [InlineData("signing without built-in keys", "no public key is built in")]
    [InlineData("a commit that is not on origin's main", "not origin's main")]
    public void The_script_refuses(string what, string reason)
    {
        var repo = Repository();
        var version = Version;
        string[] phase = ["-Phase", "Build"];
        switch (what)
        {
            case "a working copy with changes": repo.Write("docs/releases/0.2.0.md", "Other words.\n"); break;
            case "a new file that is not committed": repo.Write("new.txt", "new"); break;
            case "a version that is not newer": repo.Tag("v0.2.0"); break;
            case "a version other than the program's": repo.Props("0.3.0"); repo.Commit(); break;
            case "a version of another form": version = "0.2"; break;
            case "no notes": File.Delete(repo.PathTo("docs/releases/0.2.0.md")); repo.Commit(); break;
            case "no FFmpeg": File.Delete(repo.PathTo("artifacts/ffmpeg/ffmpeg.exe")); break;
            case "a changed FFmpeg": repo.Write("artifacts/ffmpeg/ffprobe.exe", "something else"); break;
            case "FFmpeg of other scripts": repo.Write("scripts/ffmpeg/build.sh", "changed\n"); repo.Commit(); break;
            case "signing without built-in keys":
                repo.Write("pem.txt", "not read");
                phase = ["-Phase", "Sign", "-KeyFile", repo.PathTo("pem.txt")];
                break;
            case "a commit that is not on origin's main": repo.MoveMain(); break;
        }

        var (code, output) = repo.Release(["-Version", version, .. phase]);

        Assert.NotEqual(0, code);
        AssertSays(reason, output);
        Assert.False(Directory.Exists(repo.PathTo("artifacts/release")));
        Assert.False(Directory.Exists(repo.PathTo("artifacts/publish")));
    }

    // The control of the refusals above: with nothing wrong, the script goes on to publish (which this small copy cannot).
    [Fact]
    public void A_clean_copy_gets_as_far_as_publishing()
    {
        var (code, output) = Repository().Release(["-Version", Version, "-Phase", "Build"]);

        Assert.NotEqual(0, code);
        AssertSays("dotnet publish failed", output);
    }

    // Part 1 of the Windows checklist builds a setup file from a branch that is not merged yet.
    [Fact]
    public void With_Trial_a_build_does_not_ask_for_main()
    {
        var repo = Repository();
        repo.MoveMain();

        var (code, output) = repo.Release(["-Version", Version, "-Phase", "Build", "-Trial"]);

        Assert.NotEqual(0, code);
        AssertSays("dotnet publish failed", output);
    }

    [Theory]
    [InlineData("Sign")]
    [InlineData("All")]
    public void Trial_goes_with_the_build_alone(string phase)
    {
        var (code, output) = Repository().Release(["-Version", Version, "-Phase", phase, "-Trial"]);

        Assert.NotEqual(0, code);
        AssertSays("-Trial goes with -Phase Build", output);
    }

    [Fact]
    public void What_was_built_with_Trial_is_neither_signed_nor_published()
    {
        using var key = new ECDsaKey();
        var repo = Trial(key);
        var (built, output) = repo.Release(["-Version", Version, "-Phase", "Build", "-Trial", "-From", repo.FakeApp("exit 1")]);
        Assert.True(built == 0, output);

        var (signed, notSigned) = repo.Release(["-Version", Version, "-Phase", "Sign"], key.Pem);
        var (published, notPublished) = repo.Release(["-Version", Version, "-Phase", "Publish"]);

        Assert.NotEqual(0, signed);
        Assert.Contains("built with -Trial", notSigned);
        Assert.NotEqual(0, published);
        Assert.Contains("trial", notPublished);
        Assert.False(File.Exists(repo.PathTo($"artifacts/release/{Version}/releases.win.json.sig")));
        Assert.Empty(repo.GhCalls);
    }

    // The real vpk, with one of the small Windows programs its own package brings.
    [Fact]
    public void Vpk_packs_a_Windows_program_into_one_full_package()
    {
        using var key = new ECDsaKey();
        var repo = Trial(key);

        var (code, output) = repo.Release(["-Version", Version, "-Phase", "Build", "-From", repo.WindowsApp()]);

        Assert.True(code == 0, output);
        var folder = repo.PathTo($"artifacts/release/{Version}");
        var assets = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "releases.win.json")))!["Assets"]!.AsArray();
        Assert.Equal("Full", (string?)Assert.Single(assets)!["Type"]);
        Assert.All(FourFiles[..3], name => Assert.True(new FileInfo(Path.Combine(folder, name)) is { Exists: true, Length: > 0 }, name));
    }

    // vpk logs that it failed and still ends with 0.
    [Fact]
    public void A_Curio_exe_that_is_no_Windows_program_is_refused()
    {
        using var key = new ECDsaKey();
        var repo = Trial(key);

        var (code, output) = repo.Release(["-Version", Version, "-Phase", "Build", "-From", repo.NoWindowsApp()]);

        Assert.NotEqual(0, code);
        Assert.Contains("vpk pack failed", output);
        Assert.False(File.Exists(repo.PathTo($"artifacts/release/{Version}.json")));
    }

    [Fact]
    public void A_trial_makes_the_four_files_and_uploads_nothing()
    {
        using var key = new ECDsaKey();
        var repo = Trial(key);
        var app = repo.FakeApp($"echo list=ok version={Version}");
        repo.MoveMain();

        var (code, output) = repo.Release(["-Version", Version, "-From", app], key.Pem);

        Assert.True(code == 0, output);
        var folder = repo.PathTo($"artifacts/release/{Version}");
        foreach (var name in FourFiles) Assert.True(new FileInfo(Path.Combine(folder, name)) is { Exists: true, Length: > 0 }, name);
        var signed = SignedList.Read(File.ReadAllBytes(Path.Combine(folder, "releases.win.json")),
            File.ReadAllText(Path.Combine(folder, "releases.win.json.sig")), [key.Public]);
        var package = File.ReadAllBytes(Path.Combine(folder, signed.FileName));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(package)), signed.Sha256);
        Assert.Equal(package.Length, signed.Size);

        // The app checked with the keys built into it, and no program but the key tool was given the key.
        var called = File.ReadAllText(repo.AppLog);
        Assert.Contains("--self-test-update-list", called);
        Assert.Contains("key=none", called);
        Assert.DoesNotContain("key=given", called);
        AssertNoKey(key, output + called);
        Assert.Empty(repo.GhCalls);
        Assert.Contains("nothing is uploaded", output);

        var (published, refusal) = repo.Release(["-Version", Version, "-Phase", "Publish"]);
        Assert.NotEqual(0, published);
        Assert.Contains("trial", refusal);
        Assert.Empty(repo.GhCalls);
    }

    [Fact]
    public void A_key_file_signs_as_well_and_is_not_touched()
    {
        using var key = new ECDsaKey();
        var repo = Trial(key);
        repo.Write("out-of-the-way.pem", key.Pem);

        var (code, output) = repo.Release(["-Version", Version, "-From", repo.FakeApp($"echo list=ok version={Version}"),
            "-KeyFile", repo.PathTo("out-of-the-way.pem")]);

        Assert.True(code == 0, output);
        Assert.True(File.Exists(repo.PathTo($"artifacts/release/{Version}/releases.win.json.sig")));
        Assert.Equal(key.Pem, File.ReadAllText(repo.PathTo("out-of-the-way.pem")));
        AssertNoKey(key, output);
    }

    [Fact]
    public void A_signature_the_app_does_not_accept_stops_the_release()
    {
        using var key = new ECDsaKey();
        var repo = Trial(key);

        var (code, output) = repo.Release(["-Version", Version, "-From", repo.FakeApp("echo UpdateException: NotSigned >&2; exit 1")],
            key.Pem);

        Assert.NotEqual(0, code);
        Assert.Contains("does not accept", output);
        Assert.Contains("Changing the keys", output);
        Assert.False(File.Exists(repo.PathTo($"artifacts/release/{Version}/releases.win.json.sig")));
        AssertNoKey(key, output);
    }

    // A PC that was off for a while sees only the newest release, so every release must fit every version that is out.
    [Fact]
    public void A_key_that_a_released_version_does_not_carry_is_refused()
    {
        using var key = new ECDsaKey();
        using var first = new ECDsaKey();
        var repo = Trial(key);
        repo.ReleasedElsewhere("v0.1.0", KeysFile(first));

        var (code, output) = repo.Release(["-Version", Version, "-From", repo.FakeApp($"echo list=ok version={Version}")], key.Pem);

        Assert.NotEqual(0, code);
        Assert.Contains("no key of v0.1.0", output);
        Assert.Contains("Changing the keys", output);
        Assert.False(File.Exists(repo.PathTo($"artifacts/release/{Version}/releases.win.json.sig")));
        AssertNoKey(key, output);
    }

    [Fact]
    public void The_spare_of_the_released_version_signs_the_release_after_a_change_of_keys()
    {
        using var everyday = new ECDsaKey();
        using var spare = new ECDsaKey();
        using var newSpare = new ECDsaKey();
        var repo = Trial(spare, newSpare);
        repo.ReleasedElsewhere("v0.1.0", KeysFile(everyday, spare));

        var (code, output) = repo.Release(["-Version", Version, "-From", repo.FakeApp($"echo list=ok version={Version}")], spare.Pem);

        Assert.True(code == 0, output);
    }

    [Fact]
    public void Every_released_version_is_asked_not_only_the_first()
    {
        using var key = new ECDsaKey();
        using var later = new ECDsaKey();
        var repo = Trial(key);
        repo.ReleasedElsewhere("v0.1.1", KeysFile(later));

        var (code, output) = repo.Release(["-Version", Version, "-From", repo.FakeApp($"echo list=ok version={Version}")], key.Pem);

        Assert.NotEqual(0, code);
        Assert.Contains("no key of v0.1.1", output);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("public static class ReleaseKeys { }")]
    public void A_released_version_whose_keys_cannot_be_read_is_refused(string? keys)
    {
        using var key = new ECDsaKey();
        var repo = Trial(key);
        repo.ReleasedElsewhere("v0.1.1", keys);

        var (code, output) = repo.Release(["-Version", Version, "-From", repo.FakeApp($"echo list=ok version={Version}")], key.Pem);

        Assert.NotEqual(0, code);
        Assert.Contains("v0.1.1", output);
        Assert.False(File.Exists(repo.PathTo($"artifacts/release/{Version}/releases.win.json.sig")));
    }

    [Fact]
    public void Before_the_first_release_there_is_no_older_key_to_fit()
    {
        using var key = new ECDsaKey();
        var repo = Trial(key);
        repo.DeleteTag("v0.1.0");

        var (code, output) = repo.Release(["-Version", Version, "-From", repo.FakeApp($"echo list=ok version={Version}")], key.Pem);

        Assert.True(code == 0, output);
    }

    [Fact]
    public void A_package_changed_after_the_build_is_not_signed()
    {
        using var key = new ECDsaKey();
        var repo = Trial(key);
        var app = repo.FakeApp($"echo list=ok version={Version}");
        var (built, output) = repo.Release(["-Version", Version, "-Phase", "Build", "-From", app]);
        Assert.True(built == 0, output);
        File.AppendAllText(repo.PathTo($"artifacts/release/{Version}/CurioApp-{Version}-full.nupkg"), "more");

        var (code, refusal) = repo.Release(["-Version", Version, "-Phase", "Sign"], key.Pem);

        Assert.NotEqual(0, code);
        Assert.Contains("changed since it was built", refusal);
        Assert.False(File.Exists(repo.PathTo($"artifacts/release/{Version}/releases.win.json.sig")));
    }

    [Fact]
    public void Publishing_makes_a_draft_with_the_four_files_and_only_then_publishes_it()
    {
        using var key = new ECDsaKey();
        var repo = Built(key);

        var (code, output) = repo.Release(["-Version", Version, "-Phase", "Publish"]);

        Assert.True(code == 0, output);
        var create = Assert.Single(repo.GhCalls, call => call.StartsWith("release create v0.2.0 ", StringComparison.Ordinal));
        Assert.All(FourFiles, name => Assert.Contains($"/artifacts/release/0.2.0/{name} ", create));
        Assert.Contains("--draft", create);
        Assert.Contains("--prerelease", create);
        Assert.Contains($"--target {repo.Head} ", create);
        Assert.Contains("--notes-file docs/releases/0.2.0.md", create);
        Assert.Equal("release edit v0.2.0 --repo RAZUMNO/Curio --draft=false", repo.GhCalls[^1]);
    }

    [Fact]
    public void An_upload_that_fails_is_never_published()
    {
        using var key = new ECDsaKey();
        var repo = Built(key);
        repo.Gh("fails");

        var (code, output) = repo.Release(["-Version", Version, "-Phase", "Publish"]);

        Assert.NotEqual(0, code);
        Assert.DoesNotContain(repo.GhCalls, call => call.Contains("--draft=false"));
        Assert.Contains("https://github.com/RAZUMNO/Curio/releases", output);
        Assert.Contains("releases.win.json.sig", output);
    }

    [Theory]
    [InlineData("extra")]
    [InlineData("released")]
    [InlineData("wrong-digest")]
    public void A_draft_that_is_not_as_uploaded_is_not_published(string what)
    {
        using var key = new ECDsaKey();
        var repo = Built(key);
        repo.Gh(what);

        var (code, output) = repo.Release(["-Version", Version, "-Phase", "Publish"]);

        Assert.NotEqual(0, code);
        Assert.Contains("the draft v0.2.0", output);
        Assert.DoesNotContain(repo.GhCalls, call => call.Contains("--draft=false"));
    }

    // An older gh, or GitHub, names no digest: the names and sizes must do.
    [Fact]
    public void A_draft_without_digests_is_published()
    {
        using var key = new ECDsaKey();
        var repo = Built(key);
        repo.Gh("no-digest");

        var (code, output) = repo.Release(["-Version", Version, "-Phase", "Publish"]);

        Assert.True(code == 0, output);
    }

    [Fact]
    public void A_GitHub_that_cannot_say_whether_the_release_exists_stops_the_upload()
    {
        using var key = new ECDsaKey();
        var repo = Built(key);
        repo.Gh("down");

        var (code, output) = repo.Release(["-Version", Version, "-Phase", "Publish"]);

        Assert.NotEqual(0, code);
        Assert.Contains("HTTP 502", output);
        Assert.DoesNotContain(repo.GhCalls, call => call.StartsWith("release create", StringComparison.Ordinal));
    }

    [Fact]
    public void Publishing_asks_for_the_origin_it_uploads_to()
    {
        using var key = new ECDsaKey();
        var repo = Built(key);

        foreach (var address in new[] { "https://github.com/someone/Curio", "https://github.com/RAZUMNO/Curio-archive.git",
                     "https://example.invalid/RAZUMNO/Curio", "git@github.com:someone/Curio.git" })
        {
            repo.Origin(address);
            var (code, output) = repo.Release(["-Version", Version, "-Phase", "Publish"]);
            Assert.NotEqual(0, code);
            Assert.Contains("origin is not github.com/RAZUMNO/Curio", output);
        }

        Assert.Empty(repo.GhCalls);
        foreach (var address in new[] { "https://github.com/razumno/curio.git", "git@github.com:RAZUMNO/Curio",
                     "ssh://git@github.com/RAZUMNO/Curio.git", "https://GitHub.com/RAZUMNO/Curio/" })
        {
            repo.Origin(address);
            var (_, output) = repo.Release(["-Version", Version, "-Phase", "Publish"]);
            Assert.DoesNotContain("origin is not", output);
            // The first publishes; the others get as far as finding its release.
            Assert.True(output.Contains("Published v0.2.0") || output.Contains("a release v0.2.0 already"), output);
        }
    }

    [Fact]
    public void Publishing_refuses_when_main_has_moved()
    {
        using var key = new ECDsaKey();
        var repo = Built(key);
        repo.MoveMain();

        var (code, output) = repo.Release(["-Version", Version, "-Phase", "Publish"]);

        Assert.NotEqual(0, code);
        Assert.Contains("not origin's main", output);
        Assert.Empty(repo.GhCalls);
    }

    [Fact]
    public void Without_gh_the_script_says_where_the_files_are()
    {
        using var key = new ECDsaKey();
        var repo = Built(key);

        var (code, output) = repo.Release(["-Version", Version, "-Phase", "Publish"], gh: false);

        Assert.NotEqual(0, code);
        Assert.Contains($"releases/new?tag=v0.2.0&target={repo.Head}&prerelease=1", output);
        Assert.Contains("Curio-Setup.exe", output);
    }

    private static readonly string[] FourFiles =
        ["Curio-Setup.exe", "CurioApp-0.2.0-full.nupkg", "releases.win.json", "releases.win.json.sig"];

    private static string Read(params string[] path) =>
        File.ReadAllText(Path.Combine([RepoPaths.Root, .. path])).ReplaceLineEndings("\n");

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    // The lines under the one that begins with `head`, down to the next line that is indented no deeper.
    private static string Block(string yaml, string head, int indent)
    {
        var lines = yaml.Split('\n').SkipWhile(line => !line.StartsWith(head, StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(lines);
        return string.Join('\n', lines.Take(1).Concat(lines.Skip(1)
            .TakeWhile(line => line.Trim().Length == 0 || line.Length - line.TrimStart().Length > indent)));
    }

    // The script reads the keys of a released version out of the source file with a pattern of its own.
    [Fact]
    public void The_script_reads_the_built_in_keys_from_their_file()
    {
        var script = File.ReadAllText(Path.Combine(RepoPaths.Root, "scripts", "release.ps1"));
        var pattern = Regex.Match(script, @"\[regex\]::Matches\(\$code, '([^']+)'\)").Groups[1].Value;
        Assert.NotEmpty(pattern);
        var code = File.ReadLines(Path.Combine(RepoPaths.Src, "Curio.Online", "Updates", "ReleaseKeys.cs"))
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal));

        var read = Regex.Matches(string.Join('\n', code), pattern).Select(match => match.Groups[1].Value);

        Assert.Equal(ReleaseKeys.All, read);
    }

    private static List<string> Keys(string block, int indent) => block.Split('\n').Skip(1)
        .Where(line => line.Length - line.TrimStart().Length == indent && line.TrimStart() is [not '#', ..])
        .Select(line => line.Trim().Split(':')[0]).ToList();

    // Assert.Contains cuts a long output short, and what the script lists after a colon is what tells why.
    private static void AssertSays(string part, string output) => Assert.True(output.Contains(part, StringComparison.Ordinal), output);

    private static void AssertNoKey(ECDsaKey key, string text) => Assert.All(
        key.Pem.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !line.StartsWith('-')),
        line => Assert.DoesNotContain(line.Trim(), text));

    private ReleaseRepository Repository() => new(_temp.Path);

    private static string KeysFile(params ECDsaKey[] keys) => $$"""
        namespace Curio.Online.Updates;

        public static class ReleaseKeys
        {
            public static IReadOnlyList<string> All { get; } = [{{string.Join(", ", keys.Select(k => $"\"{k.Public}\""))}}];
        }
        """;

    // The copy with what the trial of a release needs besides the script: the key tool, its sources and vpk. The tag
    // v0.1.0 is a released version with the same keys.
    private ReleaseRepository Trial(params ECDsaKey[] keys)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in for the published app is a shell script: a trial is made on Linux");
        var repo = Repository();
        foreach (var file in new[] { "global.json", "Directory.Packages.props", ".config/dotnet-tools.json", "src/Curio.App/Assets/curio.ico" })
        {
            repo.Copy(file);
        }

        foreach (var folder in new[] { "tools/Curio.Release", "src/Curio.Online", "src/Curio.Core" }) repo.CopyFolder(folder);
        repo.Write("src/Curio.Online/Updates/ReleaseKeys.cs", KeysFile(keys));
        repo.Commit();
        repo.DeleteTag("v0.1.0");
        repo.Tag("v0.1.0");
        return repo;
    }

    // As a build for a release would have left it. A real one needs the Windows publish, so a trial is re-labelled.
    private ReleaseRepository Built(ECDsaKey key)
    {
        var repo = Trial(key);
        var (code, output) = repo.Release(["-Version", Version, "-From", repo.FakeApp($"echo list=ok version={Version}")], key.Pem);
        Assert.True(code == 0, output);
        var record = repo.PathTo($"artifacts/release/{Version}.json");
        var json = JsonNode.Parse(File.ReadAllText(record))!;
        json["trial"] = false;
        json["commit"] = repo.Head;
        File.WriteAllText(record, json.ToJsonString());
        return repo;
    }

    /// <summary>A key pair made when the test runs, with its private half as the text the script is given.</summary>
    private sealed class ECDsaKey : IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public string Pem => _key.ExportPkcs8PrivateKeyPem();

        public string Public => Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());

        public void Dispose() => _key.Dispose();
    }

    private sealed class ReleaseRepository
    {
        private readonly string _root;
        private readonly string _outside;
        private readonly string _pwsh;
        private readonly string _origin;

        public ReleaseRepository(string temp)
        {
            _pwsh = OnPath("pwsh")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools",
                    OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh");
            Assert.SkipUnless(File.Exists(_pwsh), "PowerShell 7 (pwsh) is not installed: dotnet tool install --global PowerShell");

            _root = Path.Combine(temp, "repo");
            _outside = Path.Combine(temp, "outside");
            Directory.CreateDirectory(_outside);
            Directory.CreateDirectory(_root);
            foreach (var file in new[] { "scripts/release.ps1", "scripts/self-tests.ps1", "scripts/ffmpeg/versions.sh", "scripts/ffmpeg/build.sh" })
            {
                Copy(file);
            }

            Write(".gitignore", "artifacts/\nbin/\nobj/\n*.pem\npem.txt\n");
            Props(Version);
            Write("docs/releases/0.2.0.md", "Something new.\n");
            Write("src/Curio.Online/Updates/ReleaseKeys.cs", "public static IReadOnlyList<string> All { get; } = [];\n");
            Ffmpeg();

            var origin = Path.Combine(_outside, "origin.git");
            Git(_outside, "init", "--quiet", "--bare", origin);
            Git(_root, "init", "--quiet");
            Git(_root, "remote", "add", "origin", origin);
            _origin = origin;
            Origin($"https://github.com/{ReleaseFeed.Repository}");
            Commit();
            Tag("v0.1.0");
        }

        public string Head => Git(_root, "rev-parse", "HEAD").Trim();

        public string AppLog => Path.Combine(_outside, "app.log");

        public IReadOnlyList<string> GhCalls =>
            File.Exists(Path.Combine(_outside, "gh.log")) ? File.ReadAllLines(Path.Combine(_outside, "gh.log")) : [];

        public string PathTo(string file) => Path.Combine(_root, file.Replace('/', Path.DirectorySeparatorChar));

        public void Write(string file, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathTo(file))!);
            File.WriteAllText(PathTo(file), text);
        }

        public void Copy(string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathTo(file))!);
            File.Copy(Path.Combine(RepoPaths.Root, file), PathTo(file), overwrite: true);
        }

        public void CopyFolder(string folder)
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, folder), "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(RepoPaths.Root, file).Replace('\\', '/');
                if (!relative.Split('/').Any(part => part is "bin" or "obj")) Copy(relative);
            }
        }

        public void Props(string version)
        {
            var props = XDocument.Load(Path.Combine(RepoPaths.Root, "Directory.Build.props"));
            props.Descendants("Version").Single().Value = version;
            Write("Directory.Build.props", props.ToString());
        }

        public void Commit()
        {
            Git(_root, "add", "--all");
            Git(_root, "commit", "--quiet", "--allow-empty", "-m", "test");
            Git(_root, "push", "--quiet", "--force", "origin", "HEAD:refs/heads/main");
        }

        /// <summary>The address origin is configured with. Git is led to the local one, so nothing leaves the machine.</summary>
        public void Origin(string address)
        {
            Git(_root, "config", "remote.origin.url", address);
            Git(_root, "config", "--add", $"url.{_origin}.insteadOf", address);
        }

        /// <summary>Someone else's commit lands on origin's main.</summary>
        public void MoveMain()
        {
            var other = Git(_root, "commit-tree", "HEAD^{tree}", "-p", "HEAD", "-m", "other").Trim();
            Git(_root, "push", "--quiet", "origin", $"{other}:refs/heads/main");
        }

        /// <summary>Makes the stand-in for gh behave in one of its odd ways.</summary>
        public void Gh(string what) => File.WriteAllText(Path.Combine(_outside, "gh-" + what), "");

        /// <summary>A folder whose Curio.exe is a small Windows program, one that vpk's own package brings.</summary>
        public string WindowsApp()
        {
            var version = (string)JsonNode.Parse(Read(".config", "dotnet-tools.json"))!["tools"]!["vpk"]!["version"]!;
            var packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
            var program = Path.Combine(packages, "vpk", version, "vendor", "stub_x64.exe");
            Assert.SkipUnless(File.Exists(program), "vpk is not restored: dotnet tool restore");
            var folder = Path.Combine(_outside, "windows-app");
            Directory.CreateDirectory(folder);
            File.Copy(program, Path.Combine(folder, "Curio.exe"));
            return folder;
        }

        public string NoWindowsApp()
        {
            var folder = Path.Combine(_outside, "no-windows-app");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "Curio.exe"), "not a program");
            return folder;
        }

        public void Tag(string name)
        {
            Git(_root, "tag", name);
            Git(_root, "push", "--quiet", "origin", name);
        }

        public void DeleteTag(string name)
        {
            Git(_root, "push", "--quiet", "origin", $":refs/tags/{name}");
            Git(_root, "tag", "-d", name);
        }

        /// <summary>
        /// A version released from another copy: its tag and commit are on origin only, as in the shallow checkout of
        /// GitHub Actions. Its ReleaseKeys.cs holds <paramref name="keys"/>, or is not there.
        /// </summary>
        public void ReleasedElsewhere(string tag, string? keys)
        {
            var other = Path.Combine(_outside, "other-" + tag);
            Git(_outside, "clone", "--quiet", "--branch", "main", _origin, other);
            var file = Path.Combine(other, "src", "Curio.Online", "Updates", "ReleaseKeys.cs");
            if (keys is null) File.Delete(file);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, keys);
            }

            Git(other, "add", "--all");
            Git(other, "commit", "--quiet", "--allow-empty", "-m", tag);
            if (Git(_root, "tag", "--list", tag).Length != 0) DeleteTag(tag);
            Git(other, "tag", "--force", tag);
            Git(other, "push", "--quiet", "--force", "origin", $"refs/tags/{tag}");
        }

        /// <summary>
        /// A folder with a stand-in for the published app: it notes how it was called and then does this. It is a shell
        /// script, which vpk cannot pack, so vpk gets a stand-in too: it hands over a package made here.
        /// </summary>
        public string FakeApp(string then)
        {
            var folder = Path.Combine(_outside, "app");
            Directory.CreateDirectory(folder);
            Script(Path.Combine(folder, "Curio.exe"),
                $"echo \"$@\" >> '{AppLog}'\n"
                + $"if [ -n \"$CURIO_UPDATE_KEY\" ]; then echo key=given >> '{AppLog}'; else echo key=none >> '{AppLog}'; fi\n"
                + then + "\n");
            Pack(folder);
            return folder;
        }

        private void Pack(string app)
        {
            var packed = Path.Combine(_outside, "packed");
            Directory.CreateDirectory(packed);
            var package = Path.Combine(packed, $"CurioApp-{Version}-full.nupkg");
            File.Delete(package);
            using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(Path.Combine(app, "Curio.exe"), "lib/app/Curio.exe");
            }

            var bytes = File.ReadAllBytes(package);
            File.WriteAllText(Path.Combine(packed, "CurioApp-win-Setup.exe"), "setup");
            File.WriteAllText(Path.Combine(packed, "releases.win.json"), $$"""
                {"Assets":[{"PackageId":"CurioApp","Version":"{{Version}}","Type":"Full","FileName":"{{Path.GetFileName(package)}}","SHA256":"{{Convert.ToHexString(SHA256.HashData(bytes))}}","Size":{{bytes.Length}}}]}
                """);
        }

        public (int Code, string Output) Release(string[] arguments, string? key = null, bool gh = true)
        {
            var start = new ProcessStartInfo(_pwsh)
            {
                WorkingDirectory = _outside,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-File", PathTo("scripts/release.ps1") }.Concat(arguments))
            {
                start.ArgumentList.Add(argument);
            }

            var environment = start.Environment;
            environment.Remove("CURIO_UPDATE_KEY");
            environment.Remove("GH_TOKEN");
            environment.Remove("GITHUB_TOKEN");
            IgnoreMachinesGit(environment);
            if (key is not null) environment["CURIO_UPDATE_KEY"] = key;
            // The owner's PC: numbers and dates must not depend on it.
            environment["LANG"] = environment["LC_ALL"] = "ru_RU.UTF-8";
            // No build server may stay behind with the temporary folder.
            environment["MSBUILDDISABLENODEREUSE"] = "1";
            environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
            environment["UseSharedCompilation"] = "false";
            if (!OperatingSystem.IsWindows()) environment["PATH"] = Tools(gh);

            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, output + error.Result);
        }

        // A search path of its own: the real gh is never on it.
        private string Tools(bool gh)
        {
            var tools = Path.Combine(_outside, "tools");
            if (Directory.Exists(tools)) Directory.Delete(tools, recursive: true);
            Directory.CreateDirectory(tools);
            foreach (var name in new[] { "git", "bash", "cat", "chmod", "cp", "sh", "uname" })
            {
                if (OnPath(name) is { } found) File.CreateSymbolicLink(Path.Combine(tools, name), found);
            }

            // vpk's stand-in (see FakeApp); everything else goes to the real dotnet.
            Script(Path.Combine(tools, "dotnet"),
                $$"""
                if [ "$1" = vpk ] && [ -d '{{Path.Combine(_outside, "packed")}}' ]; then
                  while [ $# -gt 1 ]; do [ "$1" != --outputDir ] || out=$2; shift; done
                  /bin/mkdir -p "$out" && /bin/cp '{{Path.Combine(_outside, "packed")}}'/* "$out"/
                  exit
                fi
                exec '{{OnPath("dotnet")}}' "$@"
                """);

            if (gh)
            {
                // Notes every call; a release is there only after it was made, with the files it was given.
                var log = Path.Combine(_outside, "gh.log");
                var made = Path.Combine(_outside, "gh.assets");
                var odd = Path.Combine(_outside, "gh-");
                Script(Path.Combine(tools, "gh"),
                    $$"""
                    echo "$@" >> '{{log}}'
                    case "$2" in
                      view)
                        [ ! -f '{{odd}}down' ] || { echo 'HTTP 502: Bad Gateway' >&2; exit 1; }
                        [ -f '{{made}}' ] || { echo 'release not found' >&2; exit 1; }
                        draft=true; [ ! -f '{{odd}}released' ] || draft=false
                        printf '{"isDraft":%s,"assets":[' "$draft"; cat '{{made}}'
                        [ ! -f '{{odd}}extra' ] || printf ',{"name":"other.exe","size":1}'
                        printf ']}' ;;
                      create)
                        [ ! -f '{{odd}}fails' ] || exit 1
                        comma=
                        for a in "$@"; do
                          case "$a" in
                            */artifacts/release/*)
                              hash=$(/usr/bin/sha256sum "$a"); digest=",\"digest\":\"sha256:${hash%% *}\""
                              [ ! -f '{{odd}}wrong-digest' ] || digest=',"digest":"sha256:0000"'
                              [ ! -f '{{odd}}no-digest' ] || digest=',"digest":null'
                              printf '%s{"name":"%s","size":%s%s}' "$comma" "${a##*/}" "$(/usr/bin/stat -c %s "$a")" "$digest" >> '{{made}}'
                              comma=, ;;
                          esac
                        done ;;
                    esac
                    """);
            }

            return tools;
        }

        private static void Script(string path, string body)
        {
            File.WriteAllText(path, "#!/bin/sh\n" + body.ReplaceLineEndings("\n"));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        // What scripts/ffmpeg/build.sh writes beside the two programs.
        private void Ffmpeg()
        {
            Write("artifacts/ffmpeg/ffmpeg.exe", "ffmpeg");
            Write("artifacts/ffmpeg/ffprobe.exe", "ffprobe");
            var sums = string.Concat(new[] { "versions.sh", "build.sh" }.Select(name => $"{Hash($"scripts/ffmpeg/{name}")}  {name}\n"));
            Write("artifacts/ffmpeg/ffmpeg-manifest.json", $$"""
                {
                  "Version": "0",
                  "FfmpegSha256": "{{Hash("artifacts/ffmpeg/ffmpeg.exe")}}",
                  "FfprobeSha256": "{{Hash("artifacts/ffmpeg/ffprobe.exe")}}",
                  "ConfigHash": "{{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sums)))}}"
                }
                """);
        }

        private string Hash(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(PathTo(file))));

        private static string? OnPath(string name) => (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator)
            .Select(folder => Path.Combine(folder, OperatingSystem.IsWindows() ? name + ".exe" : name))
            .FirstOrDefault(File.Exists);

        // Nobody's own settings, for the script and for the git that builds the copy alike: they may rewrite addresses, and
        // a copy committed with core.autocrlf (Git for Windows) looks changed to a git without it.
        private void IgnoreMachinesGit(IDictionary<string, string?> environment) =>
            environment["GIT_CONFIG_GLOBAL"] = environment["GIT_CONFIG_SYSTEM"] = Path.Combine(_outside, "no-git-config");

        private string Git(string folder, params string[] arguments)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false" }
                .Concat(arguments))
            {
                start.ArgumentList.Add(argument);
            }

            IgnoreMachinesGit(start.Environment);
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, error.Result);
            return output;
        }
    }

    [GeneratedRegex(@"^\s*(?:- )?uses:\s*(\S+)", RegexOptions.Multiline)]
    private static partial Regex Uses();

    [GeneratedRegex("case \\[\"(--self-test-[a-z-]+)\"")]
    private static partial Regex SelfTestCase();
}
