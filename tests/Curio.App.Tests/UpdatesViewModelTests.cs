using System.Globalization;
using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Library;
using Curio.Data.Tests;
using Curio.Online.Updates;
using Xunit;

namespace Curio.App.Tests;

/// <summary>What Settings and the start page say and do about updates (MU spec §7.2).</summary>
public class UpdatesViewModelTests
{
    private static readonly Version Next = new(7, 2, 0);

    private static string F(string format, params object[] values) => string.Format(CultureInfo.CurrentCulture, format, values);

    public static TheoryData<UpdateState, string> States => new()
    {
        { new(UpdatePhase.NotInstalled), Strings.UpdateNotInstalled },
        { new(UpdatePhase.Idle), Strings.UpdateNever },
        { new(UpdatePhase.Checking), Strings.UpdateChecking },
        { new(UpdatePhase.Downloading, Next, 45), F(Strings.UpdateDownloading, "7.2.0", 45) },
        { new(UpdatePhase.Ready, Next), F(Strings.UpdateReady, "7.2.0") },
        { new(UpdatePhase.Failed, Problem: UpdateProblem.Offline), Strings.UpdateFailedOffline },
        { new(UpdatePhase.Failed, Problem: UpdateProblem.Limit), Strings.UpdateFailedLimit },
        { new(UpdatePhase.Failed, Problem: UpdateProblem.Server), Strings.UpdateFailedServer },
        { new(UpdatePhase.Failed, Problem: UpdateProblem.Unreadable), Strings.UpdateFailedUnreadable },
        { new(UpdatePhase.Failed, Problem: UpdateProblem.NotSigned), Strings.UpdateFailedNotSigned },
        { new(UpdatePhase.Failed, Problem: UpdateProblem.Damaged), Strings.UpdateFailedDamaged },
        { new(UpdatePhase.Failed, Problem: UpdateProblem.DiskFull), Strings.UpdateFailedDiskFull },
        { new(UpdatePhase.Failed, Problem: UpdateProblem.Disk), Strings.UpdateFailedDisk },
        { new(UpdatePhase.Failed, Problem: UpdateProblem.InUse), Strings.UpdateFailedInUse },
        { new(UpdatePhase.Failed, Next, Problem: UpdateProblem.NotInstalled), F(Strings.UpdateFailedInstall, "7.2.0", AppVersion.Text) },
        { new(UpdatePhase.Failed, Problem: UpdateProblem.NotInstalled), Strings.UpdateNotInstalled },
    };

    [AvaloniaTheory]
    [MemberData(nameof(States))]
    public void Each_state_has_its_text(UpdateState state, string text) =>
        Assert.Equal(text, UpdatesViewModel.Text(state, lastLook: null, now: 0));

    [AvaloniaFact]
    public void The_last_look_is_told_in_the_users_format()
    {
        static long Ms(DateTime local) => new DateTimeOffset(local).ToUnixTimeMilliseconds();
        string Said(DateTime at) => UpdatesViewModel.Text(new(UpdatePhase.Idle), Ms(at), Ms(new DateTime(2027, 3, 10, 18, 0, 0)));
        static string Time(DateTime at) => at.ToString("t", CultureInfo.CurrentCulture);

        var today = new DateTime(2027, 3, 10, 14, 5, 0);
        var yesterday = new DateTime(2027, 3, 9, 23, 59, 0);
        var older = new DateTime(2027, 3, 8, 12, 0, 0);

        Assert.Equal(F(Strings.UpdateNone, F(Strings.UpdateTimeToday, Time(today))), Said(today));
        Assert.Equal(F(Strings.UpdateNone, F(Strings.UpdateTimeYesterday, Time(yesterday))), Said(yesterday));
        Assert.Equal(F(Strings.UpdateNone, older.ToString("d", CultureInfo.CurrentCulture)), Said(older));
    }

    [AvaloniaTheory]
    [InlineData(long.MinValue)]
    [InlineData(long.MaxValue)]
    public void A_time_that_makes_no_sense_is_not_told(long last) =>
        Assert.Equal(Strings.UpdateNever, UpdatesViewModel.Text(new(UpdatePhase.Idle), last, 0));

    [AvaloniaFact]
    public async Task A_copy_that_was_not_installed_says_so_and_offers_nothing()
    {
        await using var rig = new UpdateRig(u => u.IsInstalled = false);

        Assert.False(rig.Updates.IsInstalled);
        Assert.False(rig.Updates.CanCheck);
        Assert.False(rig.Updates.CheckCommand.CanExecute(null));
        Assert.False(rig.Updates.CanRestart);
        Assert.Equal(Strings.UpdateNotInstalled, rig.Updates.StateText);
        Assert.Equal(F(Strings.UpdateVersion, AppVersion.Text), rig.Updates.VersionText);
    }

    [AvaloniaFact]
    public async Task The_switches_act_at_once_and_are_not_unsaved_changes()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var updater = new FakeUpdater();
        await using var service = new UpdateService(updater, f.AppSettings, f.Library.Clock, ImmediateUiDispatcher.Instance);
        using var updates = new UpdatesViewModel(service, f.Library.Clock, new FakeToastService(), () => Task.CompletedTask,
            NoWebPages.Instance);
        var vm = new SettingsViewModel(f.Host, f.Ui with { Updates = updates });
        await vm.SettledAsync();
        Assert.Same(updates, vm.Updates);

        updates.Automatic = false;
        await updates.Saving;
        updates.Tests = true;
        await updates.Saving;

        var stored = f.AppSettings.Load();
        Assert.False(stored.GetUpdates);
        Assert.True(stored.GetTestVersions);
        Assert.False(vm.IsDirty);
        await vm.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_switch_that_cannot_be_saved_goes_back()
    {
        // A folder where the file should be: nothing can be written there.
        using var tmp = new TempDir();
        await using var rig = new UpdateRig(settingsFile: tmp.Path);
        var told = new List<string?>();
        rig.Updates.PropertyChanged += (_, e) => told.Add(e.PropertyName);

        rig.Updates.Automatic = false;
        await rig.Updates.Saving;

        Assert.True(rig.Updates.Automatic);
        Assert.Contains(nameof(UpdatesViewModel.Automatic), told);
        Assert.StartsWith(F(Strings.SettingsSaveFailed, ""), rig.Updates.StateText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Restart_now_is_off_while_a_restart_is_being_asked_for()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);
        var asking = new TaskCompletionSource();
        var asked = 0;
        using var updates = new UpdatesViewModel(rig.Service, rig.Library.Clock, new FakeToastService(), () =>
        {
            asked++;
            return asking.Task;
        }, NoWebPages.Instance);

        var first = updates.RestartCommand.ExecuteAsync(null);

        Assert.False(updates.CanRestart);
        Assert.False(updates.RestartCommand.CanExecute(null));
        asking.SetResult();
        await first;
        Assert.True(updates.CanRestart);
        Assert.Equal(1, asked);
    }

    [AvaloniaFact]
    public async Task A_library_that_needs_a_newer_Curio_can_be_updated_from_the_start_page()
    {
        await using var rig = new UpdateRig();
        rig.Shell.OpenForTests = (_, _, _) =>
            Task.FromException<LibraryHost>(new LibraryOpenException(OpenFailure.TooNew, "", null));
        var window = new MainWindow { DataContext = rig.Shell };
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();
        await rig.Shell.OpenLibraryAsync(new HostOpenRequest(rig.Library.Root, false));
        var start = Assert.IsType<StartPageViewModel>(rig.Shell.CurrentPage);
        Assert.Equal(Strings.StartErrorTooNew, start.ErrorText);
        Assert.Same(rig.Updates, start.Updates);

        rig.Updater.Offered = FakeUpdater.Offer(Next);
        await start.Updates!.CheckCommand.ExecuteAsync(null);
        Assert.True(start.Updates.ShowRestart);
        await start.Updates.RestartCommand.ExecuteAsync(null);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        Assert.Equal([(FakeUpdater.Ready(Next), true)], rig.Updater.Installed);
    }
}
