using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Files;
using Curio.Core.Library;
using Curio.Data.Library;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

public class ShellViewModelTests
{
    private static AppSettingsStore TempSettings(TempDir tmp) => new(Path.Combine(tmp.Path, "settings.json"));

    [Fact]
    public async Task Auto_opens_last_library()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        using var tmp = new TempDir();
        var store = TempSettings(tmp);
        store.Save(new AppSettings { LastLibraryPath = f.Root });
        var shell = UiTestHarness.Shell(store, f.Platform());
        try
        {
            await shell.StartAsync();

            var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
            Assert.NotNull(page.Host);
            Assert.Equal(f.Root, page.Host!.Session.Layout.LibraryRoot);
        }
        finally
        {
            await shell.CloseLibraryAsync();
        }
    }

    [Fact]
    public async Task Failed_auto_open_shows_start_page_with_error()
    {
        using var f = new HostFixture();
        Directory.CreateDirectory(f.Root);   // no library.db there
        using var tmp = new TempDir();
        var store = TempSettings(tmp);
        store.Save(new AppSettings { LastLibraryPath = f.Root });
        var shell = UiTestHarness.Shell(store, f.Platform());

        await shell.StartAsync();

        var start = Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        Assert.True(start.HasError);
        Assert.Equal(StartPageViewModel.Text(OpenFailure.NotALibrary, null), start.ErrorText);
        Assert.Null(store.Load().LastLibraryPath);   // NotALibrary forgets the path
    }

    [Fact]
    public async Task Opening_page_follows_stages()
    {
        using var f = new HostFixture();
        using var tmp = new TempDir();
        var shell = UiTestHarness.Shell(TempSettings(tmp), f.Platform());
        try
        {
            var open = shell.OpenLibraryAsync(new HostOpenRequest(f.Root, true));
            var opening = Assert.IsType<OpeningPageViewModel>(shell.CurrentPage);
            Assert.Equal(Strings.OpenStageOpening, opening.StageText);
            await open;
            Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        }
        finally
        {
            await shell.CloseLibraryAsync();
        }
    }

    public static TheoryData<OpenStage, string, bool> StageCases => new()
    {
        { OpenStage.Locking, Strings.OpenStageOpening, true },
        { OpenStage.Migrating, Strings.OpenStageMigrating, false },
        { OpenStage.Repairing, Strings.OpenStageRepairing, true },
        { OpenStage.Ready, Strings.OpenStageReady, true },
    };

    [Theory]
    [MemberData(nameof(StageCases))]
    public void Opening_page_text_and_cancel_per_stage(OpenStage stage, string text, bool canCancel)
    {
        var page = new OpeningPageViewModel(ImmediateUiDispatcher.Instance, () => { });

        page.Report(stage);

        Assert.Equal(text, page.StageText);
        Assert.Equal(canCancel, page.CanCancel);
    }

    [Fact]
    public async Task Cancel_while_opening_cancels_the_open_and_returns_to_the_start_page()
    {
        using var f = new HostFixture();
        using var tmp = new TempDir();
        var shell = UiTestHarness.Shell(TempSettings(tmp), f.Platform());
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.OpenForTests = async (_, progress, ct) =>
        {
            progress.Report(OpenStage.Migrating);
            await gate.Task.WaitAsync(ct);
            throw new OperationCanceledException(ct);
        };

        var open = shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
        var opening = Assert.IsType<OpeningPageViewModel>(shell.CurrentPage);
        Assert.False(opening.CanCancel);                       // no Cancel during Migrating
        Assert.Equal(Strings.OpenStageMigrating, opening.StageText);
        await Task.Delay(1, TestContext.Current.CancellationToken);   // the stage was reported
        opening.CancelCommand.Execute(null);
        gate.TrySetResult();
        await open;

        Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        Assert.False(shell.HasLibrary);
    }

    [Fact]
    public async Task Close_library_returns_to_start()
    {
        using var f = new HostFixture();
        using var tmp = new TempDir();
        var shell = UiTestHarness.Shell(TempSettings(tmp), f.Platform());
        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, true));
        Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);

        await shell.CloseLibraryAsync();

        Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        Assert.False(shell.HasLibrary);
        using (LibraryLock.Acquire(Path.Combine(f.Root, "library.lock")))
        {
            // the lock is free: the host was closed
        }
    }

    [Fact]
    public async Task Request_close_disposes_host_once()
    {
        using var f = new HostFixture();
        using var tmp = new TempDir();
        var steps = new StepLog();
        var shell = UiTestHarness.Shell(TempSettings(tmp), f.Platform());
        shell.OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, f.Platform(), p, ct, f.Options(steps));
        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, true));
        var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);

        var first = shell.RequestCloseAsync();
        var second = shell.RequestCloseAsync();
        Assert.False(await second);   // a second request while disposing is ignored
        Assert.True(await first);

        Assert.Equal(1, steps.Steps.Count(s => s == "dispose.library"));
        Assert.False(shell.HasLibrary);
        Assert.False(shell.NeedsCloseConfirmation);
        Assert.Equal(Strings.StatusClosing, page.ActivityText);
    }

    [Fact]
    public async Task Request_close_without_a_host_closes_at_once()
    {
        using var tmp = new TempDir();
        var shell = UiTestHarness.Shell(TempSettings(tmp));

        Assert.False(shell.NeedsCloseConfirmation);
        Assert.True(await shell.RequestCloseAsync());
    }

    [Fact]
    public async Task Open_another_closes_current_first()
    {
        using var f = new HostFixture();
        using var tmp = new TempDir();
        var secondRoot = Path.Combine(f.Tmp.Path, "second");
        var log = new List<string>();
        var steps = new StepLog();
        steps.At("dispose.library", () => log.Add("dispose"));
        var shell = UiTestHarness.Shell(TempSettings(tmp), f.Platform());
        shell.OpenForTests = (r, p, ct) =>
        {
            log.Add("open:" + r.Root);
            return LibraryHost.OpenAsync(r, f.Platform(), p, ct, f.Options(steps));
        };
        try
        {
            await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, true));
            await shell.OpenLibraryAsync(new HostOpenRequest(secondRoot, true));

            var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
            Assert.Equal(secondRoot, page.Host!.Session.Layout.LibraryRoot);
            var disposeAt = log.IndexOf("dispose");
            Assert.True(disposeAt > log.IndexOf("open:" + f.Root), "the first library was disposed before the second opened");
            Assert.True(disposeAt < log.IndexOf("open:" + secondRoot));
            using (LibraryLock.Acquire(Path.Combine(f.Root, "library.lock")))
            {
                // the first library's lock is free
            }
        }
        finally
        {
            await shell.CloseLibraryAsync();
        }
    }

    [Fact]
    public void Demo_mode_shows_library_page_without_host()
    {
        var shell = UiTestHarness.DemoShell(250);

        var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        Assert.Null(page.Host);
        Assert.Equal(250, page.Items.Count);
        Assert.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.StatusItemCount, 250), page.StatusText);
        Assert.Null(page.Grid);
        Assert.Null(page.Search);
    }

    [Fact]
    public void Start_page_is_shown_when_nothing_is_remembered()
    {
        using var tmp = new TempDir();
        var shell = UiTestHarness.Shell(TempSettings(tmp));

        Assert.IsType<StartPageViewModel>(shell.CurrentPage);
    }

    [Fact]
    public async Task An_unexpected_open_failure_shows_the_start_page_with_the_unreadable_sentence()
    {
        using var f = new HostFixture();
        using var tmp = new TempDir();
        var shell = UiTestHarness.Shell(TempSettings(tmp), f.Platform());
        shell.OpenForTests = (_, _, _) => Task.FromException<LibraryHost>(new NotSupportedException("no such file store"));

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));

        var start = Assert.IsType<StartPageViewModel>(shell.CurrentPage);   // the opening page did not stay
        Assert.True(start.HasError);
        Assert.Equal(StartPageViewModel.Text(OpenFailure.Unreadable, "no such file store"), start.ErrorText);
        Assert.False(shell.NeedsCloseConfirmation);
    }

    [Fact]
    public async Task A_startup_notice_posted_before_close_does_not_show_on_the_next_library()
    {
        using var f = new HostFixture();
        using var tmp = new TempDir();
        f.Sync.Hits[f.Root] = new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox");
        f.Sync.Hits[f.FilesRoot] = new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox");
        var dispatcher = new QueuedUiDispatcher();
        var shell = new ShellViewModel(dispatcher, new FakeDialogService(), TempSettings(tmp), f.Platform());
        try
        {
            await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, true));
            Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
            await shell.CloseLibraryAsync();   // the first library's startup notices were posted but not added yet
            Assert.Empty(shell.Banners);

            f.Sync.Hits.Clear();
            f.Sync.Hits[f.Root] = new SyncFolderHit(SyncHitKind.KnownClient, "OneDrive");
            await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
            dispatcher.RunAll();

            // The second library's own notice shows and nothing from the closed one landed here. (An ffmpeg banner may
            // show too: that depends on whether the machine running the tests has the bundled ffmpeg.)
            Assert.Single(shell.Banners, b => b.Text.Contains("OneDrive", StringComparison.Ordinal));
            Assert.DoesNotContain(shell.Banners, b => b.Text.Contains("Dropbox", StringComparison.Ordinal));
        }
        finally
        {
            await shell.CloseLibraryAsync();
        }
    }
}
