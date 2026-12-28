using System.Net;
using System.Security.Cryptography;
using System.Text;
using Curio.App.Services;
using Curio.Core.Files;
using Curio.Online.Tests;
using Curio.Online.Updates;
using Velopack.Locators;

namespace Curio.App.Tests;

/// <summary>An installed Curio 0.1.0 in a temp folder. Nothing here starts a process or reaches the network.</summary>
public sealed partial class VelopackUpdaterTests : IDisposable
{
    private static readonly byte[] Package = [.. Enumerable.Range(0, 200_000).Select(i => (byte)i)];
    private static readonly Version New = new(0, 2, 0);

    private readonly TestKey _key = new();
    private readonly FakeGitHub _github = new();
    private readonly string _root = Directory.CreateTempSubdirectory("curio-install-").FullName;
    private readonly FakeProcess _process = new();
    private readonly List<VelopackUpdater> _updaters = [];

    public VelopackUpdaterTests()
    {
        Directory.CreateDirectory(Packages);
        File.WriteAllText(UpdateExe, "not a program");
        _github.Releases(FakeGitHub.Release("0.2.0"));
        _github.Publish("0.2.0", _key, Package);
    }

    public void Dispose()
    {
        // Else Windows would not delete a package that an install still holds.
        foreach (var updater in _updaters) updater.Dispose();
        _key.Dispose();
        _github.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Packages => Path.Combine(_root, "packages");
    private string UpdateExe => Path.Combine(_root, "Update.exe");
    private string Nupkg(string version) => Path.Combine(Packages, FakeGitHub.PackageName(version));
    private string List => Path.Combine(Packages, "signed-list.json");
    private string Signature => List + ".sig";
    private static string PackageAddress => FakeGitHub.Download("0.2.0", FakeGitHub.PackageName("0.2.0"));
    private int PackagesAsked => _github.Requests.Count(r => r.Address == PackageAddress);

    // No real waiting for the folder's lock.
    private static Task NoWait(TimeSpan span, CancellationToken ct) => Task.CompletedTask;

    private VelopackUpdater Updater(TestKey? key = null, string current = "0.1.0", IFreeSpace? disk = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        string[] keys = [(key ?? _key).Public];
        return Kept(new VelopackUpdater(
            new ReleaseFeed(_github, Version.Parse(current), keys), keys, new Installed(_root, current, _process),
            disk: disk, delay: delay ?? NoWait));
    }

    private VelopackUpdater Kept(VelopackUpdater updater)
    {
        _updaters.Add(updater);
        return updater;
    }

    private static async Task<ReadyUpdate> Download(VelopackUpdater updater, IProgress<int>? progress = null) =>
        await updater.DownloadAsync((await updater.FindAsync(false, false, Ct)).Offer!, progress, Ct);

    private static async Task<UpdateProblem> Problem(Task task) => (await Assert.ThrowsAsync<UpdateException>(() => task)).Problem;

    private string[] Files() => [.. Directory.EnumerateFiles(Packages).Select(f => Path.GetFileName(f)!)
        .Where(f => f is not (".velopack_lock" or "curio.lock")).Order(StringComparer.Ordinal)];

    // A test version lies ready, and the finished version that is offered next is the older of the two.
    [Fact]
    public async Task An_older_offer_takes_the_place_of_a_newer_ready_version()
    {
        _github.Releases(FakeGitHub.Release("0.3.0", prerelease: true), FakeGitHub.Release("0.2.0"));
        _github.Publish("0.3.0", _key, Package);
        var updater = Updater();
        await updater.DownloadAsync((await updater.FindAsync(true, false, Ct)).Offer!, null, Ct);

        var ready = await Download(updater);

        Assert.Equal(New, ready.Version);
        Assert.Equal(ready, await Updater().ReadyAsync(Ct));
        Assert.Equal([FakeGitHub.PackageName("0.2.0"), "signed-list.json", "signed-list.json.sig"], Files());
    }

    [Fact]
    public async Task A_download_becomes_ready_and_survives_a_new_start()
    {
        var percents = new List<int>();

        var ready = await Download(Updater(), new Told(percents));

        Assert.Equal(new ReadyUpdate(New, Convert.ToHexString(SHA256.HashData(Package))), ready);
        Assert.Equal(100, percents[^1]);
        Assert.Equal(Package, File.ReadAllBytes(Nupkg("0.2.0")));
        Assert.Equal([FakeGitHub.PackageName("0.2.0"), "signed-list.json", "signed-list.json.sig"], Files());
        Assert.Equal(ready, await Updater().ReadyAsync(Ct));
        Assert.Empty(_process.Started);
    }

    [Fact]
    public async Task A_package_without_its_signed_list_is_not_ready_and_goes()
    {
        File.WriteAllBytes(Nupkg("0.2.0"), Package);

        Assert.Null(await Updater().ReadyAsync(Ct));
        Assert.Empty(Files());
    }

    [Theory]
    [InlineData("signed-list.json")]
    [InlineData("signed-list.json.sig")]
    public async Task Without_one_of_the_two_files_nothing_is_ready(string gone)
    {
        await Download(Updater());
        File.Delete(Path.Combine(Packages, gone));

        Assert.Null(await Updater().ReadyAsync(Ct));
        Assert.Empty(Files());
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("longer")]
    [InlineData("shorter")]
    [InlineData("gone")]
    public async Task A_changed_package_is_not_ready_and_goes(string how)
    {
        await Download(Updater());
        Change(Nupkg("0.2.0"), how);

        Assert.Null(await Updater().ReadyAsync(Ct));
        Assert.Empty(Files());
    }

    private static void Change(string file, string how)
    {
        byte[] changed = [.. Package];
        changed[^1] ^= 1;
        if (how == "gone") File.Delete(file);
        else File.WriteAllBytes(file, how == "longer" ? [.. Package, 0] : how == "shorter" ? Package[..^1] : changed);
    }

    [Theory]
    [InlineData("signed-list.json", 64 * 1024)]
    [InlineData("signed-list.json.sig", 1024)]
    public async Task A_file_beside_the_package_that_is_too_long_does_not_count(string name, int limit)
    {
        await Download(Updater());
        // Spaces after a signature or a list change nothing in what it says, only in its length.
        var path = Path.Combine(Packages, name);
        File.WriteAllBytes(path, [.. File.ReadAllBytes(path), .. Enumerable.Repeat((byte)' ', limit)]);

        Assert.Null(await Updater().ReadyAsync(Ct));
        Assert.Empty(Files());
    }

    [Fact]
    public async Task A_wrong_package_already_there_is_replaced_before_Velopack_sees_it()
    {
        // What a process that was killed, or somebody else, may have left.
        File.WriteAllText(Nupkg("0.2.0"), "half a package");
        File.WriteAllText(Nupkg("0.2.0") + ".partial", "half a package");

        var ready = await Download(Updater());

        Assert.Equal(Package, File.ReadAllBytes(Nupkg("0.2.0")));
        Assert.Equal([FakeGitHub.PackageName("0.2.0"), "signed-list.json", "signed-list.json.sig"], Files());
        Assert.Equal(ready, await Updater().ReadyAsync(Ct));
    }

    [Fact]
    public async Task A_good_package_already_there_is_not_fetched_again()
    {
        File.WriteAllBytes(Nupkg("0.2.0"), Package);

        await Download(Updater());

        Assert.Equal(0, PackagesAsked);
        Assert.NotNull(await Updater().ReadyAsync(Ct));
    }

    [Fact]
    public async Task A_list_signed_with_a_key_that_is_gone_is_not_ready()
    {
        await Download(Updater());
        using var other = new TestKey();

        Assert.Null(await Updater(other).ReadyAsync(Ct));
        Assert.Empty(Files());
    }

    [Fact]
    public async Task The_package_of_our_own_version_stays()
    {
        await Download(Updater());
        File.WriteAllText(Nupkg("0.2.0"), "the one that runs now");
        File.WriteAllText(Nupkg("0.1.0"), "older");

        // After the update: 0.2.0 runs, and its list is of no use any more.
        Assert.Null(await Updater(current: "0.2.0").ReadyAsync(Ct));

        Assert.Equal([FakeGitHub.PackageName("0.1.0"), FakeGitHub.PackageName("0.2.0")], Files());
    }

    [Fact]
    public async Task A_newer_package_that_the_list_does_not_name_goes()
    {
        var ready = await Download(Updater());
        File.WriteAllBytes(Nupkg("0.3.0"), Package);

        Assert.Equal(ready, await Updater().ReadyAsync(Ct));
        Assert.False(File.Exists(Nupkg("0.3.0")));
    }

    [Fact]
    public async Task A_package_that_another_program_holds_is_told_and_kept()
    {
        await Download(Updater());

        using (new FileStream(Nupkg("0.2.0"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(UpdateProblem.Disk, await Problem(Updater().ReadyAsync(Ct)));
        }

        Assert.NotNull(await Updater().ReadyAsync(Ct));
    }

    [Fact]
    public async Task Discarding_deletes_nothing_else_in_the_folder()
    {
        await Download(Updater());
        string[] others = ["Setup.log", FakeGitHub.PackageName("0.1.0"), "somebody.nupkg", "CurioApp-9-full.nupkg", "notes.txt"];
        foreach (var name in others) File.WriteAllText(Path.Combine(Packages, name), name);

        await Updater().DiscardAsync();

        Assert.Equal(others.Order(StringComparer.Ordinal), Files());
        Assert.True(File.Exists(UpdateExe));
    }

    [Fact]
    public async Task Installing_checks_the_package_once_more()
    {
        var updater = Updater();
        var ready = await Download(updater);
        Assert.Equal(ready, await updater.ReadyAsync(Ct));
        Change(Nupkg("0.2.0"), "changed");

        Assert.Equal(UpdateProblem.Damaged, await Problem(updater.InstallAsync(ready, restart: true, Ct)));
        Assert.Empty(_process.Started);
    }

    [Fact]
    public async Task Installing_with_the_packages_folder_gone_is_damaged()
    {
        var updater = Updater();
        var ready = await Download(updater);
        Directory.Delete(Packages, recursive: true);

        Assert.Equal(UpdateProblem.Damaged, await Problem(updater.InstallAsync(ready, restart: true, Ct)));
        Assert.Empty(_process.Started);
    }

    [Fact]
    public async Task Installing_something_else_than_what_is_ready_is_refused()
    {
        var updater = Updater();
        var ready = await Download(updater);

        Assert.Equal(UpdateProblem.Damaged,
            await Problem(updater.InstallAsync(ready with { Version = new Version(0, 3, 0) }, restart: true, Ct)));
        Assert.Equal(UpdateProblem.Damaged,
            await Problem(updater.InstallAsync(ready with { Sha256 = new string('0', 64) }, restart: true, Ct)));
        Assert.Empty(_process.Started);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Installing_starts_the_update_program_as_asked(bool restart)
    {
        var updater = Updater();

        await updater.InstallAsync(await Download(updater), restart, Ct);

        var (program, arguments) = Assert.Single(_process.Started);
        Assert.Equal(UpdateExe, program);
        string[] expected =
        [
            "apply", "--package", Nupkg("0.2.0"), "--waitPid", "1234", .. restart ? Array.Empty<string>() : ["--norestart"],
            "--rootDir", _root, "--packageDir", Packages,
        ];
        Assert.Equal(expected, arguments);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("blocked")]
    [InlineData("anything")]
    public async Task A_missing_update_program_is_told(string how)
    {
        var updater = Updater();
        var ready = await Download(updater);
        if (how == "missing") File.Delete(UpdateExe);
        else if (how == "blocked") _process.Refuses = new System.ComponentModel.Win32Exception(5);
        // What Velopack itself throws when no process comes of it.
        else _process.Refuses = new Exception("Failed to launch process.");

        Assert.Equal(UpdateProblem.NotInstalled, await Problem(updater.InstallAsync(ready, restart: true, Ct)));
        Assert.Empty(_process.Started);
    }

    [Fact]
    public async Task A_full_disk_is_told_and_leaves_no_package()
    {
        Assert.Equal(UpdateProblem.DiskFull, await Problem(Download(Updater(), new DiskFillsUp())));

        Assert.Empty(Files());
        Assert.Null(await Updater().ReadyAsync(Ct));
    }

    // Twice the package, for the update program unpacks it beside the old version, and 200 MB more.
    private static long RoomNeeded => (2 * Package.Length) + (200L * 1024 * 1024);

    [Fact]
    public async Task Too_little_room_is_told_before_a_byte_is_fetched()
    {
        var updater = Updater(disk: new Room(RoomNeeded - 1));

        Assert.Equal(UpdateProblem.DiskFull, await Problem(Download(updater)));

        Assert.Equal(0, PackagesAsked);
        Assert.Empty(Files());
    }

    [Fact]
    public async Task With_just_enough_room_it_downloads()
    {
        var folders = new List<string>();

        await Download(Updater(disk: new Room(RoomNeeded, folders)));

        Assert.Equal([Packages], folders);
        Assert.Equal(1, PackagesAsked);
    }

    [Fact]
    public async Task The_signed_list_tells_that_there_may_be_something_to_install()
    {
        var updater = Updater();
        Assert.False(updater.HasSignedList);

        await Download(updater);

        Assert.True(Updater().HasSignedList);
        await updater.DiscardAsync();
        Assert.False(updater.HasSignedList);
    }

    private sealed class Room(long bytes, List<string>? asked = null) : IFreeSpace
    {
        public long AvailableBytes(string directory)
        {
            asked?.Add(directory);
            return bytes;
        }
    }

    [Theory]
    [InlineData("signed-list.json")]
    [InlineData("signed-list.json.sig")]
    public async Task Files_beside_it_that_cannot_be_written_are_told_and_leave_no_package(string name)
    {
        // A folder where the file is written first.
        Directory.CreateDirectory(Path.Combine(Packages, name + ".tmp"));

        Assert.Equal(UpdateProblem.Disk, await Problem(Download(Updater())));
        Assert.Empty(Files());
    }

    [Theory]
    [InlineData("damaged")]
    [InlineData("cancelled")]
    [InlineData("disk full")]
    [InlineData("list not written")]
    public async Task A_newer_download_that_does_not_end_well_leaves_the_ready_version(string how)
    {
        var updater = Updater();
        var ready = await Download(updater);
        _github.Releases(FakeGitHub.Release("0.3.0"), FakeGitHub.Release("0.2.0"));
        _github.Publish("0.3.0", _key, Package);
        var newer = (await updater.FindAsync(false, false, Ct)).Offer!;
        var address = FakeGitHub.Download("0.3.0", FakeGitHub.PackageName("0.3.0"));
        using var cancel = new CancellationTokenSource();
        if (how == "damaged") _github.Answer(address, Package[..^1]);
        if (how == "cancelled")
        {
            _github.Answer(address, () =>
            {
                cancel.Cancel();
                return new HttpResponseMessage { Content = new ByteArrayContent(Package) };
            });
        }

        if (how == "list not written") Directory.CreateDirectory(List + ".tmp");

        await Assert.ThrowsAnyAsync<Exception>(
            () => updater.DownloadAsync(newer, how == "disk full" ? new DiskFillsUp() : null, cancel.Token));

        Assert.Equal(ready, await Updater().ReadyAsync(Ct));
        Assert.Equal([FakeGitHub.PackageName("0.2.0"), "signed-list.json", "signed-list.json.sig"], Files());
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("discard")]
    [InlineData("download")]
    public async Task A_download_left_by_a_killed_process_goes(string next)
    {
        var updater = Updater();
        File.WriteAllText(Path.Combine(Packages, "download.tmp"), "half a package");

        if (next == "ready") await updater.ReadyAsync(Ct);
        else if (next == "discard") await updater.DiscardAsync();
        else await Download(updater);

        Assert.False(File.Exists(Path.Combine(Packages, "download.tmp")));
    }

    [Theory]
    [InlineData("signed-list.json.tmp")]
    [InlineData("signed-list.json.sig.tmp")]
    [InlineData("download.tmp")]
    public async Task A_link_that_lies_where_a_file_is_written_is_not_written_through(string name)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a link needs rights there");
        var other = Path.Combine(_root, "somebody.txt");
        File.WriteAllText(other, "theirs");
        // Planted when the package is asked for, after everything that clears the way.
        _github.Answer(PackageAddress, () =>
        {
            File.CreateSymbolicLink(Path.Combine(Packages, name), other);
            return new HttpResponseMessage { Content = new ByteArrayContent(Package) };
        });

        await Download(Updater());

        Assert.Equal("theirs", File.ReadAllText(other));
        Assert.NotNull(await Updater().ReadyAsync(Ct));
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("discard")]
    public async Task A_half_checked_package_of_a_killed_process_goes(string next)
    {
        var updater = Updater();
        await Download(updater);
        string Partial(string version) => Nupkg(version) + ".partial";
        string[] others = [Path.GetFileName(Partial("0.1.0")), "somebody.partial", "CurioApp-9-full.nupkg.partial"];
        foreach (var name in others) File.WriteAllText(Path.Combine(Packages, name), name);
        File.WriteAllText(Partial("0.2.0"), "half a package");
        File.WriteAllText(Partial("0.3.0"), "half a package");

        if (next == "ready") Assert.NotNull(await updater.ReadyAsync(Ct));
        else await updater.DiscardAsync();

        Assert.False(File.Exists(Partial("0.2.0")));
        Assert.False(File.Exists(Partial("0.3.0")));
        Assert.All(others, name => Assert.True(File.Exists(Path.Combine(Packages, name)), name));
    }

    [Fact]
    public async Task Disposing_closes_the_held_package()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the handle is tried with .NET's own lock");
        var updater = Updater();
        await updater.InstallAsync(await Download(updater), restart: true, Ct);

        updater.Dispose();

        Assert.False(Held(Nupkg("0.2.0")));
    }

    [Fact]
    public async Task Discarding_that_deletes_nothing_is_told()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Linux folder rights");
        await Download(Updater());

        using (new Frozen(Packages))
        {
            Assert.Equal(UpdateProblem.Disk, await Problem(Updater().DiscardAsync()));
        }

        await Updater().DiscardAsync();
        Assert.Empty(Files());
    }

    [Fact]
    public async Task Discarding_with_nothing_downloaded_says_nothing()
    {
        await Updater().DiscardAsync();

        Assert.Empty(Files());
    }

    [Theory]
    [InlineData("CurioApp", "elsewhere")]
    [InlineData("Other", "packages")]
    public async Task A_folder_that_Velopack_fell_back_to_is_left_alone(string id, string packages)
    {
        var folder = Path.Combine(_root, packages);
        Directory.CreateDirectory(folder);
        var theirs = Path.Combine(folder, FakeGitHub.PackageName("0.2.0"));
        File.WriteAllBytes(theirs, Package);
        var updater = Kept(new VelopackUpdater(new ReleaseFeed(_github, new Version(0, 1, 0), [_key.Public]), [_key.Public],
            new Installed(_root, "0.1.0", _process, id, folder)));

        Assert.False(updater.IsInstalled);
        Assert.Null(await updater.ReadyAsync(Ct));
        await updater.DiscardAsync();
        Assert.True(File.Exists(theirs));
    }

    [Fact]
    public async Task A_package_that_goes_after_the_last_check_starts_nothing()
    {
        var updater = Updater();
        var ready = await Download(updater);
        if (OperatingSystem.IsWindows())
        {
            // The held file is the protection itself: it cannot be deleted, and the update goes on with it.
            _process.Meanwhile = () => Assert.Throws<IOException>(() => File.Delete(Nupkg("0.2.0")));

            await updater.InstallAsync(ready, restart: true, Ct);

            Assert.Contains(Nupkg("0.2.0"), Assert.Single(_process.Started).Arguments);
            Assert.True(File.Exists(Nupkg("0.2.0")));
            return;
        }

        _process.Meanwhile = () => File.Delete(Nupkg("0.2.0"));

        Assert.Equal(UpdateProblem.Damaged, await Problem(updater.InstallAsync(ready, restart: true, Ct)));
        Assert.Empty(_process.Started);
    }

    [Fact]
    public async Task The_package_is_held_from_the_check_on()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the handle is tried with .NET's own lock");
        var updater = Updater();
        var ready = await Download(updater);
        var heldMeanwhile = false;
        _process.Meanwhile = () => heldMeanwhile = Held(Nupkg("0.2.0"));

        await updater.InstallAsync(ready, restart: true, Ct);

        Assert.True(heldMeanwhile);
        Assert.True(Held(Nupkg("0.2.0")));

        // Once more, and this time the start fails: then nothing is left open.
        _process.Refuses = new InvalidOperationException();
        await Problem(updater.InstallAsync(ready, restart: true, Ct));
        Assert.False(Held(Nupkg("0.2.0")));
    }

    [Theory]
    [InlineData("Curio")]
    [InlineData("Update")]
    public async Task Nothing_is_started_while_Curio_or_its_update_program_runs(string running)
    {
        var runs = false;
        var processes = new CurioProcesses(
            name => runs && name == running
                ? [new RunningProcess(2, name, Path.Combine(_root, name == "Update" ? "Update.exe" : "current/Curio.exe"))]
                : [],
            1, "Curio");
        string[] keys = [_key.Public];
        var updater = Kept(new VelopackUpdater(new ReleaseFeed(_github, new Version(0, 1, 0), keys), keys,
            new Installed(_root, "0.1.0", _process), processes));
        var ready = await Download(updater);
        runs = true;

        Assert.Equal(UpdateProblem.InUse, await Problem(updater.InstallAsync(ready, restart: true, Ct)));

        Assert.Empty(_process.Started);
        if (!OperatingSystem.IsWindows()) Assert.False(Held(Nupkg("0.2.0")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cancelled_install_starts_nothing(bool atTheLastMoment)
    {
        var updater = Updater();
        var ready = await Download(updater);
        using var cancel = new CancellationTokenSource();
        if (atTheLastMoment) _process.Meanwhile = cancel.Cancel;
        else cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => updater.InstallAsync(ready, restart: true, cancel.Token));

        Assert.Empty(_process.Started);
        if (!OperatingSystem.IsWindows()) Assert.False(Held(Nupkg("0.2.0")));
    }

    private static bool Held(string file)
    {
        try
        {
            using var alone = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    [Fact]
    public async Task A_cancelled_download_stays_a_cancel_and_the_next_one_works()
    {
        using var cancel = new CancellationTokenSource();
        _github.Answer(PackageAddress, () =>
        {
            cancel.Cancel();
            return new HttpResponseMessage { Content = new ByteArrayContent(Package) };
        });
        var updater = Updater();
        var offer = (await updater.FindAsync(false, false, Ct)).Offer!;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.DownloadAsync(offer, null, cancel.Token));
        Assert.Null(await updater.ReadyAsync(Ct));

        _github.Publish("0.2.0", _key, Package);
        Assert.Equal(New, (await updater.DownloadAsync(offer, null, Ct)).Version);
    }

    [Fact]
    public async Task A_package_that_does_not_fit_the_list_is_damaged_and_not_ready()
    {
        _github.Answer(PackageAddress, Package[..^1]);

        Assert.Equal(UpdateProblem.Damaged, await Problem(Download(Updater())));
        Assert.Empty(Files());
    }

    // SignedList has a public constructor: what it says is not believed until the signature says it too.
    [Fact]
    public async Task An_offer_that_nobody_signed_gets_nowhere()
    {
        var updater = Updater();
        var offer = (await updater.FindAsync(false, false, Ct)).Offer!;
        var forged = offer with { List = offer.List with { FileName = "../current/Curio.exe", Bytes = "{}"u8.ToArray() } };
        var asked = _github.Requests.Count;

        Assert.Equal(UpdateProblem.NotSigned, await Problem(updater.DownloadAsync(forged, null, Ct)));

        // And a name that was swapped in a signed one is not used: the name comes from the signed bytes.
        var renamed = offer with { List = offer.List with { FileName = "../current/Curio.exe" } };
        await updater.DownloadAsync(renamed, null, Ct);
        Assert.False(Directory.Exists(Path.Combine(_root, "current")));
        Assert.Equal(asked + 1, _github.Requests.Count);
        Assert.True(File.Exists(Nupkg("0.2.0")));
    }

    [Theory]
    [InlineData("0.2.0")]
    [InlineData("0.3.0")]
    public async Task An_offer_that_is_not_newer_is_not_downloaded(string current)
    {
        var offer = (await Updater().FindAsync(false, false, Ct)).Offer!;

        Assert.Equal(UpdateProblem.Unreadable, await Problem(Updater(current: current).DownloadAsync(offer, null, Ct)));
        Assert.Equal(0, PackagesAsked);
    }

    [Fact]
    public async Task A_copy_that_was_not_installed_can_do_nothing()
    {
        var offer = (await Updater().FindAsync(false, false, Ct)).Offer!;
        var asked = _github.Requests.Count;
        var processes = new CurioProcesses(_ => [new RunningProcess(2, "Curio", null)], 1, "Curio");
        IAppUpdater[] updaters =
        [
            Kept(new VelopackUpdater(new ReleaseFeed(_github, new Version(0, 1, 0), [_key.Public]), [_key.Public],
                new Installed(_root, null, _process), processes)),
            new NoUpdater(),
        ];
        File.WriteAllBytes(Nupkg("0.2.0"), Package);

        foreach (var updater in updaters)
        {
            Assert.False(updater.IsInstalled);
            Assert.Null(updater.ProgramFolder);
            Assert.Null(await updater.ReadyAsync(Ct));
            Assert.Null((await updater.FindAsync(false, false, Ct)).Offer);
            Assert.Equal(UpdateProblem.NotInstalled, await Problem(updater.DownloadAsync(offer, null, Ct)));
            await updater.DiscardAsync();
            Assert.Equal(UpdateProblem.NotInstalled,
                await Problem(updater.InstallAsync(new ReadyUpdate(New, offer.List.Sha256), restart: true, Ct)));
            Assert.False(updater.OtherCopyRuns());
            Assert.False(updater.UpdateRuns());
        }

        Assert.Equal(asked, _github.Requests.Count);
        Assert.Equal([FakeGitHub.PackageName("0.2.0")], Files());
        Assert.Empty(_process.Started);
    }

    [Fact]
    public void An_installed_copy_knows_its_folder_and_the_other_processes_of_it()
    {
        var processes = new CurioProcesses(
            name => [new RunningProcess(2, name, Path.Combine(_root, name == "Update" ? "Update.exe" : "current/Curio.exe"))],
            1, "Curio");
        var updater = Kept(new VelopackUpdater(new ReleaseFeed(_github, new Version(0, 1, 0), [_key.Public]), [_key.Public],
            new Installed(_root, "0.1.0", _process), processes));

        Assert.True(updater.IsInstalled);
        Assert.Equal(_root, updater.ProgramFolder);
        Assert.True(updater.OtherCopyRuns());
        Assert.True(updater.UpdateRuns());
    }

    // Velopack keeps its packages elsewhere when it cannot write into the program's folder: uninstalling deletes it still.
    [Fact]
    public void An_installed_copy_knows_its_folder_wherever_its_packages_are()
    {
        var updater = Kept(new VelopackUpdater(new ReleaseFeed(_github, new Version(0, 1, 0), [_key.Public]), [_key.Public],
            new Installed(_root, "0.1.0", _process, packages: Path.Combine(_root, "..", "elsewhere")),
            new CurioProcesses(_ => [], 1, "Curio")));

        Assert.False(updater.IsInstalled);
        Assert.Equal(_root, updater.ProgramFolder);
    }

    private sealed class DiskFillsUp : IProgress<int>
    {
        // ENOSPC, told while the package is being written.
        public void Report(int value) => throw new IOException("No space left on device", 28);
    }

    /// <summary>A folder in which nothing can be deleted, also not by root.</summary>
    private sealed class Frozen : IDisposable
    {
        private readonly string _folder;

        public Frozen(string folder)
        {
            _folder = folder;
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Chattr("+i");
            var probe = Path.Combine(folder, "probe");
            try
            {
                File.WriteAllText(probe, "");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;
            }

            Dispose();
            File.Delete(probe);
            Assert.Skip("this folder cannot be frozen here");
        }

        public void Dispose()
        {
            Chattr("-i");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        private void Chattr(string how)
        {
            try
            {
                using var chattr = System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo("chattr", [how, _folder]) { RedirectStandardError = true })!;
                chattr.WaitForExit();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // No chattr: the rights have to do.
            }
        }
    }

    // Progress<T> would tell later, on another thread.
    private sealed class Told(List<int> into) : IProgress<int>
    {
        public void Report(int value) => into.Add(value);
    }

    /// <summary>Records what would be started. The locator of Velopack's own tests would start it.</summary>
    private sealed class FakeProcess : IProcessImpl
    {
        public List<(string Program, string[] Arguments)> Started { get; } = [];

        public Exception? Refuses { get; set; }

        public string GetCurrentProcessPath() => throw new NotSupportedException();

        /// <summary>Asked for between the last check of the package and the start of the update program.</summary>
        public Action? Meanwhile { get; set; }

        public uint GetCurrentProcessId()
        {
            Meanwhile?.Invoke();
            return 1234;
        }

        public void StartProcess(string exePath, IEnumerable<string> args, string workDir, bool showWindow)
        {
            if (Refuses is not null) throw Refuses;
            Started.Add((exePath, [.. args]));
        }

        public void Exit(int exitCode) => throw new NotSupportedException();
    }

    private sealed class Installed(
        string root, string? version, IProcessImpl process, string id = "CurioApp", string? packages = null) : TestVelopackLocator(
        id, version ?? "0.1.0", packages ?? Path.Combine(root, "packages"), Path.Combine(root, "current"), root,
        Path.Combine(root, "Update.exe"))
    {
        public override Velopack.SemanticVersion? CurrentlyInstalledVersion =>
            version is null ? null : base.CurrentlyInstalledVersion;

        public override IProcessImpl Process => process;

        public Action? Asked { get; init; }

        public override string? PackagesDir
        {
            get
            {
                Asked?.Invoke();
                return base.PackagesDir;
            }
        }
    }
}
