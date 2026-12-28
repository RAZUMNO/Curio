using System.Globalization;
using Curio.App.Services;
using Curio.Data.Tests;
using Curio.Online.Updates;

namespace Curio.App.Tests;

public sealed class UpdateServiceTests : IDisposable
{
    // Above the version of the program that runs the tests, whatever that is by then.
    private static readonly Version Next = new(AppVersion.Current.Major, AppVersion.Current.Minor + 1, 0);
    private static readonly Version Later = new(AppVersion.Current.Major, AppVersion.Current.Minor + 2, 0);
    private static readonly DateTimeOffset Start = new(2027, 3, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly TempDir _tmp = new();
    private readonly FakeUpdater _updater = new();
    private readonly FakeClock _clock = new(Start.ToUnixTimeMilliseconds());
    private readonly HandDelay _delay = new();
    private readonly List<UpdateService> _services = [];

    private string SettingsFile => Path.Combine(_tmp.Path, "settings.json");
    private AppSettingsStore Store => new(SettingsFile);

    public void Dispose()
    {
        foreach (var service in _services) service.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Assert.False(_updater.Overlapped, "two calls of the updater ran at once");
        _tmp.Dispose();
    }

    private UpdateService Service(IUiDispatcher? ui = null, AppSettingsStore? store = null)
    {
        var service = new UpdateService(_updater, store ?? Store, _clock, ui ?? ImmediateUiDispatcher.Instance, _delay.Delay);
        _services.Add(service);
        return service;
    }

    private void Stored(Func<AppSettings, AppSettings> change) => Store.Update(change);

    private long HoursAgo(double hours) => _clock.NowMs - (long)TimeSpan.FromHours(hours).TotalMilliseconds;

    // Ends the wait the loop is in; comes back when it waits again, with everything of that turn done.
    private async Task<TaskCompletionSource> Turn(TaskCompletionSource wait)
    {
        wait.SetResult();
        var next = (await _delay.NextAsync()).End;
        // A close leaves its time limit behind, cancelled: that is not the loop's wait.
        while (next.Task.IsCanceled) next = (await _delay.NextAsync()).End;
        return next;
    }

    // Started, and at the wait of 30 seconds.
    private async Task<(UpdateService Service, TaskCompletionSource Wait)> Started()
    {
        var service = Service();
        service.Start();
        var (span, wait) = await _delay.NextAsync();
        Assert.Equal(TimeSpan.FromSeconds(30), span);
        return (service, wait);
    }

    private static Task Within(Task task) => task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(null, "2027-03-10T12:00:00Z", true, true)]
    [InlineData(null, "2027-03-10T12:00:00Z", false, true)]
    [InlineData("2027-03-10T00:00:01Z", "2027-03-10T12:00:00Z", true, false)]
    [InlineData("2027-03-10T00:00:00Z", "2027-03-10T12:00:00Z", true, true)]
    [InlineData("2027-03-10T00:00:00Z", "2027-03-10T12:00:00Z", false, false)]
    [InlineData("2027-03-09T12:00:01Z", "2027-03-10T12:00:00Z", false, false)]
    [InlineData("2027-03-09T12:00:00Z", "2027-03-10T12:00:00Z", false, true)]
    [InlineData("2027-03-10T12:00:00Z", "2027-03-10T12:00:00Z", true, false)]
    public void When_a_look_is_due(string? last, string now, bool atStart, bool due)
    {
        static long Ms(string at) => DateTimeOffset.Parse(at, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

        Assert.Equal(due, UpdateService.IsDue(last is null ? null : Ms(last), Ms(now), atStart));
    }

    [Theory]
    [InlineData(long.MinValue, true)]
    [InlineData(long.MaxValue, true)]
    public void A_time_that_makes_no_sense_is_due(long last, bool due) =>
        Assert.Equal(due, UpdateService.IsDue(last, Start.ToUnixTimeMilliseconds(), atStart: false));

    [Fact]
    public async Task The_first_look_comes_after_30_seconds_then_a_check_every_hour()
    {
        var (service, wait) = await Started();
        Assert.Empty(_updater.Finds);

        wait.SetResult();
        var (span, next) = await _delay.NextAsync();

        Assert.Equal(TimeSpan.FromHours(1), span);
        Assert.Single(_updater.Finds);
        Assert.Equal(_clock.NowMs, service.LastLook);
        Assert.Equal(_clock.NowMs, Store.Load().LastUpdateLook);
        Assert.Equal(new UpdateState(UpdatePhase.Idle), service.State);

        await Turn(next);
        Assert.Single(_updater.Finds);
    }

    [Fact]
    public async Task A_last_look_in_the_future_is_due()
    {
        Stored(s => s with { LastUpdateLook = HoursAgo(-48) });
        var (service, wait) = await Started();

        await Turn(wait);

        Assert.Single(_updater.Finds);
        Assert.Equal(_clock.NowMs, service.LastLook);
    }

    [Fact]
    public async Task After_a_long_sleep_there_is_one_look()
    {
        Stored(s => s with { LastUpdateLook = HoursAgo(1) });
        Marked(test: false);
        var (_, wait) = await Started();
        wait = await Turn(wait);
        Assert.Empty(_updater.Finds);

        _clock.Advance(TimeSpan.FromDays(10));
        wait = await Turn(wait);
        await Turn(wait);

        Assert.Single(_updater.Finds);
    }

    [Fact]
    public async Task A_failed_look_says_nothing_and_is_tried_again_after_an_hour()
    {
        // Due at start, but not for a day after that.
        Stored(s => s with { LastUpdateLook = HoursAgo(13) });
        _updater.FindFails = new UpdateException(UpdateProblem.Offline);
        var (service, wait) = await Started();

        wait = await Turn(wait);

        Assert.Equal(new UpdateState(UpdatePhase.Idle), service.State);
        Assert.Equal(HoursAgo(13), service.LastLook);
        _updater.FindFails = null;
        _clock.Advance(TimeSpan.FromHours(1));
        wait = await Turn(wait);
        Assert.Equal(2, _updater.Finds.Count);
        Assert.Equal(_clock.NowMs, service.LastLook);

        await Turn(wait);
        Assert.Equal(2, _updater.Finds.Count);
    }

    [Fact]
    public async Task A_bug_in_a_look_ends_neither_the_loop_nor_the_app()
    {
        _updater.FindFails = new InvalidOperationException("a bug");
        var (service, wait) = await Started();
        wait = await Turn(wait);
        Assert.Equal(new UpdateState(UpdatePhase.Idle), service.State);

        _updater.FindFails = null;
        _clock.Advance(TimeSpan.FromDays(1));
        await Turn(wait);

        Assert.Equal(2, _updater.Finds.Count);
    }

    [Fact]
    public async Task Check_now_tells_the_reason()
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.Offered = FakeUpdater.Offer(Next);
        var service = Service();
        await service.CheckNowAsync();
        _updater.FindFails = new UpdateException(UpdateProblem.Limit);

        await service.CheckNowAsync();

        Assert.Equal(new UpdateState(UpdatePhase.Failed, Problem: UpdateProblem.Limit), service.State);
        Assert.Equal(FakeUpdater.Ready(Next), service.Ready);
        Assert.True(await ClosingInstalls(service));
    }

    [Fact]
    public async Task Check_now_joins_a_running_look()
    {
        _updater.Offered = FakeUpdater.Offer(Next);
        _updater.DownloadGate = new();
        var (service, wait) = await Started();
        wait.SetResult();
        await Within(_updater.Downloading.Task);

        var first = service.CheckNowAsync();
        var second = service.CheckNowAsync();
        Assert.False(first.IsCompleted);
        _updater.DownloadGate.SetResult();
        await Within(Task.WhenAll(first, second));

        Assert.Single(_updater.Finds);
        Assert.Equal(1, _updater.Downloads);
        Assert.Equal(new UpdateState(UpdatePhase.Ready, Next), service.State);
    }

    [Fact]
    public async Task Check_now_that_joined_an_automatic_look_tells_why_it_failed()
    {
        _updater.FindGate = new();
        var (service, wait) = await Started();
        wait.SetResult();
        await Within(_updater.Finding.Task);

        var check = service.CheckNowAsync();
        _updater.FindFails = new UpdateException(UpdateProblem.Server);
        _updater.FindGate.SetResult();
        await Within(check);

        Assert.Equal(new UpdateState(UpdatePhase.Failed, Problem: UpdateProblem.Server), service.State);
    }

    [Fact]
    public async Task The_state_shows_checking_and_downloading_with_percent()
    {
        _updater.Offered = FakeUpdater.Offer(Next);
        _updater.FindGate = new();
        _updater.DownloadGate = new();
        var service = Service();
        var changes = 0;
        service.Changed += () => changes++;

        var check = service.CheckNowAsync();
        Assert.Equal(new UpdateState(UpdatePhase.Checking), service.State);
        _updater.FindGate.SetResult();
        await Within(_updater.Downloading.Task);
        Assert.Equal(new UpdateState(UpdatePhase.Downloading, Next), service.State);

        var before = changes;
        _updater.Progress!.Report(45);
        _updater.Progress!.Report(45);
        Assert.Equal(new UpdateState(UpdatePhase.Downloading, Next, 45), service.State);
        Assert.Equal(before + 1, changes);

        _updater.DownloadGate.SetResult();
        await Within(check);
        // One that is late changes nothing.
        _updater.Progress!.Report(99);
        Assert.Equal(new UpdateState(UpdatePhase.Ready, Next), service.State);
    }

    [Fact]
    public async Task Check_now_downloads_with_automatic_updates_off()
    {
        Stored(s => s with { GetUpdates = false });
        _updater.Offered = FakeUpdater.Offer(Next);
        var (service, wait) = await Started();
        wait = await Turn(wait);
        Assert.Empty(_updater.Finds);

        await service.CheckNowAsync();

        Assert.Equal(FakeUpdater.Ready(Next), service.Ready);
        Assert.False(await ClosingInstalls(service));
    }

    [Fact]
    public async Task A_withdrawn_version_is_deleted_and_without_network_it_stays()
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.FindFails = new UpdateException(UpdateProblem.Offline);
        var (service, wait) = await Started();
        wait = await Turn(wait);
        Assert.Equal(0, _updater.Discards);
        Assert.Equal(new UpdateState(UpdatePhase.Ready, Next), service.State);

        _updater.FindFails = null;
        await Turn(wait);

        Assert.Equal(1, _updater.Discards);
        Assert.Null(service.Ready);
        Assert.Equal(new UpdateState(UpdatePhase.Idle), service.State);
        Assert.False(await ClosingInstalls(service));
    }

    [Fact]
    public async Task The_same_version_and_hash_is_not_downloaded_again()
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.Offered = FakeUpdater.Offer(Next);
        var service = Service();

        await service.CheckNowAsync();

        Assert.Equal(0, _updater.Downloads);
        Assert.Equal(new UpdateState(UpdatePhase.Ready, Next), service.State);

        // Made again under the same number.
        _updater.Offered = FakeUpdater.Offer(Next, 'B');
        await service.CheckNowAsync();
        Assert.Equal(FakeUpdater.Ready(Next, 'B'), service.Ready);
    }

    [Fact]
    public async Task A_newer_version_replaces_the_ready_one()
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.Offered = FakeUpdater.Offer(Later);
        var service = Service();

        await service.CheckNowAsync();

        Assert.Equal(1, _updater.Downloads);
        Assert.Equal(FakeUpdater.Ready(Later), service.Ready);
        Assert.Equal(new UpdateState(UpdatePhase.Ready, Later), service.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task After_a_download_that_did_not_end_well_the_disk_is_asked_again(bool stays)
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.Offered = FakeUpdater.Offer(Later);
        _updater.DownloadFails = new UpdateException(UpdateProblem.DiskFull);
        _updater.DownloadGate = new();
        var (service, wait) = await Started();
        wait.SetResult();
        await Within(_updater.Downloading.Task);
        if (!stays) _updater.OnDisk = null;

        _updater.DownloadGate.SetResult();
        await _delay.NextAsync();

        Assert.Equal(stays ? FakeUpdater.Ready(Next) : null, service.Ready);
        Assert.Equal(stays ? new UpdateState(UpdatePhase.Ready, Next) : new UpdateState(UpdatePhase.Idle), service.State);
        Assert.Null(service.LastLook);
    }

    [Fact]
    public async Task A_file_held_at_start_is_asked_for_again_an_hour_later()
    {
        Stored(s => s with { LastUpdateLook = HoursAgo(1) });
        Marked(test: false);
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.ReadyFails = new UpdateException(UpdateProblem.Disk);
        var (service, wait) = await Started();
        Assert.Null(service.Ready);
        Assert.Equal(new UpdateState(UpdatePhase.Idle), service.State);
        wait = await Turn(wait);

        _updater.ReadyFails = null;
        await Turn(wait);

        Assert.Equal(new UpdateState(UpdatePhase.Ready, Next), service.State);
        Assert.Empty(_updater.Finds);
    }

    [Fact]
    public async Task Switching_test_versions_off_drops_a_ready_test_version()
    {
        Stored(s => s with { GetTestVersions = true });
        _updater.OfferedToTesters = FakeUpdater.Offer(Next);
        var service = Service();
        await service.CheckNowAsync();
        Assert.True(service.Tests);
        Assert.Equal(FakeUpdater.Ready(Next), service.Ready);

        await service.SetTestsAsync(false);
        await Within(service.WhenIdle);

        Assert.False(service.Tests);
        Assert.False(Store.Load().GetTestVersions);
        Assert.Equal([true, false], _updater.Finds);
        Assert.Equal(1, _updater.Discards);
        Assert.Null(service.Ready);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Test_versions_off_with_automatic_updates_off_withdraws_and_downloads_nothing(bool stableOffered)
    {
        Stored(s => s with { GetUpdates = false, GetTestVersions = true });
        _updater.OfferedToTesters = FakeUpdater.Offer(Later);
        if (stableOffered) _updater.Offered = FakeUpdater.Offer(Next);
        var service = Service();
        await service.CheckNowAsync();
        Assert.Equal(FakeUpdater.Ready(Later), service.Ready);

        await service.SetTestsAsync(false);
        await Within(service.WhenIdle);

        Assert.Equal([true, false], _updater.Finds);
        Assert.Null(service.Ready);
        Assert.Equal(1, _updater.Discards);
        Assert.Equal(1, _updater.Downloads);
        // "Up to date" would be untrue with a newer version seen.
        Assert.Equal(new UpdateState(UpdatePhase.Idle, stableOffered ? Next : null), service.State);
    }

    [Fact]
    public async Task Test_versions_off_with_automatic_updates_off_keeps_a_ready_version_older_than_the_offered_one()
    {
        Stored(s => s with { GetUpdates = false, GetTestVersions = true });
        _updater.Offered = FakeUpdater.Offer(Next);
        var service = Service();
        await service.CheckNowAsync();
        // Out since that look, and not yet downloaded.
        _updater.Offered = FakeUpdater.Offer(Later);

        await service.SetTestsAsync(false);
        await Within(service.WhenIdle);

        Assert.Equal([true, false], _updater.Finds);
        Assert.Equal(FakeUpdater.Ready(Next), service.Ready);
        Assert.Equal(0, _updater.Discards);
        Assert.Equal(1, _updater.Downloads);
        Assert.Equal(new UpdateState(UpdatePhase.Ready, Next), service.State);
    }

    // Nothing says after a restart how a download was published: it counts as a test version.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Test_versions_off_with_automatic_updates_off_deletes_an_older_ready_test_version(bool restarted)
    {
        Stored(s => s with { GetUpdates = false, GetTestVersions = true });
        _updater.OfferedToTesters = FakeUpdater.Offer(Next, test: true);
        if (restarted) _updater.OnDisk = FakeUpdater.Ready(Next);
        var service = Service();
        if (!restarted) await service.CheckNowAsync();
        _updater.Offered = FakeUpdater.Offer(Later);

        await service.SetTestsAsync(false);
        await Within(service.WhenIdle);

        Assert.Null(service.Ready);
        Assert.Equal(1, _updater.Discards);
        Assert.Equal(restarted ? 0 : 1, _updater.Downloads);
        Assert.Equal(new UpdateState(UpdatePhase.Idle, Later), service.State);
    }

    [Fact]
    public async Task A_ready_version_that_a_look_finds_released_stays_when_test_versions_go_off()
    {
        Stored(s => s with { GetUpdates = false, GetTestVersions = true });
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.Offered = FakeUpdater.Offer(Next);
        var service = Service();
        await service.CheckNowAsync();
        _updater.Offered = FakeUpdater.Offer(Later);

        await service.SetTestsAsync(false);
        await Within(service.WhenIdle);

        Assert.Equal(FakeUpdater.Ready(Next), service.Ready);
        Assert.Equal(0, _updater.Discards);
    }

    [Fact]
    public async Task Test_versions_off_with_automatic_updates_off_keeps_a_version_that_is_still_offered()
    {
        Stored(s => s with { GetUpdates = false, GetTestVersions = true });
        _updater.Offered = FakeUpdater.Offer(Next);
        var service = Service();
        await service.CheckNowAsync();

        await service.SetTestsAsync(false);
        await Within(service.WhenIdle);

        Assert.Equal([true, false], _updater.Finds);
        Assert.Equal(FakeUpdater.Ready(Next), service.Ready);
        Assert.Equal(0, _updater.Discards);
        Assert.Equal(new UpdateState(UpdatePhase.Ready, Next), service.State);
    }

    [Fact]
    public async Task A_switch_flipped_during_a_look_counts_after_it_without_a_second_download()
    {
        _updater.Offered = FakeUpdater.Offer(Next);
        _updater.DownloadGate = new();
        var service = Service();
        var check = service.CheckNowAsync();
        await Within(_updater.Downloading.Task);

        await service.SetTestsAsync(true);
        _updater.DownloadGate.SetResult();
        await Within(check);
        await Within(service.WhenIdle);

        Assert.Equal([null, true], _updater.Finds);
        Assert.Equal(1, _updater.Downloads);
    }

    [Fact]
    public async Task Switching_automatic_updates_on_looks_only_when_one_is_due()
    {
        Stored(s => s with { GetUpdates = false, LastUpdateLook = HoursAgo(2) });
        var service = Service();

        await service.SetAutomaticAsync(true);
        await Within(service.WhenIdle);
        Assert.Empty(_updater.Finds);
        Assert.True(Store.Load().GetUpdates);

        _clock.Advance(TimeSpan.FromDays(1));
        await service.SetAutomaticAsync(false);
        await service.SetAutomaticAsync(true);
        await Within(service.WhenIdle);
        Assert.Single(_updater.Finds);
    }

    [Fact]
    public async Task A_look_by_itself_stops_when_its_own_read_says_off()
    {
        _updater.Offered = FakeUpdater.Offer(Next);
        var service = Service();
        // Another window.
        Stored(s => s with { GetUpdates = false });

        await service.SetTestsAsync(true);
        await Within(service.WhenIdle);

        Assert.False(service.Automatic);
        Assert.Empty(_updater.Finds);
        Assert.Null(service.LastLook);
        Assert.Equal(UpdatePhase.Idle, service.State.Phase);

        await Within(service.CheckNowAsync());
        Assert.Single(_updater.Finds);
        Assert.Equal(UpdatePhase.Ready, service.State.Phase);
    }

    [Fact]
    public async Task Check_now_that_joins_such_a_look_still_looks()
    {
        _updater.Offered = FakeUpdater.Offer(Next);
        var service = Service();
        _updater.UpdateRunning = true;
        await service.SetTestsAsync(true);
        var (_, wait) = await _delay.NextAsync();   // the look waits for the update program
        Stored(s => s with { GetUpdates = false });

        var check = service.CheckNowAsync();
        _updater.UpdateRunning = false;
        wait.SetResult();
        await Within(check);

        Assert.Single(_updater.Finds);
        Assert.Equal(UpdatePhase.Ready, service.State.Phase);
    }

    [Fact]
    public async Task Clicks_are_written_in_their_order_off_the_ui_thread()
    {
        var store = Store;
        var service = Service(store: store);
        using var held = new HeldStore(store);

        // All four come back while the first of them cannot be written.
        var writes = await Task.Run(() => new[]
        {
            service.SetAutomaticAsync(false), service.SetTestsAsync(true), service.SetAutomaticAsync(true),
            service.SetAutomaticAsync(false),
        }, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.All(writes, write => Assert.False(write.IsCompleted));
        await held.LetGo();
        await Within(Task.WhenAll(writes));

        Assert.False(Store.Load().GetUpdates);
        Assert.True(Store.Load().GetTestVersions);
        Assert.False(service.Automatic);
    }

    [Fact]
    public async Task A_tests_switch_that_cannot_be_written_during_a_look_is_asked_about_once_more()
    {
        _updater.Offered = FakeUpdater.Offer(Next);
        _updater.DownloadGate = new();
        var store = Store;
        var service = Service(store: store);
        _updater.ReadyGate = new();
        var check = service.CheckNowAsync();
        // The look has read the settings file; the switch it asks with is read after the disk.
        await Within(_updater.Asking.Task);
        using var held = new HeldStore(store);
        var click = service.SetTestsAsync(true);
        // Asks with the switch before it is known that it cannot be written.
        _updater.ReadyGate.SetResult();
        await Within(_updater.Downloading.Task);
        Directory.CreateDirectory(SettingsFile + ".tmp");
        await held.LetGo();
        await Assert.ThrowsAnyAsync<Exception>(() => click);

        _updater.DownloadGate.SetResult();
        await Within(check);

        Assert.Equal([true, null], _updater.Finds);
    }

    [Fact]
    public async Task A_tests_switch_that_cannot_be_written_between_looks_counts_at_the_next_turn()
    {
        var (service, wait) = await Started();
        wait = await Turn(wait);
        Directory.CreateDirectory(SettingsFile + ".tmp");
        await Assert.ThrowsAnyAsync<Exception>(() => service.SetTestsAsync(true));

        await Turn(wait);

        Assert.Equal([null, null], _updater.Finds);
    }

    [Theory]
    [InlineData(UpdateProblem.Damaged)]
    [InlineData(UpdateProblem.Disk)]
    [InlineData(UpdateProblem.DiskFull)]
    public async Task An_install_that_fails_before_the_update_program_leaves_no_mark(UpdateProblem problem)
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.Offered = FakeUpdater.Offer(Next);
        var (service, _) = await Started();
        _updater.InstallFails = new UpdateException(problem);
        if (problem == UpdateProblem.Damaged) _updater.Installing = () => _updater.OnDisk = null;

        Assert.Equal(problem, await service.InstallAsync(restart: false, TestContext.Current.CancellationToken));
        Assert.Null(Store.Load().UpdateTried);
        await service.CheckNowAsync();

        Assert.Equal(new UpdateState(UpdatePhase.Ready, Next), service.State);
        Assert.Null(Store.Load().UpdateTried);
        _updater.InstallFails = null;
        _updater.Installing = null;
        Assert.True(await ClosingInstalls(service));
    }

    [Fact]
    public async Task An_install_that_fails_keeps_the_mark_of_an_earlier_one()
    {
        Stored(s => s with { UpdateTried = Text(Next) });
        _updater.OnDisk = FakeUpdater.Ready(Next);
        var (service, _) = await Started();
        _updater.InstallFails = new UpdateException(UpdateProblem.Disk);

        Assert.Equal(UpdateProblem.Disk, await service.InstallAsync(restart: true, TestContext.Current.CancellationToken));

        Assert.Equal(Text(Next), Store.Load().UpdateTried);
        _updater.InstallFails = null;
        Assert.False(await ClosingInstalls(service));
        Assert.Equal(new UpdateState(UpdatePhase.Failed, Next, Problem: UpdateProblem.NotInstalled), service.State);
    }

    [Fact]
    public async Task An_update_program_that_cannot_be_started_keeps_the_mark()
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        var (service, _) = await Started();
        _updater.InstallFails = new UpdateException(UpdateProblem.NotInstalled);

        Assert.Equal(UpdateProblem.NotInstalled, await service.InstallAsync(restart: false, TestContext.Current.CancellationToken));

        Assert.Equal(Text(Next), Store.Load().UpdateTried);
        _updater.InstallFails = null;
        Assert.False(await ClosingInstalls(service));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Test_versions_switched_off_while_nothing_may_look_are_not_forgotten(bool duringInstall)
    {
        Stored(s => s with { GetTestVersions = true });
        _updater.OfferedToTesters = FakeUpdater.Offer(Next);
        var (service, wait) = await Started();
        wait = await Turn(wait);
        Assert.Equal(FakeUpdater.Ready(Next), service.Ready);

        if (duringInstall)
        {
            _updater.InstallGate = new();
            _updater.InstallFails = new UpdateException(UpdateProblem.NotInstalled);
            var install = service.InstallAsync(restart: true, TestContext.Current.CancellationToken);
            await Within(_updater.InstallBegun.Task);
            await service.SetTestsAsync(false);
            _updater.InstallGate.SetResult();
            await Within(install);
            await Turn(wait);
        }
        else
        {
            await service.SetAutomaticAsync(false);
            await service.SetTestsAsync(false);
            await service.SetAutomaticAsync(true);
        }

        await Within(service.WhenIdle);
        Assert.Equal([true, false], _updater.Finds);
        Assert.Null(service.Ready);
    }

    [Fact]
    public async Task A_start_after_a_look_does_not_bring_back_an_older_state()
    {
        Stored(s => s with { UpdateTried = Text(Next) });
        _updater.Offered = FakeUpdater.Offer(Later);
        var service = Service();
        await service.CheckNowAsync();

        service.Start();

        Assert.Equal(new UpdateState(UpdatePhase.Ready, Later), service.State);
    }

    [Fact]
    public async Task A_file_held_at_start_does_not_cost_the_look_that_is_due()
    {
        // Due at start, not for a day after that.
        Stored(s => s with { LastUpdateLook = HoursAgo(13) });
        _updater.ReadyFails = new UpdateException(UpdateProblem.Disk);
        var (_, wait) = await Started();
        wait = await Turn(wait);
        Assert.Empty(_updater.Finds);

        _updater.ReadyFails = null;
        await Turn(wait);

        Assert.Single(_updater.Finds);
    }

    [Fact]
    public async Task Closing_does_not_cancel_under_the_lock()
    {
        UpdateService? service = null;
        bool? answered = null;
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service = new UpdateService(_updater, Store, _clock, ImmediateUiDispatcher.Instance, (_, ct) =>
        {
            var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // What runs on a cancel may ask the service from another thread.
            ct.Register(() =>
            {
                answered = Task.Run(() => service!.State).Wait(TimeSpan.FromSeconds(5));
                end.TrySetCanceled(ct);
            });
            waiting.TrySetResult();
            return end.Task;
        });
        _services.Add(service);
        service.Start();
        await Within(waiting.Task);

        await Within(service.DisposeAsync().AsTask());

        Assert.True(answered);
    }

    [Fact]
    public async Task A_problem_right_after_closing_does_not_fault_the_loop()
    {
        _updater.ReadyGate = new();
        _updater.ReadyFails = new UpdateException(UpdateProblem.Disk);
        var service = Service();
        service.Start();
        await Within(_updater.Asking.Task);
        await service.DisposeAsync();

        _updater.ReadyGate.SetResult();

        await Within(service.Loop);
    }

    [Fact]
    public async Task A_switch_that_cannot_be_written_goes_back()
    {
        var service = Service();
        // Where the store writes first.
        Directory.CreateDirectory(SettingsFile + ".tmp");

        await Assert.ThrowsAnyAsync<Exception>(() => service.SetAutomaticAsync(false));
        await Assert.ThrowsAnyAsync<Exception>(() => service.SetTestsAsync(true));

        Assert.True(service.Automatic);
        Assert.False(service.Tests);
        Assert.Empty(_updater.Finds);
    }

    [Fact]
    public async Task A_version_that_was_not_installed_is_told_and_not_tried_at_every_close()
    {
        Stored(s => s with { UpdateTried = Text(Next) });
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.Offered = FakeUpdater.Offer(Next);
        var (service, wait) = await Started();
        var failed = new UpdateState(UpdatePhase.Failed, Next, Problem: UpdateProblem.NotInstalled);
        Assert.Equal(failed, service.State);
        Assert.False(await ClosingInstalls(service));

        await Turn(wait);
        Assert.Equal(failed, service.State);
        Assert.False(await ClosingInstalls(service));
        Assert.Equal(Text(Next), Store.Load().UpdateTried);

        // Restart now still tries it.
        Assert.Null(await service.InstallAsync(restart: true, TestContext.Current.CancellationToken));
        Assert.Single(_updater.Installed);
    }

    [Fact]
    public async Task A_newer_version_than_the_one_tried_installs_on_close_again()
    {
        Stored(s => s with { UpdateTried = Text(Next) });
        _updater.Offered = FakeUpdater.Offer(Later);
        var (service, wait) = await Started();
        Assert.Equal(new UpdateState(UpdatePhase.Failed, Next, Problem: UpdateProblem.NotInstalled), service.State);

        await Turn(wait);

        Assert.Equal(new UpdateState(UpdatePhase.Ready, Later), service.State);
        Assert.True(await ClosingInstalls(service));
    }

    [Fact]
    public async Task A_version_that_was_installed_is_forgotten()
    {
        Stored(s => s with { UpdateTried = AppVersion.Text });

        var (service, _) = await Started();

        Assert.Equal(new UpdateState(UpdatePhase.Idle), service.State);
        await Within(service.DisposeAsync().AsTask());
        Assert.Null(Store.Load().UpdateTried);
    }

    [Theory]
    [InlineData(true, true, false, false, true)]
    [InlineData(false, true, false, false, false)]
    [InlineData(true, false, false, false, false)]
    [InlineData(true, true, true, false, false)]
    [InlineData(true, true, false, true, false)]
    public async Task What_installs_on_close(bool automatic, bool ready, bool other, bool tried, bool installs)
    {
        Stored(s => s with { GetUpdates = automatic, UpdateTried = tried ? Text(Next) : null });
        if (ready) _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.OtherCopy = other;
        var (service, _) = await Started();

        // The window waits whenever something is downloaded and updates are on: the rest is asked then.
        Assert.Equal(automatic && ready, service.MayInstallOnClose);
        Assert.Equal(installs, await ClosingInstalls(service));
        Assert.Equal(other, service.OtherCopyRuns());
    }

    [Fact]
    public async Task Installing_notes_the_version_first_and_nothing_runs_after_it()
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        var (service, wait) = await Started();
        string? noted = null;
        _updater.Installing = () => noted = Store.Load().UpdateTried;

        Assert.Null(await service.InstallAsync(restart: false, TestContext.Current.CancellationToken));

        Assert.Equal([(FakeUpdater.Ready(Next), false)], _updater.Installed);
        Assert.Equal(Text(Next), noted);
        Assert.Equal(Text(Next), Store.Load().UpdateTried);
        var asked = _updater.Asked;
        await service.CheckNowAsync();
        await Turn(wait);
        Assert.Null(await service.InstallAsync(restart: false, TestContext.Current.CancellationToken));
        Assert.Empty(_updater.Finds);
        Assert.Equal(asked, _updater.Asked);
        Assert.Single(_updater.Installed);
    }

    [Fact]
    public async Task Installing_during_a_download_cancels_it_and_installs_what_is_ready()
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.Offered = FakeUpdater.Offer(Later);
        _updater.DownloadGate = new();
        var service = Service();
        var check = service.CheckNowAsync();
        await Within(_updater.Downloading.Task);
        var asked = _updater.Asked;

        var first = service.InstallAsync(restart: true, TestContext.Current.CancellationToken);
        var second = service.InstallAsync(restart: true, TestContext.Current.CancellationToken);

        await Within(check);
        Assert.Null(await first);
        Assert.Null(await second);
        Assert.Equal([(FakeUpdater.Ready(Next), true)], _updater.Installed);
        Assert.Equal(asked + 1, _updater.Asked);
    }

    [Fact]
    public async Task Installing_with_nothing_ready_says_so()
    {
        var service = Service();

        Assert.Equal(UpdateProblem.Damaged, await service.InstallAsync(restart: true, TestContext.Current.CancellationToken));

        Assert.Empty(_updater.Installed);
        Assert.Null(Store.Load().UpdateTried);
    }

    [Fact]
    public async Task Without_the_note_nothing_is_installed()
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        var (service, _) = await Started();
        Directory.CreateDirectory(SettingsFile + ".tmp");

        Assert.Equal(UpdateProblem.Disk, await service.InstallAsync(restart: true, TestContext.Current.CancellationToken));

        Assert.Empty(_updater.Installed);
    }

    [Fact]
    public async Task A_package_that_is_damaged_at_install_is_no_longer_shown()
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        var (service, _) = await Started();
        _updater.InstallFails = new UpdateException(UpdateProblem.Damaged);
        _updater.OnDisk = null;

        Assert.Equal(UpdateProblem.Damaged, await service.InstallAsync(restart: true, TestContext.Current.CancellationToken));

        Assert.Null(service.Ready);
        Assert.Equal(new UpdateState(UpdatePhase.Idle), service.State);
        // And looking works again.
        await service.CheckNowAsync();
        Assert.Single(_updater.Finds);
    }

    [Fact]
    public async Task Installing_never_throws()
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.InstallFails = new InvalidOperationException("a bug");
        var service = Service();

        Assert.Equal(UpdateProblem.NotInstalled, await service.InstallAsync(restart: true, TestContext.Current.CancellationToken));

        _updater.InstallFails = null;
        Assert.Null(await service.InstallAsync(restart: true, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("look")]
    [InlineData("note")]
    [InlineData("updater")]
    public async Task A_cancelled_install_starts_nothing_and_leaves_no_mark(string during)
    {
        Stored(s => s with { UpdateTried = Text(AppVersion.Current) });
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.Offered = FakeUpdater.Offer(Later);
        if (during == "look")
        {
            // A download that does not listen: the install still has to come back.
            _updater.DownloadGate = new();
            _updater.Deaf = true;
        }
        else if (during == "updater")
        {
            _updater.InstallGate = new();
        }

        var store = Store;
        var service = Service(store: store);
        Task check = Task.CompletedTask;
        if (during == "look")
        {
            check = service.CheckNowAsync();
            await Within(_updater.Downloading.Task);
        }

        using var cancel = new CancellationTokenSource();
        var held = during == "note" ? new HeldStore(store) : null;
        var install = service.InstallAsync(restart: true, cancel.Token);
        if (during == "updater") await Within(_updater.InstallBegun.Task);
        if (held is not null) await Within(_updater.Asking.Task);
        cancel.Cancel();
        if (held is not null)
        {
            await held.LetGo();
            held.Dispose();
        }

        // Not started; who cancelled knows why from the token.
        Assert.Equal(UpdateProblem.NotInstalled, await install.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        Assert.Empty(_updater.Installed);
        Assert.Equal(Text(AppVersion.Current), Store.Load().UpdateTried);
        _updater.DownloadGate?.TrySetResult();
        await Within(check);
    }

    [Fact]
    public async Task An_install_that_finds_Curio_in_use_leaves_no_mark()
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.InstallFails = new UpdateException(UpdateProblem.InUse);
        var service = Service();

        Assert.Equal(UpdateProblem.InUse, await service.InstallAsync(restart: false, TestContext.Current.CancellationToken));

        Assert.Null(Store.Load().UpdateTried);
        Assert.Equal(new UpdateState(UpdatePhase.Ready, Next), service.State);
    }

    [Fact]
    public async Task Closing_does_not_wait_for_a_download()
    {
        _updater.Offered = FakeUpdater.Offer(Next);
        _updater.DownloadGate = new();
        // Not even for one that does not listen to the cancel.
        _updater.Deaf = true;
        var (service, wait) = await Started();
        wait.SetResult();
        await Within(_updater.Downloading.Task);
        Assert.False(service.MayInstallOnClose);

        await Within(service.DisposeAsync().AsTask());

        _updater.DownloadGate.SetResult();
        await Within(service.WhenIdle);
    }

    [Fact]
    public async Task Changed_comes_on_the_ui_thread_with_the_last_state()
    {
        _updater.Offered = FakeUpdater.Offer(Next);
        var ui = new QueuedUiDispatcher();
        var service = Service(ui);
        var seen = new List<UpdateState>();
        service.Changed += () => seen.Add(service.State);

        await service.CheckNowAsync();

        Assert.Empty(seen);
        ui.RunAll();
        Assert.NotEmpty(seen);
        Assert.All(seen, state => Assert.Equal(new UpdateState(UpdatePhase.Ready, Next), state));
    }

    [Fact]
    public async Task A_copy_that_was_not_installed_never_looks()
    {
        _updater.IsInstalled = false;
        _updater.OnDisk = FakeUpdater.Ready(Next);
        Stored(s => s with { UpdateTried = AppVersion.Text });
        var service = Service();

        service.Start();
        await service.CheckNowAsync();
        await service.SetTestsAsync(true);
        await service.SetAutomaticAsync(true);
        await Within(service.WhenIdle);

        Assert.Equal(new UpdateState(UpdatePhase.NotInstalled), service.State);
        Assert.Null(service.Ready);
        Assert.False(service.MayInstallOnClose);
        Assert.Equal(UpdateProblem.NotInstalled, await service.InstallAsync(restart: true, TestContext.Current.CancellationToken));
        Assert.Empty(_updater.Finds);
        Assert.Equal(0, _updater.Asked);
        Assert.Equal(AppVersion.Text, Store.Load().UpdateTried);
    }

    [Fact]
    public async Task Waiting_for_the_update_program_asks_every_half_second()
    {
        _updater.UpdateRunsAnswers.Enqueue(true);
        _updater.UpdateRunsAnswers.Enqueue(true);
        var service = Service();

        var waiting = service.WaitForUpdateAsync(TestContext.Current.CancellationToken);
        for (var i = 0; i < 2; i++)
        {
            var (span, end) = await _delay.NextAsync();
            Assert.Equal(TimeSpan.FromMilliseconds(500), span);
            end.SetResult();
        }

        await Within(waiting);
    }

    [Fact]
    public async Task The_hourly_turn_reads_the_settings_and_the_disk_again()
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.Offered = FakeUpdater.Offer(Next);
        var (service, wait) = await Started();
        wait = await Turn(wait);
        var looks = _updater.Finds.Count;

        // Another window: off, and the download is gone.
        Stored(s => s with { GetUpdates = false, GetTestVersions = true });
        _updater.OnDisk = null;
        _clock.Advance(TimeSpan.FromDays(2));
        await Turn(wait);

        Assert.False(service.Automatic);
        Assert.True(service.Tests);
        Assert.Null(service.Ready);
        Assert.Equal(looks, _updater.Finds.Count);
    }

    [Fact]
    public async Task A_setting_clicked_while_the_settings_are_read_is_not_undone()
    {
        var store = Store;
        var service = Service(store: store);
        using var held = new HeldStore(store);
        // Reads the old value: the click is written after it.
        var read = service.ReadSettingsAsync();
        var click = service.SetAutomaticAsync(false);
        var seen = new List<bool>();
        service.Changed += () => seen.Add(service.Automatic);

        await held.LetGo();
        await Within(Task.WhenAll(read, click));

        Assert.False(service.Automatic);
        Assert.DoesNotContain(true, seen);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("tried")]
    [InlineData("gone")]
    [InlineData("unreadable settings")]
    [InlineData("update program runs")]
    public async Task Closing_asks_again_and_installs_nothing(string why)
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        var store = new AppSettingsStore(SettingsFile) { Wait = _ => { } };
        var service = Service(store: store);
        await service.CheckReadyAsync();
        // What another window did since.
        if (why == "off") Stored(s => s with { GetUpdates = false });
        if (why == "tried") Stored(s => s with { UpdateTried = Text(Next) });
        if (why == "gone") _updater.OnDisk = null;
        if (why == "unreadable settings") Directory.CreateDirectory(SettingsFile);
        if (why == "update program runs") _updater.UpdateRunning = true;

        Assert.NotNull(await service.InstallAsync(restart: false, TestContext.Current.CancellationToken));

        Assert.Empty(_updater.Installed);
        // No note of this window: the one that is there stays.
        if (why != "unreadable settings") Assert.Equal(why == "tried" ? Text(Next) : null, Store.Load().UpdateTried);
    }

    [Theory]
    [InlineData(UpdateProblem.DiskFull)]
    [InlineData(UpdateProblem.Disk)]
    [InlineData(UpdateProblem.Damaged)]
    [InlineData(UpdateProblem.NotSigned)]
    [InlineData(UpdateProblem.Unreadable)]
    public async Task A_lasting_fault_is_tried_again_only_after_a_day(UpdateProblem problem)
    {
        _updater.Offered = FakeUpdater.Offer(Next);
        _updater.DownloadFails = new UpdateException(problem);
        var (_, wait) = await Started();
        wait = await Turn(wait);
        Assert.Equal(1, _updater.Downloads);

        _clock.Advance(TimeSpan.FromHours(23));
        wait = await Turn(wait);
        Assert.Equal(1, _updater.Downloads);

        _clock.Advance(TimeSpan.FromHours(1));
        await Turn(wait);
        Assert.Equal(2, _updater.Downloads);
    }

    [Theory]
    [InlineData(UpdateProblem.Offline)]
    [InlineData(UpdateProblem.Limit)]
    [InlineData(UpdateProblem.Server)]
    [InlineData(UpdateProblem.InUse)]
    public async Task A_passing_fault_is_tried_again_after_an_hour(UpdateProblem problem)
    {
        _updater.Offered = FakeUpdater.Offer(Next);
        _updater.DownloadFails = new UpdateException(problem);
        var (_, wait) = await Started();
        wait = await Turn(wait);

        _clock.Advance(TimeSpan.FromHours(1));
        await Turn(wait);

        Assert.Equal(2, _updater.Downloads);
    }

    [Fact]
    public async Task Check_now_tries_at_once_after_a_lasting_fault()
    {
        _updater.Offered = FakeUpdater.Offer(Next);
        _updater.DownloadFails = new UpdateException(UpdateProblem.DiskFull);
        var service = Service();
        await service.CheckNowAsync();

        await service.CheckNowAsync();

        Assert.Equal(2, _updater.Downloads);
    }

    [Fact]
    public async Task Nothing_is_said_or_asked_until_the_update_program_has_ended()
    {
        Stored(s => s with { UpdateTried = Text(Next) });
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.UpdateRunning = true;
        var service = Service();
        var said = new List<UpdateState>();
        service.Changed += () => said.Add(service.State);

        service.Start();
        var (span, wait) = await _delay.NextAsync();

        Assert.Equal(TimeSpan.FromMilliseconds(500), span);
        Assert.Equal(new UpdateState(UpdatePhase.Idle), service.State);
        Assert.Empty(said);
        Assert.Equal(0, _updater.Asked);
        Assert.Equal(Text(Next), Store.Load().UpdateTried);

        _updater.UpdateRunning = false;
        wait.SetResult();
        (span, _) = await _delay.NextAsync();

        Assert.Equal(TimeSpan.FromSeconds(30), span);
        Assert.Equal(1, _updater.Asked);
        Assert.Equal(new UpdateState(UpdatePhase.Failed, Next, Problem: UpdateProblem.NotInstalled), service.State);
    }

    [Fact]
    public async Task A_look_asked_for_while_the_update_program_runs_waits_for_it()
    {
        _updater.UpdateRunning = true;
        var service = Service();

        var check = service.CheckNowAsync();
        var (_, wait) = await _delay.NextAsync();
        Assert.Equal(0, _updater.Asked);
        Assert.Empty(_updater.Finds);

        _updater.UpdateRunning = false;
        wait.SetResult();
        await Within(check);
        Assert.Single(_updater.Finds);
    }

    [Theory]
    [InlineData("gone", false)]
    [InlineData("corrupt", false)]
    [InlineData("gone", true)]
    [InlineData("corrupt", true)]
    public async Task Updates_stay_off_when_the_settings_file_is_gone_or_corrupt(string how, bool lookedMeanwhile)
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.Offered = FakeUpdater.Offer(Next);
        var service = Service(store: new AppSettingsStore(SettingsFile) { Wait = _ => { } });
        await service.SetAutomaticAsync(false);
        await service.CheckReadyAsync();
        if (how == "gone") File.Delete(SettingsFile);
        else File.WriteAllText(SettingsFile, "{ \"GetUpd");
        // A look writes when it was: that must not bring back a file that says on.
        if (lookedMeanwhile) await service.CheckNowAsync();

        Assert.NotNull(await service.InstallAsync(restart: false, TestContext.Current.CancellationToken));

        Assert.Empty(_updater.Installed);
        Assert.False(service.Automatic);
    }

    [Fact]
    public async Task A_ready_version_installs_on_close_when_there_never_was_a_settings_file()
    {
        _updater.OnDisk = FakeUpdater.Ready(Next);
        var service = Service(store: new AppSettingsStore(SettingsFile) { Wait = _ => { } });
        await service.CheckReadyAsync();

        Assert.True(await ClosingInstalls(service));
    }

    [Fact]
    public async Task A_click_during_a_read_wins_only_for_what_was_clicked()
    {
        var store = Store;
        var service = Service(store: store);
        Stored(s => s with { GetUpdates = false });
        using var held = new HeldStore(store);
        var read = service.ReadSettingsAsync();
        var click = service.SetTestsAsync(true);

        await held.LetGo();
        await Within(Task.WhenAll(read, click));

        Assert.False(service.Automatic);
        Assert.True(service.Tests);
    }

    [Fact]
    public async Task A_tried_version_is_judged_in_a_later_turn_when_the_first_wait_failed()
    {
        // Nothing on disk and no look due: only the judging can say it.
        Stored(s => s with { UpdateTried = Text(Next), LastUpdateLook = HoursAgo(1) });
        Marked(test: false);
        _updater.UpdateRunsFails = new InvalidOperationException("no process list");
        var (service, wait) = await Started();

        _updater.UpdateRunsFails = null;
        await Turn(wait);

        Assert.Equal(new UpdateState(UpdatePhase.Failed, Next, Problem: UpdateProblem.NotInstalled), service.State);
    }

    [Fact]
    public async Task Check_now_reads_the_settings_first()
    {
        var service = Service();
        // Another window.
        Stored(s => s with { GetTestVersions = true });

        await service.CheckNowAsync();

        Assert.Equal([true], _updater.Finds);
    }

    // A test version runs, and GitHub offers a newer one of them.
    private void RunningATestVersion()
    {
        _updater.InstalledIsTest = true;
        _updater.OfferedToTesters = FakeUpdater.Offer(Next, test: true);
    }

    private void Marked(bool test, string? version = null) =>
        Stored(s => s with { UpdateMarkSeenFor = version ?? AppVersion.Text, UpdateMarkIsTest = test });

    [Fact]
    public async Task The_mark_is_stored_and_no_choice_is_made()
    {
        RunningATestVersion();
        _updater.DownloadGate = new();
        var service = Service();
        Assert.False(service.Tests);
        var told = false;
        service.Changed += () => told |= service.Tests;

        var check = service.CheckNowAsync();
        await Within(_updater.Downloading.Task);

        // Before the download.
        var stored = Store.Load();
        Assert.Equal((AppVersion.Text, true, null), (stored.UpdateMarkSeenFor, stored.UpdateMarkIsTest, stored.GetTestVersions));
        Assert.True(service.Tests);
        Assert.True(told);
        _updater.DownloadGate.SetResult();
        await Within(check);
        Assert.Equal(FakeUpdater.Ready(Next), service.Ready);
        Assert.Equal([null], _updater.Finds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_mark_is_stored_also_when_there_is_a_choice(bool choice)
    {
        RunningATestVersion();
        Stored(s => s with { GetTestVersions = choice });
        var service = Service();

        await service.CheckNowAsync();

        var stored = Store.Load();
        Assert.Equal((AppVersion.Text, true, choice), (stored.UpdateMarkSeenFor, stored.UpdateMarkIsTest, stored.GetTestVersions));
        Assert.Equal(choice, service.Tests);
    }

    [Fact]
    public async Task A_mark_of_another_version_does_not_count()
    {
        Marked(test: true, version: "0.0.1");
        _updater.OfferedToTesters = FakeUpdater.Offer(Next, test: true);
        var service = Service();
        Assert.False(service.Tests);

        await service.CheckNowAsync();

        Assert.Equal([false], _updater.Known);
        Assert.Null(service.Ready);
    }

    [Fact]
    public async Task A_stored_mark_counts_when_the_release_is_not_listed()
    {
        Marked(test: true);
        _updater.OfferedToTesters = FakeUpdater.Offer(Next, test: true);
        var service = Service();
        Assert.True(service.Tests);

        await service.CheckNowAsync();

        Assert.Equal([true], _updater.Known);
        Assert.Equal(FakeUpdater.Ready(Next), service.Ready);
        Assert.True(Store.Load().UpdateMarkIsTest);
    }

    [Theory]
    [InlineData("0.0.1", null, true)]
    [InlineData(null, null, true)]
    [InlineData(null, false, false)]
    [InlineData(null, true, false)]
    [InlineData("", null, false)]
    public async Task The_mark_is_asked_for_after_an_update_also_when_a_look_is_not_due(string? markFor, bool? choice, bool looks)
    {
        // "": the mark of the running version is known.
        Stored(s => s with
        {
            LastUpdateLook = HoursAgo(1),
            UpdateMarkSeenFor = markFor == "" ? AppVersion.Text : markFor,
            GetTestVersions = choice,
        });
        var (_, wait) = await Started();

        wait = await Turn(wait);

        Assert.Equal(looks ? 1 : 0, _updater.Finds.Count);

        // Only at start: a version that is not listed is not asked for every hour.
        _clock.Advance(TimeSpan.FromHours(1));
        await Turn(wait);

        Assert.Equal(looks ? 1 : 0, _updater.Finds.Count);
    }

    [Fact]
    public async Task A_mark_that_was_removed_ends_the_test_versions()
    {
        Marked(test: true);
        _updater.OnDisk = FakeUpdater.Ready(Next);
        _updater.InstalledIsTest = false;
        _updater.OfferedToTesters = FakeUpdater.Offer(Next, test: true);
        var service = Service();

        await service.CheckNowAsync();

        Assert.Equal([true], _updater.Known);
        Assert.False(service.Tests);
        Assert.False(Store.Load().UpdateMarkIsTest);
        Assert.Null(Store.Load().GetTestVersions);
        // The test version that was downloaded is not offered any more.
        Assert.Null(service.Ready);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unticked_stays_unticked_on_a_test_version(bool duringTheLook)
    {
        RunningATestVersion();
        var service = Service();
        if (duringTheLook)
        {
            _updater.DownloadGate = new();
            var check = service.CheckNowAsync();
            await Within(_updater.Downloading.Task);
            await service.SetTestsAsync(false);
            _updater.DownloadGate.SetResult();
            await Within(check);
        }
        else
        {
            await service.CheckNowAsync();
            await service.SetTestsAsync(false);
        }

        await Within(service.WhenIdle);
        await service.CheckNowAsync();

        Assert.Equal([null, false, false], _updater.Finds);
        Assert.False(service.Tests);
        Assert.False(Store.Load().GetTestVersions);
        Assert.Null(service.Ready);
    }

    // RAZUMNO, 2026-12-28: unticked by mistake and ticked again must not lead past the finished version.
    [Fact]
    public async Task Ticked_again_on_a_test_version_it_ends_with_the_finished_one()
    {
        RunningATestVersion();
        var service = Service();
        await service.CheckNowAsync();
        await service.SetTestsAsync(false);
        await Within(service.WhenIdle);

        await service.SetTestsAsync(true);
        await Within(service.WhenIdle);

        Assert.Equal([null, false, null], _updater.Finds);
        Assert.Null(Store.Load().GetTestVersions);
        Assert.True(service.Tests);
        Assert.Equal(FakeUpdater.Ready(Next), service.Ready);
    }

    // As after an update with a stored choice: test versions, and the mark of the running one is not known yet.
    private UpdateService ChosenBeforeAnUpdate()
    {
        Stored(s => s with { GetTestVersions = true });
        Marked(test: true, version: "0.0.1");
        _updater.FindGate = new();
        return Service();
    }

    [Fact]
    public async Task Ticked_again_before_the_answer_on_a_test_version_it_ends_with_the_finished_one()
    {
        RunningATestVersion();
        var service = ChosenBeforeAnUpdate();
        await service.SetTestsAsync(false);
        await Within(_updater.Finding.Task);

        await service.SetTestsAsync(true);
        _updater.FindGate!.SetResult();
        await Within(service.WhenIdle);

        Assert.Null(Store.Load().GetTestVersions);
        Assert.True(service.Tests);
        Assert.True(service.Snapshot().TestsByVersion);
        Assert.Null(_updater.Finds[^1]);
        Assert.Equal(FakeUpdater.Ready(Next), service.Ready);
    }

    [Theory]
    [InlineData(false)]    // the held answer was asked for with test versions off
    [InlineData(true)]     // and here for every test version: it leads past the finished one
    public async Task Ticked_again_before_the_answer_nothing_past_the_finished_version_is_downloaded(bool askedBefore)
    {
        _updater.InstalledIsTest = true;
        _updater.Offered = FakeUpdater.Offer(Next);
        _updater.OfferedToTesters = FakeUpdater.Offer(Later, test: true);
        var service = ChosenBeforeAnUpdate();
        if (askedBefore)
        {
            _ = service.CheckNowAsync();
            await Within(_updater.Finding.Task);
        }

        await service.SetTestsAsync(false);
        await Within(_updater.Finding.Task);
        await service.SetTestsAsync(true);
        _updater.FindGate!.SetResult();
        await Within(service.WhenIdle);

        Assert.Equal(askedBefore, _updater.Finds[0] is true);
        Assert.Null(Store.Load().GetTestVersions);
        Assert.Equal(FakeUpdater.Ready(Next), service.Ready);
        Assert.Equal(1, _updater.Downloads);
    }

    [Fact]
    public async Task Ticked_again_before_the_answer_on_a_finished_version_the_choice_stays()
    {
        _updater.InstalledIsTest = false;
        var service = ChosenBeforeAnUpdate();
        await service.SetTestsAsync(false);
        await Within(_updater.Finding.Task);

        await service.SetTestsAsync(true);
        _updater.FindGate!.SetResult();
        await Within(service.WhenIdle);

        Assert.True(Store.Load().GetTestVersions);
        Assert.True(service.Tests);
    }

    [Fact]
    public async Task Ticked_and_unticked_before_the_answer_it_stays_unticked()
    {
        RunningATestVersion();
        var service = ChosenBeforeAnUpdate();
        await service.SetTestsAsync(true);
        await Within(_updater.Finding.Task);

        await service.SetTestsAsync(false);
        _updater.FindGate!.SetResult();
        await Within(service.WhenIdle);

        Assert.False(Store.Load().GetTestVersions);
        Assert.False(service.Tests);
    }

    [Fact]
    public async Task Ticked_while_GitHub_cannot_be_reached_the_later_answer_decides()
    {
        RunningATestVersion();
        _updater.FindFails = new UpdateException(UpdateProblem.Offline);
        var service = Service();
        await service.SetTestsAsync(true);
        await Within(service.WhenIdle);

        _updater.FindFails = null;
        await Within(service.CheckNowAsync());

        Assert.Null(Store.Load().GetTestVersions);
        Assert.True(service.Tests);
    }

    [Theory]
    [InlineData(true)]     // a finished version runs
    [InlineData(false)]    // its mark was never seen
    public async Task Ticked_on_any_other_version_it_brings_every_test_version(bool seen)
    {
        if (seen) Marked(test: false);
        var service = Service();

        await service.SetTestsAsync(true);

        Assert.True(Store.Load().GetTestVersions);
        Assert.True(service.Tests);
    }

    // The choice was made on the finished version before: it stays when a test version runs, until somebody clicks there.
    [Fact]
    public async Task A_choice_made_on_a_finished_version_stays_on_the_test_version_after_it()
    {
        RunningATestVersion();
        Stored(s => s with { GetTestVersions = true });
        var service = Service();

        await service.CheckNowAsync();

        Assert.Equal([true], _updater.Finds);
        Assert.True(Store.Load().GetTestVersions);
    }

    [Fact]
    public async Task A_click_before_the_answer_is_not_overruled_by_it()
    {
        RunningATestVersion();
        _updater.FindGate = new();
        var service = Service();
        var check = service.CheckNowAsync();
        await Within(_updater.Finding.Task);

        await service.SetTestsAsync(false);
        _updater.FindGate.SetResult();
        await Within(check);
        await Within(service.WhenIdle);

        Assert.Equal([null, false], _updater.Finds);
        Assert.False(service.Tests);
        Assert.False(Store.Load().GetTestVersions);
        Assert.Null(service.Ready);
    }

    [Fact]
    public async Task A_downloaded_test_version_gives_way_to_the_finished_one()
    {
        _updater.InstalledIsTest = true;
        _updater.OfferedToTesters = FakeUpdater.Offer(Later, test: true);
        var service = Service();
        await service.CheckNowAsync();
        Assert.Equal(FakeUpdater.Ready(Later), service.Ready);

        // A finished version is out, older than the test version that lies ready.
        _updater.OfferedToTesters = null;
        _updater.Offered = FakeUpdater.Offer(Next);
        await service.CheckNowAsync();

        Assert.Equal(FakeUpdater.Ready(Next), service.Ready);
        Assert.Equal(new UpdateState(UpdatePhase.Ready, Next), service.State);
    }

    [Fact]
    public async Task A_mark_that_cannot_be_written_counts_for_this_run()
    {
        RunningATestVersion();
        // Where the store writes first.
        Directory.CreateDirectory(SettingsFile + ".tmp");
        var service = Service();

        await service.CheckNowAsync();
        await service.ReadSettingsAsync();

        Assert.Equal(new UpdateState(UpdatePhase.Ready, Next), service.State);
        Assert.True(service.Tests);

        // The next answer writes it.
        Directory.Delete(SettingsFile + ".tmp");
        await service.CheckNowAsync();

        Assert.True(Store.Load().UpdateMarkIsTest);
        Assert.Equal(AppVersion.Text, Store.Load().UpdateMarkSeenFor);
    }

    // The close as the window does it: the quick check, then the rest off the UI thread.
    private async Task<bool> ClosingInstalls(UpdateService service)
    {
        var before = _updater.Installed.Count;
        if (service.MayInstallOnClose) await new UpdateOnClose(service).RunAsync(restart: false);
        return _updater.Installed.Count > before;
    }

    private static string Text(Version version) => Curio.Core.Updates.ReleaseVersion.Text(version);

    // Keeps the store busy, so that the writes of the service wait until it is let go.
    private sealed class HeldStore : IDisposable
    {
        private readonly ManualResetEventSlim _letGo = new();
        private readonly Task _holding;

        public HeldStore(AppSettingsStore store)
        {
            using var held = new ManualResetEventSlim();
            _holding = Task.Factory.StartNew(() =>
            {
                try
                {
                    store.Update(_ =>
                    {
                        held.Set();
                        _letGo.Wait(TimeSpan.FromSeconds(30));
                        // Holds, and saves nothing.
                        throw new OperationCanceledException();
                    });
                }
                catch (OperationCanceledException)
                {
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert.True(held.Wait(TimeSpan.FromSeconds(20)));
        }

        public Task LetGo()
        {
            _letGo.Set();
            return _holding;
        }

        public void Dispose()
        {
            _letGo.Set();
            _holding.Wait(TimeSpan.FromSeconds(30));
            _letGo.Dispose();
        }
    }
}
