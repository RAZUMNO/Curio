using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Import;
using Curio.Core.Updates;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

/// <summary>Installing when the window closes or restarts (MU spec §7.3): a real window and library, a fake updater.</summary>
public class ShellUpdateTests
{
    private static readonly Version Next = new(AppVersion.Current.Major, AppVersion.Current.Minor + 1, 0);

    private static string CouldNotInstall => string.Format(
        System.Globalization.CultureInfo.CurrentCulture, Strings.UpdateFailedInstall, ReleaseVersion.Text(Next), AppVersion.Text);

    // A window with a shell whose update service has a version ready, unless told otherwise.
    private sealed class Rig : IAsyncDisposable
    {
        private readonly TempDir _tmp = new();

        private Rig()
        {
            var settings = Settings = new AppSettingsStore(Path.Combine(_tmp.Path, "settings.json"));
            // The service's own short waits pass; the limit of an install is ended by hand.
            Updates = new UpdateService(Updater, settings, Fixture.Clock, UiThreadDispatcher.Instance,
                (span, ct) => span < TimeSpan.FromSeconds(1) ? Task.Delay(5, ct) : Limits.Delay(span, ct));
            Shell = new ShellViewModel(ImmediateUiDispatcher.Instance, Dialogs, settings, Fixture.Platform(), Toasts, updates: Updates);
            Shell.OpenForTests = (r, p, ct) =>
            {
                Opens++;
                return Opening?.Invoke(r, p, ct) ?? LibraryHost.OpenAsync(r, Fixture.Platform(), p, ct, Fixture.Options(Steps));
            };
            Window = new MainWindow { DataContext = Shell };
            Window.Closed += (_, _) =>
            {
                Steps.Record("closed");
                Closed = true;
            };
        }

        public HostFixture Fixture { get; } = new();
        public FakeUpdater Updater { get; } = new();
        public FakeDialogService Dialogs { get; } = new();
        public FakeToastService Toasts { get; } = new();
        public StepLog Steps { get; } = new();
        public UpdateService Updates { get; }
        public ShellViewModel Shell { get; }
        public MainWindow Window { get; }
        public bool Closed { get; private set; }
        public int Opens { get; private set; }
        public AppSettingsStore Settings { get; }
        public HandDelay Limits { get; } = new();

        /// <summary>Takes the place of an open while it gives a task.</summary>
        public Func<HostOpenRequest, IProgress<OpenStage>, CancellationToken, Task<LibraryHost>?>? Opening { get; set; }

        // Ends the wait for the install, and the short one for it to come back after the cancel.
        public async Task LetTheLimitPass()
        {
            var (limit, end) = await Limits.NextAsync();
            Assert.Equal(TimeSpan.FromSeconds(14), limit);
            end.SetResult();
        }

        public async Task LetTheGracePass()
        {
            var (grace, end) = await Limits.NextAsync();
            Assert.Equal(TimeSpan.FromSeconds(1), grace);
            end.SetResult();
        }

        public static async Task<Rig> CreateAsync(bool library = true, bool ready = true)
        {
            var rig = new Rig();
            rig.Window.Show();
            Dispatcher.UIThread.RunJobs();
            if (library) await rig.Shell.OpenLibraryAsync(new HostOpenRequest(rig.Fixture.Root, true));
            if (ready)
            {
                rig.Updater.Offered = FakeUpdater.Offer(Next);
                await rig.Updates.CheckNowAsync();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(FakeUpdater.Ready(Next), rig.Updates.Ready);
            }

            rig.Updater.Installing = () => rig.Steps.Record("install");
            return rig;
        }

        public async ValueTask DisposeAsync()
        {
            Updater.InstallGate?.TrySetResult();
            Updater.UpdateRunning = false;
            Dialogs.ConfirmAnswer = true;
            await WaitUntilAsync(() => !Shell.NeedsCloseConfirmation || Shell.HasLibrary);
            await Shell.CloseLibraryAsync();
            Window.Close();
            await Updates.DisposeAsync();
            Fixture.Dispose();
            _tmp.Dispose();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static async Task SettleAsync()
    {
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
    }

    // What Windows does at shutdown; no public way to say it headlessly.
    private static void ShutDown(Window window)
    {
        var close = typeof(Window).GetMethod("CloseCore", BindingFlags.Instance | BindingFlags.NonPublic)!;
        close.Invoke(window, [WindowCloseReason.OSShutdown, false, false]);
    }

    private static List<string> Ending(Rig rig) =>
        [.. rig.Steps.Steps.Where(s => s is "dispose.library" or "install" or "closed")];

    [AvaloniaFact]
    public async Task Closing_installs_after_the_library_was_let_go()
    {
        await using var rig = await Rig.CreateAsync();

        rig.Window.Close();
        await WaitUntilAsync(() => rig.Closed);

        Assert.Equal(["dispose.library", "install", "closed"], Ending(rig));
        Assert.Equal([(FakeUpdater.Ready(Next), false)], rig.Updater.Installed);
    }

    [AvaloniaFact]
    public async Task Closing_without_a_library_installs_too()
    {
        await using var rig = await Rig.CreateAsync(library: false);
        Assert.False(rig.Shell.NeedsCloseConfirmation);
        rig.Updater.InstallGate = new();

        rig.Window.Close();
        await WaitUntilAsync(() => rig.Updater.InstallBegun.Task.IsCompleted);

        Assert.False(rig.Closed);
        Assert.Equal(Strings.StatusClosing, Assert.IsType<OpeningPageViewModel>(rig.Shell.CurrentPage).StageText);
        rig.Updater.InstallGate.SetResult();
        await WaitUntilAsync(() => rig.Closed);
        Assert.Single(rig.Updater.Installed);
    }

    [AvaloniaFact]
    public async Task Closing_with_another_copy_open_installs_nothing()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Updater.OtherCopy = true;

        rig.Window.Close();
        await WaitUntilAsync(() => rig.Closed);

        Assert.Empty(rig.Updater.Installed);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Windows_shutting_down_installs_nothing_and_is_not_held_up(bool library)
    {
        await using var rig = await Rig.CreateAsync(library);

        ShutDown(rig.Window);
        // With no library there is nothing to wait for at all.
        if (!library) Assert.True(rig.Closed);
        await WaitUntilAsync(() => rig.Closed);

        Assert.Empty(rig.Updater.Installed);
        Assert.False(rig.Shell.HasLibrary);
    }

    [AvaloniaFact]
    public async Task Windows_shutting_down_during_the_install_is_not_held_up()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Updater.InstallGate = new();
        rig.Window.Close();
        await WaitUntilAsync(() => rig.Updater.InstallBegun.Task.IsCompleted);

        ShutDown(rig.Window);

        Assert.True(rig.Closed);
        rig.Updater.InstallGate.SetResult();
        // What the app does at exit.
        await rig.Updates.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.Empty(rig.Updater.Installed);
        Assert.Null(rig.Settings.Load().UpdateTried);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_install_that_never_comes_back_is_given_up_after_the_limit(bool restart)
    {
        await using var rig = await Rig.CreateAsync();
        rig.Updater.InstallGate = new();
        rig.Updater.Deaf = true;

        if (restart) await rig.Shell.RestartToUpdateAsync();
        else rig.Window.Close();
        await WaitUntilAsync(() => rig.Updater.InstallBegun.Task.IsCompleted);
        await rig.LetTheLimitPass();
        await SettleAsync();
        // Cancelled, and given a moment to come back.
        Assert.False(rig.Closed);
        await rig.LetTheGracePass();
        await WaitUntilAsync(() => rig.Closed);

        // It cannot be ruled out that the update program is started, so nothing is opened again.
        Assert.Equal(1, rig.Opens);
        Assert.False(rig.Shell.HasLibrary);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_install_that_comes_back_from_the_limit_reopens_only_for_a_restart(bool restart)
    {
        await using var rig = await Rig.CreateAsync();
        rig.Updater.InstallGate = new();

        if (restart) await rig.Shell.RestartToUpdateAsync();
        else rig.Window.Close();
        await WaitUntilAsync(() => rig.Updater.InstallBegun.Task.IsCompleted);
        await rig.LetTheLimitPass();
        await WaitUntilAsync(() => restart ? rig.Toasts.Shown.Any(t => t.Text == CouldNotInstall) : rig.Closed);

        Assert.Equal(!restart, rig.Closed);
        Assert.Equal(restart, rig.Shell.HasLibrary);
        Assert.Empty(rig.Updater.Installed);
        Assert.Null(rig.Settings.Load().UpdateTried);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_second_click_on_close_during_the_install_gives_it_up(bool deaf)
    {
        await using var rig = await Rig.CreateAsync();
        rig.Updater.InstallGate = new();
        rig.Updater.Deaf = deaf;
        await rig.Shell.RestartToUpdateAsync();
        await WaitUntilAsync(() => rig.Updater.InstallBegun.Task.IsCompleted);

        rig.Window.Close();
        await WaitUntilAsync(() => rig.Closed);

        Assert.Empty(rig.Updater.Installed);
        Assert.Equal(1, rig.Opens);
    }

    [AvaloniaFact]
    public async Task A_close_that_a_dialog_stops_forgets_the_restart()
    {
        await using var rig = await Rig.CreateAsync();
        void Stop(object? sender, WindowClosingEventArgs e) => e.Cancel = true;
        rig.Window.Closing += Stop;

        await rig.Shell.RestartToUpdateAsync();
        rig.Window.Closing -= Stop;
        rig.Window.Close();
        await WaitUntilAsync(() => rig.Closed);

        Assert.Equal([(FakeUpdater.Ready(Next), false)], rig.Updater.Installed);
    }

    [AvaloniaFact]
    public async Task A_restart_that_finds_Curio_in_use_at_the_last_moment_says_so()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Updater.InstallFails = new Curio.Online.Updates.UpdateException(Curio.Online.Updates.UpdateProblem.InUse);

        await rig.Shell.RestartToUpdateAsync();
        await WaitUntilAsync(() => rig.Toasts.Shown.Any(t => t.Text == Strings.UpdateOtherCopy));

        Assert.False(rig.Closed);
        Assert.True(rig.Shell.HasLibrary);
        Assert.Null(rig.Settings.Load().UpdateTried);
    }

    private static async Task<(Task Restore, List<string> Restored)> RestoreADamagedLibrary(Rig rig)
    {
        var restored = new List<string>();
        rig.Shell.RestoreForTests = (root, _, _) =>
        {
            restored.Add(root);
            return Task.FromResult("backup.db");
        };
        rig.Opening = (r, _, _) => restored.Count == 0
            ? Task.FromException<LibraryHost>(new LibraryOpenException(OpenFailure.Unreadable, "x",
                new Microsoft.Data.Sqlite.SqliteException("x", 11)))
            : null;
        await rig.Shell.OpenLibraryAsync(new HostOpenRequest(rig.Fixture.Root, false));
        rig.Dialogs.ConfirmAnswer = true;
        rig.Updater.UpdateRunning = true;
        var restore = Assert.IsType<StartPageViewModel>(rig.Shell.CurrentPage).RestoreCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => rig.Shell.CurrentPage is OpeningPageViewModel { StageText: var text } && text == Strings.OpenStageUpdating);
        await SettleAsync();
        Assert.Empty(restored);
        return (restore, restored);
    }

    [AvaloniaTheory]
    [InlineData("done")]
    [InlineData("cancel")]
    [InlineData("close")]
    public async Task A_backup_is_restored_only_after_the_update_program(string how)
    {
        await using var rig = await Rig.CreateAsync(library: false, ready: false);
        var (restore, restored) = await RestoreADamagedLibrary(rig);

        if (how == "done") rig.Updater.UpdateRunning = false;
        else if (how == "cancel") ((OpeningPageViewModel)rig.Shell.CurrentPage!).CancelCommand.Execute(null);
        else rig.Window.Close();
        await WaitUntilAsync(() => restore.IsCompleted && (how != "close" || rig.Closed));

        Assert.Equal(how == "done" ? [rig.Fixture.Root] : [], restored);
        if (how == "cancel") Assert.IsType<StartPageViewModel>(rig.Shell.CurrentPage);
    }

    [AvaloniaFact]
    public async Task A_restore_that_cannot_ask_for_the_update_program_says_so_and_leaves_no_opening_page()
    {
        await using var rig = await Rig.CreateAsync();
        var restored = false;
        rig.Shell.RestoreForTests = (_, _, _) =>
        {
            restored = true;
            return Task.FromResult("backup.db");
        };
        rig.Dialogs.ConfirmAnswer = true;
        rig.Shell.AddBanner(new IntegrityNotice("database disk image is malformed"));
        rig.Updater.UpdateRunsFails = new InvalidOperationException("no process list");

        await rig.Shell.Banners.Single(b => b.Tone == BannerTone.Error).Actions[0].RunCommand.ExecuteAsync(null)!
            .WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();

        Assert.False(restored);
        Assert.IsNotType<OpeningPageViewModel>(rig.Shell.CurrentPage);
        Assert.Contains(rig.Toasts.Shown, t => t.Text.Contains("no process list", StringComparison.Ordinal));
        rig.Updater.UpdateRunsFails = null;
    }

    [AvaloniaFact]
    public async Task A_restart_that_cannot_start_brings_back_the_library_being_restored()
    {
        await using var rig = await Rig.CreateAsync();
        var done = new TaskCompletionSource<string>();
        rig.Shell.RestoreForTests = (_, _, _) => done.Task;
        rig.Dialogs.ConfirmAnswer = true;
        rig.Shell.AddBanner(new IntegrityNotice("database disk image is malformed"));
        var restore = rig.Shell.Banners.Single(b => b.Tone == BannerTone.Error).Actions[0].RunCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => rig.Shell.CurrentPage is OpeningPageViewModel);
        rig.Updater.InstallFails = new Curio.Online.Updates.UpdateException(Curio.Online.Updates.UpdateProblem.NotInstalled);

        await rig.Shell.RestartToUpdateAsync();
        done.SetResult("backup.db");
        await WaitUntilAsync(() => rig.Toasts.Shown.Any(t => t.Text == CouldNotInstall));
        await restore;

        var page = Assert.IsType<LibraryPageViewModel>(rig.Shell.CurrentPage);
        Assert.Equal(rig.Fixture.Root, page.Host!.Session.Layout.LibraryRoot);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_restart_that_cannot_start_brings_back_the_library_being_created(bool finishes)
    {
        await using var rig = await Rig.CreateAsync(library: false);
        var release = new TaskCompletionSource();
        rig.Shell.OpenForTests = async (r, p, ct) =>
        {
            rig.Steps.Record("opening");
            // A creation that is too far to stop ends well; any other is cancelled by the close.
            await release.Task.WaitAsync(finishes ? CancellationToken.None : ct);
            return await LibraryHost.OpenAsync(r, rig.Fixture.Platform(), p, CancellationToken.None,
                rig.Fixture.Options(rig.Steps));
        };
        var create = rig.Shell.OpenLibraryAsync(new HostOpenRequest(rig.Fixture.Root, true));
        rig.Updater.InstallFails = new Curio.Online.Updates.UpdateException(Curio.Online.Updates.UpdateProblem.NotInstalled);

        await rig.Shell.RestartToUpdateAsync();
        if (finishes) release.SetResult();
        await WaitUntilAsync(() => rig.Toasts.Shown.Any(t => t.Text == CouldNotInstall));
        await create;

        if (finishes) Assert.True(rig.Shell.HasLibrary);
        else Assert.IsType<StartPageViewModel>(rig.Shell.CurrentPage);
        Assert.Equal(finishes ? 2 : 1, rig.Steps.Steps.Count(s => s == "opening"));
    }

    [AvaloniaFact]
    public async Task Restart_now_with_nothing_left_on_disk_closes_nothing()
    {
        await using var rig = await Rig.CreateAsync();
        var asked = false;
        rig.Shell.CloseWanted += () => asked = true;
        // Another window discarded it.
        rig.Updater.OnDisk = null;

        await rig.Shell.RestartToUpdateAsync();
        await SettleAsync();

        Assert.False(asked);
        Assert.False(rig.Closed);
        Assert.True(rig.Shell.HasLibrary);
        Assert.Null(rig.Updates.Ready);
        Assert.Equal(UpdatePhase.Idle, rig.Updates.State.Phase);
        Assert.Empty(rig.Updater.Installed);
    }

    [AvaloniaFact]
    public async Task Closing_installs_what_another_window_downloaded()
    {
        await using var rig = await Rig.CreateAsync(library: false, ready: false);
        rig.Updater.OnDisk = FakeUpdater.Ready(Next);

        rig.Window.Close();
        await WaitUntilAsync(() => rig.Closed);

        Assert.Equal([(FakeUpdater.Ready(Next), false)], rig.Updater.Installed);
    }

    [AvaloniaFact]
    public async Task Restart_now_closes_and_asks_for_a_restart()
    {
        await using var rig = await Rig.CreateAsync();

        await rig.Shell.RestartToUpdateAsync();
        await WaitUntilAsync(() => rig.Closed);

        Assert.Equal(["dispose.library", "install", "closed"], Ending(rig));
        Assert.Equal([(FakeUpdater.Ready(Next), true)], rig.Updater.Installed);
    }

    [AvaloniaFact]
    public async Task Restart_now_works_with_automatic_updates_off_and_no_library()
    {
        await using var rig = await Rig.CreateAsync(library: false);
        await rig.Updates.SetAutomaticAsync(false);
        Assert.False(rig.Shell.HasUpdateToStart);

        await rig.Shell.RestartToUpdateAsync();
        await WaitUntilAsync(() => rig.Closed);

        Assert.Equal([(FakeUpdater.Ready(Next), true)], rig.Updater.Installed);
    }

    [AvaloniaFact]
    public async Task Keeping_unsaved_settings_forgets_the_restart()
    {
        await using var rig = await Rig.CreateAsync();
        var page = Assert.IsType<LibraryPageViewModel>(rig.Shell.CurrentPage);
        var shown = new TaskCompletionSource();
        rig.Dialogs.SettingsDialog = _ => shown.Task;
        var open = page.OpenSettingsCommand.ExecuteAsync(null);
        var settings = Assert.Single(rig.Dialogs.SettingsDialogs);
        settings.TrashDays = "7";
        Assert.True(settings.IsDirty);
        rig.Dialogs.ConfirmAnswer = false;

        await rig.Shell.RestartToUpdateAsync();
        await SettleAsync();

        Assert.False(rig.Closed);
        Assert.True(rig.Shell.HasLibrary);
        Assert.Empty(rig.Updater.Installed);
        rig.Dialogs.ConfirmAnswer = true;
        rig.Window.Close();
        await WaitUntilAsync(() => rig.Closed);
        Assert.Equal([(FakeUpdater.Ready(Next), false)], rig.Updater.Installed);
        shown.SetResult();
        await open;
    }

    [AvaloniaFact]
    public async Task Restart_now_with_another_copy_open_says_so_and_closes_nothing()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Updater.OtherCopy = true;
        var asked = false;
        rig.Shell.CloseWanted += () => asked = true;

        await rig.Shell.RestartToUpdateAsync();
        await SettleAsync();

        Assert.False(asked);
        Assert.False(rig.Closed);
        Assert.True(rig.Shell.HasLibrary);
        Assert.Equal(Strings.UpdateOtherCopy, rig.Toasts.Shown[^1].Text);
        Assert.Empty(rig.Updater.Installed);
    }

    [AvaloniaFact]
    public async Task A_copy_opened_while_the_library_closes_stops_the_restart()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Steps.At("dispose.library", () => rig.Updater.OtherCopy = true);

        await rig.Shell.RestartToUpdateAsync();
        await WaitUntilAsync(() => rig.Toasts.Shown.Any(t => t.Text == Strings.UpdateOtherCopy));

        Assert.False(rig.Closed);
        Assert.True(rig.Shell.HasLibrary);
        Assert.Empty(rig.Updater.Installed);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_restart_that_cannot_start_opens_the_library_again(bool library)
    {
        await using var rig = await Rig.CreateAsync(library);
        rig.Updater.InstallFails = new Curio.Online.Updates.UpdateException(Curio.Online.Updates.UpdateProblem.NotInstalled);

        await rig.Shell.RestartToUpdateAsync();
        await WaitUntilAsync(() => rig.Toasts.Shown.Any(t => t.Text == CouldNotInstall));

        Assert.False(rig.Closed);
        if (library)
        {
            var page = Assert.IsType<LibraryPageViewModel>(rig.Shell.CurrentPage);
            Assert.Equal(rig.Fixture.Root, page.Host!.Session.Layout.LibraryRoot);
        }
        else
        {
            Assert.IsType<StartPageViewModel>(rig.Shell.CurrentPage);
        }

        // Closing works as ever, and does not try that version again.
        rig.Window.Close();
        await WaitUntilAsync(() => rig.Closed);
        Assert.Single(rig.Steps.Steps, s => s == "install");
    }

    [AvaloniaFact]
    public async Task An_import_stops_at_a_safe_place_before_the_update()
    {
        await using var rig = await Rig.CreateAsync();
        var page = Assert.IsType<LibraryPageViewModel>(rig.Shell.CurrentPage);
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        page.Host!.Scheduler.Register(ImportPipeline.JobType, async (_, _, ct) =>
        {
            running.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
                return null;
            }
            finally
            {
                await Task.Delay(50, CancellationToken.None);   // a file takes a moment to be let go
                rig.Steps.Record("import.stopped");
            }
        });
        await page.Host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType, [JobsFixture.Payload("/in/a")],
            batchId: await page.Host.Jobs.NextBatchIdAsync());
        await running.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        rig.Window.Close();
        await WaitUntilAsync(() => rig.Closed);

        Assert.Equal(["import.stopped", "dispose.library", "install", "closed"],
            rig.Steps.Steps.Where(s => s is "import.stopped" or "dispose.library" or "install" or "closed"));
    }

    [AvaloniaFact]
    public async Task No_library_opens_while_the_update_program_runs()
    {
        await using var rig = await Rig.CreateAsync(library: false, ready: false);
        rig.Updater.UpdateRunning = true;
        var start = Assert.IsType<StartPageViewModel>(rig.Shell.CurrentPage);
        rig.Dialogs.FolderAnswers.Enqueue(rig.Fixture.Root);

        var create = start.CreateCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => rig.Shell.CurrentPage is OpeningPageViewModel { StageText: var text } && text == Strings.OpenStageUpdating);
        await rig.Shell.OpenLibraryAsync(new HostOpenRequest(rig.Fixture.Root, true));
        await SettleAsync();

        Assert.Equal(0, rig.Opens);
        Assert.False(Directory.Exists(rig.Fixture.Root));
        rig.Updater.UpdateRunning = false;
        await WaitUntilAsync(() => create.IsCompleted);
        Assert.Equal(1, rig.Opens);
        Assert.IsType<LibraryPageViewModel>(rig.Shell.CurrentPage);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Waiting_for_the_update_can_be_cancelled(bool byClosing)
    {
        await using var rig = await Rig.CreateAsync(library: false, ready: false);
        rig.Updater.UpdateRunning = true;
        var opening = rig.Shell.OpenLibraryAsync(new HostOpenRequest(rig.Fixture.Root, true));
        await WaitUntilAsync(() => rig.Shell.CurrentPage is OpeningPageViewModel { StageText: var text } && text == Strings.OpenStageUpdating);
        var page = (OpeningPageViewModel)rig.Shell.CurrentPage!;
        Assert.True(page.CanCancel);

        if (byClosing) rig.Window.Close();
        else page.CancelCommand.Execute(null);
        await WaitUntilAsync(() => opening.IsCompleted && (!byClosing || rig.Closed));

        Assert.Equal(0, rig.Opens);
        if (!byClosing) Assert.IsType<StartPageViewModel>(rig.Shell.CurrentPage);
    }

    [AvaloniaFact]
    public async Task Closing_twice_installs_once()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Updater.InstallGate = new();

        rig.Window.Close();
        rig.Window.Close();
        await WaitUntilAsync(() => rig.Updater.InstallBegun.Task.IsCompleted);
        await rig.Shell.RestartToUpdateAsync();
        await SettleAsync();
        Assert.False(rig.Closed);

        rig.Updater.InstallGate.SetResult();
        await WaitUntilAsync(() => rig.Closed);

        Assert.Equal([(FakeUpdater.Ready(Next), false)], rig.Updater.Installed);
        Assert.Single(rig.Steps.Steps, s => s == "dispose.library");
    }
}
