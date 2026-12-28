using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Updates;
using Curio.Data.Library;
using Curio.Data.Tests;
using Curio.Online.Updates;
using Xunit;

namespace Curio.App.Tests;

/// <summary>What Settings and the start page say and do about updates (MU spec §7.2).</summary>
public class UpdatesViewModelTests
{
    // The Updates section of Settings in a shown window.
    private static async Task WithSection(UpdateRig rig, Func<SettingsWindow, Task> test)
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = new SettingsViewModel(f.Host, f.Ui with { Updates = rig.Updates });
        await vm.SettledAsync();
        var window = new SettingsWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Named<ListBox>(window, "SectionList").SelectedIndex = 4;
        Dispatcher.UIThread.RunJobs();
        try
        {
            await test(window);
        }
        finally
        {
            window.Close();
            await vm.CloseAsync();
        }
    }

    private static T Named<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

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
        using var updates = new UpdatesViewModel(service, f.Library.Clock, new FakeToastService(), () => Task.FromResult<string?>(null),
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
    public async Task A_second_press_while_a_restart_is_asked_for_does_nothing()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);
        var asking = new TaskCompletionSource<string?>();
        var asked = 0;
        using var updates = new UpdatesViewModel(rig.Service, rig.Library.Clock, new FakeToastService(), () =>
        {
            asked++;
            return asking.Task;
        }, NoWebPages.Instance);

        var first = updates.RestartCommand.ExecuteAsync(null);

        // Not disabled: the button would lose the keyboard's focus.
        Assert.True(updates.RestartCommand.CanExecute(null));
        await updates.RestartCommand.ExecuteAsync(null);
        asking.SetResult(null);
        await first;
        Assert.Equal(1, asked);
    }

    [AvaloniaFact]
    public async Task The_time_of_the_last_look_is_written_as_the_users_format_has_it()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
        try
        {
            static long Ms(DateTime local) => new DateTimeOffset(local).ToUnixTimeMilliseconds();
            var now = Ms(new DateTime(2027, 3, 10, 18, 0, 0));
            string Said(DateTime at) => UpdatesViewModel.Text(new(UpdatePhase.Idle), Ms(at), now);

            Assert.Equal("Up to date. Last checked today at 14:05.", Said(new DateTime(2027, 3, 10, 14, 5, 0)));
            Assert.Equal("Up to date. Last checked 08.03.2027.", Said(new DateTime(2027, 3, 8, 14, 5, 0)));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }

        await Task.CompletedTask;
    }

    [AvaloniaFact]
    public async Task A_switch_that_cannot_be_saved_is_unchecked_back_in_the_window()
    {
        using var tmp = new TempDir();
        await using var rig = new UpdateRig(settingsFile: tmp.Path);
        await WithSection(rig, async window =>
        {
            var box = Named<CheckBox>(window, "AutomaticBox");
            Assert.True(box.IsChecked);

            box.Focus(NavigationMethod.Tab);
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            await rig.Updates.Saving;
            Dispatcher.UIThread.RunJobs();

            Assert.StartsWith(F(Strings.SettingsSaveFailed, ""), rig.Updates.StateText, StringComparison.Ordinal);
            Assert.True(box.IsChecked, "the box stayed unchecked");
        });
    }

    [AvaloniaFact]
    public async Task The_box_is_ticked_while_a_test_version_runs_and_nobody_chose()
    {
        await using var rig = new UpdateRig();
        await WithSection(rig, async window =>
        {
            var box = Named<CheckBox>(window, "TestsBox");
            var note = Named<TextBlock>(window, "TestsNote");
            Assert.False(box.IsChecked);
            Assert.Equal(Strings.UpdateTestsHint, note.Text);

            rig.Updater.InstalledIsTest = true;
            await rig.CheckAsync();

            Assert.True(box.IsChecked);
            Assert.Equal(Strings.UpdateTestsHintRunning, note.Text);
            Assert.Equal(Strings.UpdateTestsHintRunning, AutomationProperties.GetHelpText(box));
            Assert.Null(rig.Settings.Load().GetTestVersions);
        });
    }

    [AvaloniaFact]
    public async Task Unticking_it_stores_the_choice_and_changes_the_note()
    {
        await using var rig = new UpdateRig(u => u.InstalledIsTest = true);
        await rig.CheckAsync();
        await WithSection(rig, async window =>
        {
            var box = Named<CheckBox>(window, "TestsBox");

            box.IsChecked = false;
            await rig.Updates.Saving;
            Dispatcher.UIThread.RunJobs();

            Assert.False(rig.Settings.Load().GetTestVersions);
            Assert.Equal(Strings.UpdateTestsHint, Named<TextBlock>(window, "TestsNote").Text);

            box.IsChecked = true;
            await rig.Updates.Saving;
            Dispatcher.UIThread.RunJobs();

            // Ticked again on a test version: until the finished one, as if it had never been touched.
            Assert.True(box.IsChecked);
            Assert.Null(rig.Settings.Load().GetTestVersions);
            Assert.Equal(Strings.UpdateTestsHintRunning, Named<TextBlock>(window, "TestsNote").Text);
        });
    }

    // As after an update with a stored choice: unticked and ticked again before the running version's mark is known.
    [AvaloniaFact]
    public async Task Unticked_and_ticked_before_the_answer_the_note_tells_of_the_running_version()
    {
        await using var rig = new UpdateRig(u => u.InstalledIsTest = true, s => s with { GetTestVersions = true });
        rig.Updater.FindGate = new();
        await WithSection(rig, async window =>
        {
            var box = Named<CheckBox>(window, "TestsBox");

            box.IsChecked = false;
            await rig.Updates.Saving;
            await rig.Updater.Finding.Task;
            box.IsChecked = true;
            await rig.Updates.Saving;
            rig.Updater.FindGate.SetResult();
            await rig.Service.WhenIdle;
            Dispatcher.UIThread.RunJobs();

            Assert.True(box.IsChecked);
            Assert.Null(rig.Settings.Load().GetTestVersions);
            Assert.Equal(Strings.UpdateTestsHintRunning, Named<TextBlock>(window, "TestsNote").Text);
        });
    }

    // The mark is known to the service and the view has not heard yet: the box still shows "off", and a tick is one on a
    // test version.
    [AvaloniaFact]
    public async Task A_tick_counts_also_before_the_view_heard_of_the_mark()
    {
        var ui = new HeldDispatcher();
        await using var rig = new UpdateRig(u => u.InstalledIsTest = true, dispatcher: ui);
        await rig.Service.CheckNowAsync();
        Assert.False(rig.Updates.Tests);

        rig.Updates.Tests = true;
        await rig.Updates.Saving;

        Assert.Null(rig.Settings.Load().GetTestVersions);
        Assert.True(rig.Service.Tests);
    }

    private sealed class HeldDispatcher : IUiDispatcher
    {
        public void Post(Action action)
        {
        }
    }

    // The saying beside the buttons stays until the next click or a finished look, and then is gone.
    [AvaloniaFact]
    public async Task A_refusal_stays_through_a_download_and_goes_with_the_finished_look()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);
        rig.Updater.DownloadGate = new();
        rig.Updater.OtherCopy = true;
        await rig.Updates.RestartCommand.ExecuteAsync(null);
        Assert.Equal(Strings.UpdateOtherCopy, rig.Updates.StateText);
        // Beside the button, not behind a window.
        Assert.DoesNotContain(Strings.UpdateOtherCopy, rig.Toasts.Current?.Text ?? "", StringComparison.Ordinal);

        rig.Updater.Offered = FakeUpdater.Offer(new Version(Next.Major, Next.Minor + 1, 0));
        var look = rig.Service.CheckNowAsync();   // not a click here: a look by itself
        await rig.Updater.Downloading.Task;
        rig.Updater.Progress!.Report(40);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Strings.UpdateOtherCopy, rig.Updates.StateText);

        rig.Updater.DownloadGate.SetResult();
        await look;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(F(Strings.UpdateReady, ReleaseVersion.Text(rig.Service.Ready!.Version)), rig.Updates.StateText);
    }

    [AvaloniaFact]
    public async Task A_switch_that_was_not_saved_is_not_said_again_after_a_later_look()
    {
        using var tmp = new TempDir();
        await using var rig = new UpdateRig(settingsFile: tmp.Path);
        rig.Updates.Tests = true;
        await rig.Updates.Saving;
        var said = rig.Updates.StateText;

        await rig.CheckAsync();
        Assert.NotEqual(said, rig.Updates.StateText);
        rig.Updater.FindFails = new UpdateException(UpdateProblem.Offline);
        await rig.CheckAsync();

        Assert.NotEqual(said, rig.Updates.StateText);
    }

    [AvaloniaFact]
    public async Task Restart_now_with_the_download_gone_says_so_until_the_next_look()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);
        rig.Updater.OnDisk = null;

        await rig.Updates.RestartCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(Strings.UpdateGone, rig.Updates.StateText);
        Assert.Null(rig.Toasts.Current);
        rig.Updater.Offered = null;
        await rig.CheckAsync();
        Assert.NotEqual(Strings.UpdateGone, rig.Updates.StateText);
    }

    [Fact]
    public void A_newer_version_that_was_not_downloaded_is_told()
    {
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.UpdateNewer, "9.8.7"),
            UpdatesViewModel.Text(new UpdateState(UpdatePhase.Idle, new Version(9, 8, 7)), 0, 0));
    }

    [AvaloniaFact]
    public async Task Restart_now_while_the_update_program_runs_says_that()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);
        rig.Updater.UpdateRunning = true;

        await rig.Updates.RestartCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("An update is already running, here or in another Curio window. Try again in a moment.", rig.Updates.StateText);
    }

    [AvaloniaFact]
    public async Task A_download_is_announced_once_and_not_for_each_percent()
    {
        await using var rig = new UpdateRig();
        await WithSection(rig, async window =>
        {
            var line = Named<TextBlock>(window, "UpdateStateText");
            var announced = new List<string?>();
            line.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBlock.TextProperty && AutomationProperties.GetLiveSetting(line) == AutomationLiveSetting.Polite)
                {
                    announced.Add(line.Text);
                }
            };
            rig.Updater.DownloadGate = new();
            rig.Updater.Offered = FakeUpdater.Offer(Next);

            var look = rig.Service.CheckNowAsync();
            await rig.Updater.Downloading.Task;
            Dispatcher.UIThread.RunJobs();
            for (var percent = 1; percent <= 100; percent++)
            {
                rig.Updater.Progress!.Report(percent);
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Equal(F(Strings.UpdateDownloading, ReleaseVersion.Text(Next), 100), line.Text);
            rig.Updater.DownloadGate.SetResult();
            await look;
            Dispatcher.UIThread.RunJobs();

            Assert.Single(announced, t => t!.StartsWith("Downloading", StringComparison.Ordinal));
            Assert.Equal(F(Strings.UpdateReady, ReleaseVersion.Text(Next)), announced[^1]);
        });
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
