using System.Diagnostics;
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
        var used = new[] { "release.yml", "ffmpeg.yml" }
            .SelectMany(file => Uses().Matches(Read(".github", "workflows", file)).Select(m => m.Groups[1].Value))
            .ToList();

        Assert.Contains(used, action => action.StartsWith("actions/checkout@", StringComparison.Ordinal));
        Assert.All(used.Where(action => !action.StartsWith("./", StringComparison.Ordinal)),
            action => Assert.Matches("@[0-9a-f]{40}$", action));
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
    [InlineData("no FFmpeg", "artifacts/ffmpeg")]
    [InlineData("a changed FFmpeg", "ffprobe.exe is not the file")]
    [InlineData("FFmpeg of other scripts", "not made from today's scripts/ffmpeg")]
    [InlineData("signing without built-in keys", "no public key is built in")]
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
        }

        var (code, output) = repo.Release(["-Version", version, .. phase]);

        Assert.NotEqual(0, code);
        Assert.Contains(reason, output);
        Assert.False(Directory.Exists(repo.PathTo("artifacts/release")));
        Assert.False(Directory.Exists(repo.PathTo("artifacts/publish")));
    }

    // The control of the refusals above: with nothing wrong, the script goes on to publish (which this small copy cannot).
    [Fact]
    public void A_clean_copy_gets_as_far_as_publishing()
    {
        var (code, output) = Repository().Release(["-Version", Version, "-Phase", "Build"]);

        Assert.NotEqual(0, code);
        Assert.Contains("dotnet publish failed", output);
    }

    [Fact]
    public void A_trial_makes_the_four_files_and_uploads_nothing()
    {
        using var key = new ECDsaKey();
        var repo = Trial(key);
        var app = repo.FakeApp($"echo list=ok version={Version}");

        var (code, output) = repo.Release(["-Version", Version, "-From", app], key.Pem);

        Assert.True(code == 0, output);
        var folder = repo.PathTo($"artifacts/release/{Version}");
        foreach (var name in FourFiles) Assert.True(new FileInfo(Path.Combine(folder, name)) is { Exists: true, Length: > 0 }, name);
        var signed = SignedList.Read(File.ReadAllBytes(Path.Combine(folder, "releases.win.json")),
            File.ReadAllText(Path.Combine(folder, "releases.win.json.sig")), [key.Public]);
        var package = File.ReadAllBytes(Path.Combine(folder, signed.FileName));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(package)), signed.Sha256);
        Assert.Equal(package.Length, signed.Size);
        var assets = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "releases.win.json")))!["Assets"]!.AsArray();
        Assert.Equal("Full", (string?)Assert.Single(assets)!["Type"]);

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
        Assert.False(File.Exists(repo.PathTo($"artifacts/release/{Version}/releases.win.json.sig")));
        AssertNoKey(key, output);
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
        repo.Write("gh-fails", "");

        var (code, output) = repo.Release(["-Version", Version, "-Phase", "Publish"]);

        Assert.NotEqual(0, code);
        Assert.DoesNotContain(repo.GhCalls, call => call.Contains("--draft=false"));
        Assert.Contains("https://github.com/RAZUMNO/Curio/releases", output);
        Assert.Contains("releases.win.json.sig", output);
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

    private static List<string> Keys(string block, int indent) => block.Split('\n').Skip(1)
        .Where(line => line.Length - line.TrimStart().Length == indent && line.TrimStart() is [not '#', ..])
        .Select(line => line.Trim().Split(':')[0]).ToList();

    private static void AssertNoKey(ECDsaKey key, string text) => Assert.All(
        key.Pem.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !line.StartsWith('-')),
        line => Assert.DoesNotContain(line.Trim(), text));

    private ReleaseRepository Repository() => new(_temp.Path);

    // The copy with what the trial of a release needs besides the script: the key tool, its sources and vpk.
    private ReleaseRepository Trial(ECDsaKey key)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in for the published app is a shell script: a trial is made on Linux");
        var repo = Repository();
        foreach (var file in new[] { "global.json", "Directory.Packages.props", ".config/dotnet-tools.json", "src/Curio.App/Assets/curio.ico" })
        {
            repo.Copy(file);
        }

        foreach (var folder in new[] { "tools/Curio.Release", "src/Curio.Online", "src/Curio.Core" }) repo.CopyFolder(folder);
        repo.Write("src/Curio.Online/Updates/ReleaseKeys.cs", $$"""
            namespace Curio.Online.Updates;

            public static class ReleaseKeys
            {
                public static IReadOnlyList<string> All { get; } = ["{{key.Public}}"];
            }
            """);
        repo.Commit();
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

            Write(".gitignore", "artifacts/\nbin/\nobj/\n*.pem\npem.txt\ngh-fails\n");
            Props(Version);
            Write("docs/releases/0.2.0.md", "Something new.\n");
            Write("src/Curio.Online/Updates/ReleaseKeys.cs", "public static IReadOnlyList<string> All { get; } = [];\n");
            Ffmpeg();

            var origin = Path.Combine(_outside, "origin.git");
            Git(_outside, "init", "--quiet", "--bare", origin);
            Git(_root, "init", "--quiet");
            Git(_root, "remote", "add", "origin", origin);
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
        }

        public void Tag(string name)
        {
            Git(_root, "tag", name);
            Git(_root, "push", "--quiet", "origin", name);
        }

        /// <summary>A folder with a stand-in for the published app: it notes how it was called and then does this.</summary>
        public string FakeApp(string then)
        {
            var folder = Path.Combine(_outside, "app");
            Directory.CreateDirectory(folder);
            Script(Path.Combine(folder, "Curio.exe"),
                $"echo \"$@\" >> '{AppLog}'\n"
                + $"if [ -n \"$CURIO_UPDATE_KEY\" ]; then echo key=given >> '{AppLog}'; else echo key=none >> '{AppLog}'; fi\n"
                + then + "\n");
            return folder;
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
            foreach (var name in new[] { "git", "dotnet", "bash", "cat", "chmod", "cp", "sh", "uname" })
            {
                if (OnPath(name) is { } found) File.CreateSymbolicLink(Path.Combine(tools, name), found);
            }

            if (gh)
            {
                // Notes every call; a release is there only after it was made, with the files it was given.
                var log = Path.Combine(_outside, "gh.log");
                var made = Path.Combine(_outside, "gh.assets");
                Script(Path.Combine(tools, "gh"),
                    $$"""
                    echo "$@" >> '{{log}}'
                    case "$2" in
                      view) [ -f '{{made}}' ] || exit 1; printf '{"isDraft":true,"assets":['; cat '{{made}}'; printf ']}' ;;
                      create)
                        [ ! -f '{{PathTo("gh-fails")}}' ] || exit 1
                        comma=
                        for a in "$@"; do
                          case "$a" in
                            */artifacts/release/*)
                              printf '%s{"name":"%s","size":%s}' "$comma" "${a##*/}" "$(/usr/bin/stat -c %s "$a")" >> '{{made}}'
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

        private static string Git(string folder, params string[] arguments)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false" }
                .Concat(arguments))
            {
                start.ArgumentList.Add(argument);
            }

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
