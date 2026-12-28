using System.Runtime.CompilerServices;
using Curio.App.Services;
using Curio.Data.Tests;
using Curio.Online.Tests;
using Curio.Online.Updates;
using Velopack.Exceptions;

namespace Curio.App.Tests;

/// <summary>
/// Two open windows are two programs: each has its own <see cref="UpdateService"/>, over one settings file and one
/// packages folder. What the other one did counts when this one closes, restarts or has its hourly turn.
/// </summary>
public sealed partial class VelopackUpdaterTests
{
    private readonly List<UpdateService> _windows = [];

    private AppSettingsStore SharedSettings() => new(Path.Combine(_root, "settings.json"));

    // A window that was open before anything was downloaded, unless the test says otherwise.
    private UpdateService OpenWindow(HandDelay? delay = null)
    {
        var window = new UpdateService(Updater(), SharedSettings(), new FakeClock(1_700_000_000_000),
            ImmediateUiDispatcher.Instance, (delay ?? new HandDelay()).Delay);
        _windows.Add(window);
        return window;
    }

    private async Task CloseWindows()
    {
        foreach (var window in _windows) await window.DisposeAsync();
    }

    [Fact]
    public async Task Updates_switched_off_in_one_window_count_when_the_other_one_closes()
    {
        await Download(Updater());
        var a = OpenWindow();
        var b = OpenWindow();
        await b.CheckNowAsync();

        await a.SetAutomaticAsync(false);

        Assert.Equal(UpdateProblem.NotInstalled, await b.InstallAsync(restart: false, Ct));
        Assert.Empty(_process.Started);
        Assert.False(b.Automatic);
        await CloseWindows();
    }

    [Fact]
    public async Task A_version_that_one_window_downloaded_is_installed_by_the_last_one()
    {
        var a = OpenWindow();
        var b = OpenWindow();

        await a.CheckNowAsync();

        Assert.True(b.MayInstallOnClose);
        Assert.Null(await b.InstallAsync(restart: false, Ct));
        Assert.Single(_process.Started);
        await CloseWindows();
    }

    [Fact]
    public async Task A_version_that_one_window_discarded_is_not_ready_in_the_other_before_a_restart()
    {
        var a = OpenWindow();
        await a.CheckNowAsync();
        var b = OpenWindow();
        await b.CheckNowAsync();
        Assert.NotNull(b.Ready);
        _github.Releases();
        await a.CheckNowAsync();

        Assert.Equal(UpdateProblem.Damaged, await b.CheckReadyAsync());

        Assert.Null(b.Ready);
        Assert.Equal(new UpdateState(UpdatePhase.Idle), b.State);
        Assert.False(b.MayInstallOnClose);
        await CloseWindows();
    }

    [Fact]
    public async Task A_version_that_one_window_tried_is_not_tried_again_by_the_other_one_on_close()
    {
        var a = OpenWindow();
        var b = OpenWindow();
        await a.CheckNowAsync();
        SharedSettings().Update(s => s with { UpdateTried = "0.2.0" });

        Assert.Equal(UpdateProblem.NotInstalled, await b.InstallAsync(restart: false, Ct));
        Assert.Empty(_process.Started);

        // Restart now still does.
        Assert.Null(await b.InstallAsync(restart: true, Ct));
        Assert.Single(_process.Started);
        await CloseWindows();
    }

    [Fact]
    public async Task The_hourly_turn_of_one_window_sees_what_the_other_one_did()
    {
        var delay = new HandDelay();
        var a = OpenWindow();
        await a.CheckNowAsync();
        var b = OpenWindow(delay);
        b.Start();
        var (_, wait) = await delay.NextAsync();
        wait.SetResult();
        (_, wait) = await delay.NextAsync();
        Assert.NotNull(b.Ready);

        await a.SetAutomaticAsync(false);
        _github.Releases();
        await a.CheckNowAsync();
        wait.SetResult();
        await delay.NextAsync();

        Assert.False(b.Automatic);
        Assert.Null(b.Ready);
        Assert.Equal(new UpdateState(UpdatePhase.Idle), b.State);
        await CloseWindows();
    }

    private string Lock => Path.Combine(Packages, "curio.lock");

    // As another window holds it while it works in the folder.
    private FileStream HoldLock() => new(Lock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private (string, long)[] Contents() => [.. Directory.EnumerateFiles(Packages)
        .Where(f => !Path.GetFileName(f).EndsWith("lock", StringComparison.Ordinal))
        .Select(f => (Path.GetFileName(f), new FileInfo(f).Length)).Order()];

    [Fact]
    public async Task While_one_window_downloads_the_other_one_leaves_the_folder_alone()
    {
        var a = Updater();
        var ready = await Download(a);
        _github.Releases(FakeGitHub.Release("0.3.0"), FakeGitHub.Release("0.2.0"));
        _github.Publish("0.3.0", _key, Package);
        var b = Updater();
        var newer = (await b.FindAsync(false, false, Ct)).Offer!;
        var writing = new Stopped();
        var download = a.DownloadAsync(newer, writing, Ct);
        await writing.Reached.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        var before = Contents();
        Assert.Contains("download.tmp", before.Select(f => f.Item1));

        Assert.Equal(UpdateProblem.InUse, await Problem(b.ReadyAsync(Ct)));
        Assert.Equal(UpdateProblem.InUse, await Problem(b.DiscardAsync()));
        Assert.Equal(UpdateProblem.InUse, await Problem(b.DownloadAsync(newer, null, Ct)));
        Assert.Equal(UpdateProblem.InUse, await Problem(b.InstallAsync(ready, restart: true, Ct)));

        Assert.Equal(before, Contents());
        Assert.Empty(_process.Started);
        writing.Go();
        Assert.Equal(new Version(0, 3, 0), (await download).Version);
        Assert.Equal(new Version(0, 3, 0), (await b.ReadyAsync(Ct))!.Version);
    }

    [Fact]
    public async Task The_lock_is_let_go_after_every_call_and_the_file_stays()
    {
        var updater = Updater();
        var ready = await Download(updater);
        void LetGo() => HoldLock().Dispose();
        LetGo();
        await updater.ReadyAsync(Ct);
        LetGo();
        await updater.InstallAsync(ready, restart: true, Ct);
        LetGo();
        _process.Refuses = new InvalidOperationException();
        await Problem(updater.InstallAsync(ready, restart: true, Ct));
        LetGo();
        _github.Answer(PackageAddress, Package[..^1]);
        File.Delete(Nupkg("0.2.0"));
        await Problem(Download(updater));
        LetGo();
        await updater.DiscardAsync();
        LetGo();

        Assert.True(File.Exists(Lock));
        Assert.Empty(Files());
    }

    [Fact]
    public async Task The_lock_is_held_while_the_update_program_is_started()
    {
        var updater = Updater();
        var ready = await Download(updater);
        var held = false;
        _process.Meanwhile = () => held = Held(Lock);

        await updater.InstallAsync(ready, restart: true, Ct);

        Assert.True(held);
    }

    [Fact]
    public async Task A_lock_that_is_let_go_soon_is_waited_for()
    {
        await Download(Updater());
        var held = HoldLock();
        var waits = new List<TimeSpan>();
        var updater = Updater(delay: (span, _) =>
        {
            waits.Add(span);
            if (waits.Count == 2) held.Dispose();
            return Task.CompletedTask;
        });

        Assert.NotNull(await updater.ReadyAsync(Ct));
        Assert.Equal(2, waits.Count);
    }

    [Fact]
    public async Task A_lock_that_stays_held_is_given_up_after_about_a_second()
    {
        await Download(Updater());
        using var held = HoldLock();
        var waited = TimeSpan.Zero;
        var updater = Updater(delay: (span, _) =>
        {
            waited += span;
            return Task.CompletedTask;
        });

        Assert.Equal(UpdateProblem.InUse, await Problem(updater.ReadyAsync(Ct)));
        Assert.Equal(TimeSpan.FromSeconds(1), waited);
    }

    [Fact]
    public async Task A_cancel_ends_the_wait_for_the_lock()
    {
        await Download(Updater());
        using var held = HoldLock();
        using var cancel = new CancellationTokenSource();
        var updater = Updater(delay: (_, ct) =>
        {
            cancel.Cancel();
            return Task.FromCanceled(ct);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.ReadyAsync(cancel.Token));
    }

    [Fact]
    public async Task A_lock_that_may_not_be_opened_is_a_disk_problem_and_not_in_use()
    {
        // Opening a folder is refused.
        Directory.CreateDirectory(Lock);

        Assert.Equal(UpdateProblem.Disk, await Problem(Updater().ReadyAsync(Ct)));
        Assert.Equal(UpdateProblem.Disk, await Problem(Updater().DiscardAsync()));
        Assert.Equal(UpdateProblem.Disk, await Problem(Download(Updater())));
    }

    // Velopack's lock does not keep out another handle of the same process on Linux, so it is made to fail: at the first
    // thing Velopack asks for once the two files beside the package are written.
    [Fact]
    public async Task Velopacks_own_lock_is_in_use_too()
    {
        string[] keys = [_key.Public];
        var locator = new Installed(_root, "0.1.0", _process)
        {
            Asked = () =>
            {
                if (File.Exists(List + ".tmp")) throw (Exception)RuntimeHelpers.GetUninitializedObject(typeof(AcquireLockFailedException));   // it has no public constructor
            },
        };
        var updater = Kept(new VelopackUpdater(new ReleaseFeed(_github, new Version(0, 1, 0), keys), keys, locator, delay: NoWait));

        Assert.Equal(UpdateProblem.InUse, await Problem(Download(updater)));
        Assert.Empty(Files());
    }

    [Fact]
    public async Task Without_a_packages_folder_nothing_is_ready_and_none_is_made()
    {
        Directory.Delete(Packages);

        Assert.Null(await Updater().ReadyAsync(Ct));
        await Updater().DiscardAsync();

        Assert.False(Directory.Exists(Packages));
    }

    [Fact]
    public async Task An_automatic_look_that_found_the_folder_in_use_is_tried_again_after_an_hour()
    {
        var delay = new HandDelay();
        var clock = new FakeClock(1_700_000_000_000);
        var window = new UpdateService(Updater(), SharedSettings(), clock, ImmediateUiDispatcher.Instance, delay.Delay);
        _windows.Add(window);
        var held = HoldLock();
        window.Start();
        var (_, wait) = await delay.NextAsync();
        wait.SetResult();
        (_, wait) = await delay.NextAsync();
        Assert.Equal(new UpdateState(UpdatePhase.Idle), window.State);
        Assert.Null(window.LastLook);

        await window.CheckNowAsync();
        Assert.Equal(new UpdateState(UpdatePhase.Failed, Problem: UpdateProblem.InUse), window.State);

        held.Dispose();
        clock.Advance(TimeSpan.FromHours(1));
        wait.SetResult();
        await delay.NextAsync();

        Assert.Equal(new UpdateState(UpdatePhase.Ready, New), window.State);
        await CloseWindows();
    }

    // A download that stops at its first percent until it is told to go on.
    private sealed class Stopped : IProgress<int>
    {
        private readonly ManualResetEventSlim _go = new();

        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Report(int value)
        {
            Reached.TrySetResult();
            _go.Wait(TimeSpan.FromSeconds(30));
        }

        public void Go() => _go.Set();
    }
}
