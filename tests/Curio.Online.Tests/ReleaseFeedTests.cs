using System.Net;
using System.Text;
using Curio.Online.Updates;

namespace Curio.Online.Tests;

public sealed class ReleaseFeedTests : IDisposable
{
    private static readonly byte[] Package = [.. Enumerable.Range(0, 200_000).Select(i => (byte)i)];

    private readonly TestKey _key = new();
    private readonly FakeGitHub _github = new();
    private readonly FakeTime _time = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("curio-feed-").FullName;

    public void Dispose()
    {
        _key.Dispose();
        _github.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Target => Path.Combine(_dir, "package.nupkg");

    private ReleaseFeed Feed(string current = "0.1.0") => new(_github, Version.Parse(current), [_key.Public], _time);

    private void Publish(params string[] versions)
    {
        _github.Releases([.. versions.Select(v => FakeGitHub.Release(v))]);
        foreach (var version in versions) _github.Publish(version, _key, Package);
    }

    private void Releases((string Version, bool Test)[] releases)
    {
        _github.Releases([.. releases.Select(r => FakeGitHub.Release(r.Version, prerelease: r.Test))]);
        foreach (var (version, _) in releases) _github.Publish(version, _key, Package);
    }

    private static async Task<UpdateProblem> Problem(Task task) => (await Assert.ThrowsAsync<UpdateException>(() => task)).Problem;

    private async Task<ReleaseOffer> Offer()
    {
        Publish("0.2.0");
        return (await Feed().FindAsync(false, false, Ct)).Offer!;
    }

    private string PackageAddress => FakeGitHub.Download("0.2.0", FakeGitHub.PackageName("0.2.0"));

    [Fact]
    public async Task The_highest_version_with_all_files_wins()
    {
        // As GitHub answers: 0.3.0 without its signature, 0.2.1 a draft, two tags that are no version, 0.1.5 newer than 0.2.0.
        _github.Answer(FakeGitHub.Api, File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, "fixtures", "updates", "github-releases.json")));
        _github.Publish("0.2.0", _key, Package);

        var offer = (await Feed().FindAsync(false, false, Ct)).Offer!;

        Assert.Equal((new Version(0, 2, 0), PackageAddress), (offer.List.Version, offer.Package.AbsoluteUri));
        Assert.Equal(Package.Length, offer.List.Size);
    }

    [Fact]
    public async Task A_release_for_linux_only_is_passed_over()
    {
        _github.Releases(
            FakeGitHub.Release("0.3.0", names: ["releases.linux.json", "releases.linux.json.sig", "CurioApp-0.3.0-linux-full.nupkg"]),
            FakeGitHub.Release("0.2.0"));
        _github.Publish("0.2.0", _key, Package);

        Assert.Equal(new Version(0, 2, 0), (await Feed().FindAsync(false, false, Ct)).Offer!.List.Version);
    }

    [Fact]
    public async Task A_test_version_is_found_only_when_asked_for()
    {
        _github.Releases(FakeGitHub.Release("0.3.0", prerelease: true), FakeGitHub.Release("0.2.0"));
        _github.Publish("0.3.0", _key, Package);
        _github.Publish("0.2.0", _key, Package);

        var released = (await Feed().FindAsync(false, false, Ct)).Offer!;
        var test = (await Feed().FindAsync(true, false, Ct)).Offer!;

        Assert.Equal((new Version(0, 2, 0), false), (released.List.Version, released.Test));
        Assert.Equal((new Version(0, 3, 0), true), (test.List.Version, test.Test));
    }

    [Fact]
    public async Task Without_a_choice_a_test_version_gets_test_versions()
    {
        _github.Releases(FakeGitHub.Release("0.3.0", prerelease: true), FakeGitHub.Release("0.1.0", prerelease: true));
        _github.Publish("0.3.0", _key, Package);

        var answer = await Feed().FindAsync(null, false, Ct);

        Assert.True(answer.InstalledIsTest);
        Assert.Equal((new Version(0, 3, 0), true), (answer.Offer!.List.Version, answer.Offer.Test));
        // One request to the list.
        Assert.Single(_github.Requests, r => r.Address == FakeGitHub.Api);
        // A choice is followed all the same.
        var off = await Feed().FindAsync(false, false, Ct);
        Assert.True(off.InstalledIsTest);
        Assert.Null(off.Offer);
    }

    [Fact]
    public async Task Without_a_choice_a_released_version_gets_released_ones()
    {
        _github.Releases(FakeGitHub.Release("0.3.0", prerelease: true), FakeGitHub.Release("0.2.0"), FakeGitHub.Release("0.1.0"));
        _github.Publish("0.3.0", _key, Package);
        _github.Publish("0.2.0", _key, Package);

        var answer = await Feed().FindAsync(null, false, Ct);

        Assert.False(answer.InstalledIsTest);
        Assert.Equal(new Version(0, 2, 0), answer.Offer!.List.Version);
    }

    [Fact]
    public async Task An_installed_version_that_is_not_in_the_answer_is_no_test_version()
    {
        // Its own release is a draft, the other test versions are not it.
        _github.Releases(
            FakeGitHub.Release("0.3.0", prerelease: true),
            FakeGitHub.Release("0.1.0", draft: true, prerelease: true),
            FakeGitHub.Release("0.0.9", prerelease: true));

        var answer = await Feed().FindAsync(null, false, Ct);

        Assert.Null(answer.InstalledIsTest);
        Assert.Null(answer.Offer);
    }

    [Theory]
    [InlineData("releases.linux.json", true)]
    [InlineData("releases.linux.json", false)]
    public async Task The_mark_is_read_also_when_the_installed_release_lacks_files_or_nothing_is_newer(string only, bool newer)
    {
        var own = FakeGitHub.Release("0.1.0", prerelease: true, names: [only]);
        _github.Releases(newer ? [FakeGitHub.Release("0.2.0"), own] : [own]);
        _github.Publish("0.2.0", _key, Package);

        var answer = await Feed().FindAsync(null, false, Ct);

        Assert.True(answer.InstalledIsTest);
        Assert.Equal(newer ? new Version(0, 2, 0) : null, answer.Offer?.List.Version);
    }

    // Running 0.9.0. Out: 0.9.1 as a test version, and with "all" also 1.0.0 finished and 1.1.0 as a test version.
    [Theory]
    [InlineData(true, true, true, "1.1.0")]
    [InlineData(false, true, true, "1.0.0")]
    [InlineData(null, true, true, "1.0.0")]
    [InlineData(true, true, false, "0.9.1")]
    [InlineData(false, true, false, null)]
    [InlineData(null, true, false, "0.9.1")]
    [InlineData(true, false, true, "1.1.0")]
    [InlineData(false, false, true, "1.0.0")]
    [InlineData(null, false, true, "1.0.0")]
    [InlineData(true, false, false, "0.9.1")]
    [InlineData(false, false, false, null)]
    [InlineData(null, false, false, null)]
    public async Task What_is_offered(bool? tests, bool runsTest, bool all, string? offered)
    {
        Releases(all
            ? [("0.9.0", runsTest), ("0.9.1", true), ("1.0.0", false), ("1.1.0", true)]
            : [("0.9.0", runsTest), ("0.9.1", true)]);

        var answer = await Feed("0.9.0").FindAsync(tests, false, Ct);

        Assert.Equal(runsTest, answer.InstalledIsTest);
        Assert.Equal(offered is null ? null : Version.Parse(offered), answer.Offer?.List.Version);
    }

    [Fact]
    public async Task A_finished_version_older_than_the_running_test_version_does_not_end_it()
    {
        Releases([("1.1.0", true), ("1.0.1", false), ("1.1.1", true)]);

        var offer = (await Feed("1.1.0").FindAsync(null, false, Ct)).Offer!;

        Assert.Equal(new Version(1, 1, 1), offer.List.Version);
    }

    [Fact]
    public async Task A_finished_version_without_its_files_does_not_count()
    {
        _github.Releases(
            FakeGitHub.Release("1.0.0", names: ["releases.win.json"]),
            FakeGitHub.Release("0.9.1", prerelease: true),
            FakeGitHub.Release("0.9.0", prerelease: true));
        _github.Publish("0.9.1", _key, Package);

        var offer = (await Feed("0.9.0").FindAsync(null, false, Ct)).Offer!;

        Assert.Equal(new Version(0, 9, 1), offer.List.Version);
    }

    [Theory]
    [InlineData(true, true, "1.0.0")]
    [InlineData(false, true, "1.0.0")]
    [InlineData(true, false, "0.9.1")]
    [InlineData(false, false, null)]
    public async Task What_was_known_counts_when_the_running_version_is_not_listed(bool knownTest, bool finishedOut, string? offered)
    {
        Releases(finishedOut ? [("0.9.1", true), ("1.0.0", false)] : [("0.9.1", true)]);

        var answer = await Feed("0.9.0").FindAsync(null, knownTest, Ct);

        Assert.Null(answer.InstalledIsTest);
        Assert.Equal(offered is null ? null : Version.Parse(offered), answer.Offer?.List.Version);
    }

    [Fact]
    public async Task What_was_known_does_not_count_when_the_answer_says_otherwise()
    {
        Releases([("0.9.0", false), ("0.9.1", true)]);

        var answer = await Feed("0.9.0").FindAsync(null, true, Ct);

        Assert.False(answer.InstalledIsTest);
        Assert.Null(answer.Offer);
    }

    [Theory]
    [InlineData("0.2.0")]
    [InlineData("0.2.1")]
    [InlineData("1.0.0")]
    public async Task The_same_or_an_older_version_is_never_offered(string current)
    {
        Publish("0.2.0", "0.1.0");

        Assert.Null((await Feed(current).FindAsync(true, false, Ct)).Offer);
    }

    [Fact]
    public async Task No_list_is_fetched_when_there_is_nothing_newer()
    {
        Publish("0.1.0");

        Assert.Null((await Feed().FindAsync(false, false, Ct)).Offer);
        Assert.Equal(FakeGitHub.Api, Assert.Single(_github.Requests).Address);
    }

    [Fact]
    public async Task A_list_for_another_version_than_the_tag_is_refused()
    {
        _github.Releases(FakeGitHub.Release("0.3.0"));
        // A list that is ours, moved to a newer tag.
        _github.Publish("0.3.0", _key, Package, listed: "0.2.0");

        Assert.Equal(UpdateProblem.Unreadable, await Problem(Feed().FindAsync(false, false, Ct)));
    }

    [Fact]
    public async Task A_wrong_signature_is_told_and_nothing_older_is_taken()
    {
        using var other = new TestKey();
        Publish("0.3.0", "0.2.0");
        _github.Publish("0.3.0", other, Package);

        Assert.Equal(UpdateProblem.NotSigned, await Problem(Feed().FindAsync(false, false, Ct)));
        Assert.DoesNotContain(_github.Requests, r => r.Address.Contains("v0.2.0"));
    }

    public static TheoryData<string> OddReleases => new(
        "null",
        "3",
        "[]",
        "{}",
        """{"tag_name":null,"draft":false,"prerelease":false,"assets":[]}""",
        """{"tag_name":"\ud800","draft":false,"prerelease":false,"assets":[]}""",
        """{"\ud800":1}""",
        """{"tag_name":"v0.9.0","draft":null,"prerelease":false,"assets":[]}""",
        """{"tag_name":"v0.9.0","draft":false,"prerelease":"no","assets":[]}""",
        """{"tag_name":"v0.9.0","draft":false,"prerelease":false,"assets":null}""",
        """{"tag_name":"v0.9.0","draft":false,"prerelease":false,"assets":[null,7,{},{"name":null},{"name":"releases.win.json","browser_download_url":null}]}""",
        Downloads("http://github.com/x"),
        Downloads("file:///etc/passwd"),
        Downloads("/x"),
        Downloads("https://"),
        // Said twice: the last one counts, and it must do no harm.
        """{"tag_name":"v0.9.0","tag_name":5,"draft":false,"draft":false,"prerelease":false,"assets":[],"assets":[]}""");

    private static string Downloads(string address)
    {
        var release = FakeGitHub.Release("0.9.0");
        foreach (var asset in release["assets"]!.AsArray()) asset!["browser_download_url"] = address;
        return release.ToJsonString();
    }

    [Theory]
    [MemberData(nameof(OddReleases))]
    public async Task One_odd_release_is_passed_over(string odd)
    {
        _github.Publish("0.2.0", _key, Package);
        _github.Answer(FakeGitHub.Api, $"[{odd},{FakeGitHub.Release("0.2.0").ToJsonString()}]");

        Assert.Equal(new Version(0, 2, 0), (await Feed().FindAsync(false, false, Ct)).Offer!.List.Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[{]")]
    [InlineData("""{"message":"Not Found"}""")]
    public async Task An_answer_that_is_no_list_of_releases_is_unreadable(string answer)
    {
        _github.Answer(FakeGitHub.Api, answer);

        Assert.Equal(UpdateProblem.Unreadable, await Problem(Feed().FindAsync(false, false, Ct)));
    }

    [Fact]
    public async Task A_web_page_instead_of_the_answer_is_a_problem_and_not_a_crash()
    {
        _github.Answer(FakeGitHub.Api, () => new HttpResponseMessage
        {
            Content = new StringContent("<html>Sign in to the hotel network</html>", Encoding.UTF8, "text/html"),
        });

        Assert.Equal(UpdateProblem.Unreadable, await Problem(Feed().FindAsync(false, false, Ct)));
    }

    private static HttpResponseMessage Redirect(string to, HttpStatusCode status = HttpStatusCode.Found)
    {
        var response = new HttpResponseMessage(status);
        response.Headers.TryAddWithoutValidation("Location", to);
        return response;
    }

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.SeeOther)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task Five_redirects_over_https_are_followed(HttpStatusCode status)
    {
        var offer = await Offer();
        _github.Answer(PackageAddress, () => Redirect("https://objects.example.invalid/1", status));
        _github.Answer("https://objects.example.invalid/1", () => Redirect("/2", status));
        for (var i = 2; i < 5; i++)
        {
            var next = $"/{i + 1}";
            _github.Answer($"https://objects.example.invalid/{i}", () => Redirect(next, status));
        }

        _github.Answer("https://objects.example.invalid/5", Package);

        await Feed().DownloadAsync(offer, Target, null, Ct);

        Assert.Equal(Package, File.ReadAllBytes(Target));
    }

    [Theory]
    [InlineData("http://objects.example.invalid/x")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://objects.example.invalid/x")]
    [InlineData("https://")]
    [InlineData("six redirects")]
    public async Task A_redirect_away_from_https_is_refused(string to)
    {
        var offer = await Offer();
        _github.Requests.Clear();
        if (to == "six redirects")
        {
            to = PackageAddress;
        }

        _github.Answer(PackageAddress, () => Redirect(to));

        Assert.Equal(UpdateProblem.Server, await Problem(Feed().DownloadAsync(offer, Target, null, Ct)));
        Assert.Equal(to == PackageAddress ? 6 : 1, _github.Requests.Count);
        Assert.False(File.Exists(Target));
    }

    [Fact]
    public async Task A_package_that_is_not_at_an_https_address_is_not_asked_for()
    {
        var offer = await Offer() with { Package = new Uri("http://github.com/x") };
        _github.Requests.Clear();

        Assert.Equal(UpdateProblem.Server, await Problem(Feed().DownloadAsync(offer, Target, null, Ct)));
        Assert.Empty(_github.Requests);
    }

    [Theory]
    [InlineData("answer", 2 * 1024 * 1024)]
    [InlineData("releases.win.json", 64 * 1024)]
    [InlineData("releases.win.json.sig", 1024)]
    public async Task Answers_over_the_limit_are_cut_off(string which, int limit)
    {
        Publish("0.2.0");
        // No length is said, and there is no end.
        var body = new SlowBody([], SlowBody.Then.Endless);
        _github.Answer(which == "answer" ? FakeGitHub.Api : FakeGitHub.Download("0.2.0", which), () => SlowBody.Response(body));

        Assert.Equal(UpdateProblem.Unreadable, await Problem(Feed().FindAsync(false, false, Ct)));
        Assert.InRange(body.Given, limit + 1, limit + 128 * 1024);
    }

    [Fact]
    public async Task An_answer_of_exactly_the_limit_is_read()
    {
        _github.Answer(FakeGitHub.Api, "[]".PadRight(2 * 1024 * 1024));

        Assert.Null((await Feed().FindAsync(false, false, Ct)).Offer);
    }

    [Fact]
    public async Task A_good_package_is_written_and_progress_is_told()
    {
        var offer = await Offer();
        File.WriteAllBytes(Target, new byte[Package.Length * 2]);
        var percents = new List<int>();

        await Feed().DownloadAsync(offer, Target, new Told(percents), Ct);

        Assert.Equal(Package, File.ReadAllBytes(Target));
        Assert.Equal(100, percents[^1]);
        Assert.Equal(percents.Distinct().Order(), percents);
    }

    // Progress<T> would tell later, on another thread.
    private sealed class Told(List<int> into) : IProgress<int>
    {
        public void Report(int value) => into.Add(value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public async Task A_package_one_byte_too_long_or_too_short_is_deleted(int more)
    {
        var offer = await Offer();
        _github.Answer(PackageAddress, more > 0 ? [.. Package, 0] : Package[..^1]);

        Assert.Equal(UpdateProblem.Damaged, await Problem(Feed().DownloadAsync(offer, Target, null, Ct)));
        Assert.False(File.Exists(Target));
    }

    [Fact]
    public async Task A_package_that_does_not_end_is_cut_off()
    {
        var offer = await Offer();
        var body = new SlowBody(Package, SlowBody.Then.Endless);
        _github.Answer(PackageAddress, () => SlowBody.Response(body));

        Assert.Equal(UpdateProblem.Damaged, await Problem(Feed().DownloadAsync(offer, Target, null, Ct)));
        Assert.InRange(body.Given, Package.Length + 1, Package.Length + 128 * 1024);
        Assert.False(File.Exists(Target));
    }

    [Fact]
    public async Task A_changed_package_is_deleted()
    {
        var offer = await Offer();
        byte[] changed = [.. Package];
        changed[^1] ^= 1;
        _github.Answer(PackageAddress, changed);

        Assert.Equal(UpdateProblem.Damaged, await Problem(Feed().DownloadAsync(offer, Target, null, Ct)));
        Assert.False(File.Exists(Target));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "x-ratelimit-remaining: 0", UpdateProblem.Limit)]
    [InlineData(HttpStatusCode.Forbidden, "retry-after: 60", UpdateProblem.Limit)]
    [InlineData(HttpStatusCode.TooManyRequests, "x-ratelimit-remaining: 0", UpdateProblem.Limit)]
    [InlineData(HttpStatusCode.TooManyRequests, "retry-after: 60", UpdateProblem.Limit)]
    [InlineData(HttpStatusCode.Forbidden, "x-ratelimit-remaining: 12", UpdateProblem.Server)]
    [InlineData(HttpStatusCode.Forbidden, null, UpdateProblem.Server)]
    [InlineData(HttpStatusCode.InternalServerError, "retry-after: 60", UpdateProblem.Server)]
    [InlineData(HttpStatusCode.NotFound, null, UpdateProblem.Server)]
    [InlineData(HttpStatusCode.NoContent, null, UpdateProblem.Server)]
    [InlineData(HttpStatusCode.Found, null, UpdateProblem.Server)]
    public async Task Each_failure_has_its_reason(HttpStatusCode status, string? header, UpdateProblem problem)
    {
        _github.Answer(FakeGitHub.Api, () =>
        {
            var response = new HttpResponseMessage(status);
            if (header?.Split(": ") is [var name, var value]) response.Headers.TryAddWithoutValidation(name, value);
            return response;
        });

        Assert.Equal(problem, await Problem(Feed().FindAsync(false, false, Ct)));
    }

    [Fact]
    public async Task No_network_is_offline()
    {
        _github.Answer(FakeGitHub.Api, () => throw new HttpRequestException("no such host"));

        Assert.Equal(UpdateProblem.Offline, await Problem(Feed().FindAsync(false, false, Ct)));
    }

    [Fact]
    public async Task A_connection_that_breaks_is_offline_and_leaves_no_package()
    {
        var offer = await Offer();
        _github.Answer(PackageAddress, () => SlowBody.Response(new Broken()));

        Assert.Equal(UpdateProblem.Offline, await Problem(Feed().DownloadAsync(offer, Target, null, Ct)));
        Assert.False(File.Exists(Target));
    }

    private sealed class Broken : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new IOException("reset");
    }

    [Fact]
    public async Task A_full_disk_has_its_reason()
    {
        var offer = await Offer();

        Assert.Equal(UpdateProblem.DiskFull, await Problem(Feed().DownloadAsync(offer, Target, new DiskFillsUp(), Ct)));
        Assert.False(File.Exists(Target));
    }

    private sealed class DiskFillsUp : IProgress<int>
    {
        // ENOSPC, told while the package is being written.
        public void Report(int value) => throw new IOException("No space left on device", 28);
    }

    [Fact]
    public async Task A_link_where_the_file_goes_is_not_written_through()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a link needs rights there");
        var offer = await Offer();
        var other = Path.Combine(_dir, "somebody.txt");
        File.WriteAllText(other, "theirs");
        File.CreateSymbolicLink(Target, other);

        await Feed().DownloadAsync(offer, Target, null, Ct);

        Assert.Equal("theirs", File.ReadAllText(other));
    }

    [Fact]
    public async Task A_file_that_cannot_be_written_is_a_disk_problem()
    {
        var offer = await Offer();

        Assert.Equal(UpdateProblem.Disk,
            await Problem(Feed().DownloadAsync(offer, Path.Combine(_dir, "none", "x"), null, Ct)));
        Assert.Equal(UpdateProblem.Disk, await Problem(Feed().DownloadAsync(offer, _dir, null, Ct)));
    }

    [Fact]
    public async Task A_download_that_stands_still_ends()
    {
        var offer = await Offer();
        var body = new SlowBody(Package[..1000], SlowBody.Then.Still);
        _github.Answer(PackageAddress, () => SlowBody.Response(body));

        var download = Feed().DownloadAsync(offer, Target, null, Ct);
        await body.StandsStill.WaitAsync(Ct);
        _time.Advance(TimeSpan.FromSeconds(59));
        Assert.False(download.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(UpdateProblem.Offline, await Problem(download));
        Assert.False(File.Exists(Target));
    }

    [Fact]
    public async Task A_slow_download_that_goes_on_is_not_ended()
    {
        var offer = await Offer();
        var body = new Trickle(Package, () => _time.Advance(TimeSpan.FromSeconds(59)));
        _github.Answer(PackageAddress, () => SlowBody.Response(body));

        await Feed().DownloadAsync(offer, Target, null, Ct);

        Assert.Equal(Package, File.ReadAllBytes(Target));
    }

    // Each piece takes almost as long as is allowed.
    private sealed class Trickle(byte[] data, Action wait) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            wait();
            cancellationToken.ThrowIfCancellationRequested();
            return base.ReadAsync(buffer[..Math.Min(buffer.Length, 50_000)], cancellationToken);
        }
    }

    [Fact]
    public async Task A_small_answer_that_takes_too_long_ends()
    {
        var body = new SlowBody("["u8.ToArray(), SlowBody.Then.Still);
        _github.Answer(FakeGitHub.Api, () => SlowBody.Response(body));

        var find = Feed().FindAsync(false, false, Ct);
        await body.StandsStill.WaitAsync(Ct);
        _time.Advance(TimeSpan.FromSeconds(29));
        Assert.False(find.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(UpdateProblem.Offline, await Problem(find));
    }

    [Fact]
    public async Task A_cancel_of_the_user_stays_a_cancel()
    {
        var offer = await Offer();
        var body = new SlowBody(Package[..1000], SlowBody.Then.Still);
        _github.Answer(PackageAddress, () => SlowBody.Response(body));
        using var cancel = new CancellationTokenSource();

        var download = Feed().DownloadAsync(offer, Target, null, cancel.Token);
        await body.StandsStill.WaitAsync(Ct);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        Assert.False(File.Exists(Target));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Feed().FindAsync(false, false, cancel.Token));
    }

    [Theory]
    [InlineData("answer")]
    [InlineData("package")]
    public async Task A_body_that_cannot_be_opened_is_offline(string which)
    {
        var offer = await Offer();
        var address = which == "answer" ? FakeGitHub.Api : PackageAddress;
        Task Ask() => which == "answer" ? Feed().FindAsync(false, false, Ct) : Feed().DownloadAsync(offer, Target, null, Ct);

        foreach (var failure in new Exception[] { new IOException("reset"), new HttpRequestException("reset") })
        {
            _github.Answer(address, () => new HttpResponseMessage { Content = new NoBody(failure) });
            Assert.Equal(UpdateProblem.Offline, await Problem(Ask()));
        }

        Assert.False(File.Exists(Target));
    }

    [Theory]
    [InlineData("answer", 30)]
    [InlineData("package", 60)]
    public async Task A_body_that_takes_too_long_to_open_ends_and_a_cancel_stays_a_cancel(string which, int limit)
    {
        var offer = await Offer();
        var address = which == "answer" ? FakeGitHub.Api : PackageAddress;
        Task Ask(CancellationToken ct) =>
            which == "answer" ? Feed().FindAsync(false, false, ct) : Feed().DownloadAsync(offer, Target, null, ct);

        var late = new NoBody(null);
        _github.Answer(address, () => new HttpResponseMessage { Content = late });
        var asked = Ask(Ct);
        await late.Waits.WaitAsync(Ct);
        _time.Advance(TimeSpan.FromSeconds(limit));
        Assert.Equal(UpdateProblem.Offline, await Problem(asked));

        var still = new NoBody(null);
        _github.Answer(address, () => new HttpResponseMessage { Content = still });
        using var cancel = new CancellationTokenSource();
        asked = Ask(cancel.Token);
        await still.Waits.WaitAsync(Ct);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        Assert.False(File.Exists(Target));
    }

    // An answer whose body fails, or never comes, when it is opened.
    private sealed class NoBody(Exception? failure) : HttpContent
    {
        private readonly TaskCompletionSource _waits = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Waits => _waits.Task;

        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
        {
            if (failure is not null) throw failure;
            _waits.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return Stream.Null;
        }

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            throw new NotSupportedException();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task The_request_says_Curio_and_its_version_only()
    {
        var offer = await Offer();
        await Feed().DownloadAsync(offer, Target, null, Ct);

        Assert.Equal(4, _github.Requests.Count);
        foreach (var (address, headers) in _github.Requests)
        {
            Assert.Equal("Curio/0.1.0", headers["User-Agent"]);
            // No cookie, no authorization, nothing else.
            Assert.Equal(address == FakeGitHub.Api ? ["Accept", "User-Agent"] : ["User-Agent"], headers.Keys.Order());
        }

        Assert.Equal("application/vnd.github+json", _github.Requests[0].Headers["Accept"]);
    }

    // The https check of each redirect counts on a handler that follows none by itself; GitHub is told nothing of the user.
    [Fact]
    public void The_handler_of_the_app_follows_no_redirect_and_tells_nothing()
    {
        using var handler = ReleaseFeed.NewHandler();

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.False(handler.PreAuthenticate);
        Assert.Null(handler.Credentials);
        Assert.Null(handler.DefaultProxyCredentials);
        // The proxy of Windows, as other programs use it.
        Assert.True(handler.UseProxy);
        Assert.Null(handler.Proxy);
        Assert.Null(handler.SslOptions.RemoteCertificateValidationCallback);
    }

    [Fact]
    public void The_page_of_a_version_is_on_GitHub() =>
        Assert.Equal("https://github.com/RAZUMNO/Curio/releases/tag/v1.2.3",
            ReleaseFeed.Page(new Version(1, 2, 3)).AbsoluteUri);
}
