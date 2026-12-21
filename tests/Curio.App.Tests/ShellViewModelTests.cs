using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

/// <summary>
/// The shell: which page is up, opening and closing a library, the remembered library at start-up, and demo mode.
/// </summary>
public class ShellViewModelTests
{
    private static UiContext Ui(FakeDialogService? dialogs = null, RecordingToastService? toasts = null, IUiDispatcher? dispatcher = null,
        PlatformServices? platform = null) =>
        new(dispatcher ?? new ImmediateUiDispatcher(), dialogs ?? new FakeDialogService(), toasts ?? new RecordingToastService(),
            new InMemorySettingsStore())
        {
            Platform = platform,
        };

    /// <summary>A shell whose opens are answered by <paramref name="open"/> instead of a real host.</summary>
    private static ShellViewModel Shell(UiContext ui, Func<HostOpenRequest, Task<LibraryHost>> open) =>
        new(ui, new DelegateHostFactory(open));

    /// <summary>A shell that opens nothing: demo mode, and the tests that never open a library.</summary>
    private static ShellViewModel Shell(UiContext ui) => Shell(ui, _ => throw new InvalidOperationException("no host"));

    private static void Remember(string path, UiContext ui) => ui.AppSettings.Save(new AppSettings { LastLibraryPath = path });

    [Fact]
    public async Task Auto_opens_the_last_library()
    {
        using var dir = new TempDir();
        var ui = Ui();
        Remember(dir.Path, ui);
        var asked = new List<HostOpenRequest>();
        var shell = Shell(ui, async r =>
        {
            asked.Add(r);
            throw new LibraryOpenException(OpenFailure.Unreadable, "the test has no host");
        });

        await shell.StartAsync();

        var request = Assert.Single(asked);
        Assert.Equal(dir.Path, request.Root);
        Assert.False(request.Create);
    }

    [Fact]
    public async Task No_remembered_library_shows_the_start_page()
    {
        var asked = new List<HostOpenRequest>();
        var shell = Shell(Ui(), async r =>
        {
            asked.Add(r);
            throw new LibraryOpenException(OpenFailure.Unreadable, null);
        });

        await shell.StartAsync();

        Assert.Empty(asked);
        Assert.IsType<StartPageViewModel>(shell.CurrentPage);
    }

    [Fact]
    public async Task Failed_auto_open_shows_the_start_page_with_the_error()
    {
        using var dir = new TempDir();
        var ui = Ui();
        Remember(dir.Path, ui);
        var shell = Shell(ui, _ => throw new LibraryOpenException(OpenFailure.Unreadable, "disk went away"));

        await shell.StartAsync();

        var start = Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        Assert.NotNull(start.ErrorText);
        Assert.Contains("disk went away", start.ErrorText, StringComparison.Ordinal);
        Assert.Equal(dir.Path, ui.AppSettings.Load().LastLibraryPath);   // unreadable: the path stays remembered
    }

    [Fact]
    public async Task Opening_page_follows_the_stages()
    {
        var opening = new OpeningPageViewModel();

        opening.StageChanged(OpenStage.Locking);
        Assert.Equal(Strings.OpenStageLocking, opening.StageText);
        Assert.True(opening.CanCancel);

        opening.StageChanged(OpenStage.Migrating);
        Assert.Equal(Strings.OpenStageMigrating, opening.StageText);
        Assert.False(opening.CanCancel);   // no Cancel during a migration

        opening.StageChanged(OpenStage.Repairing);
        Assert.Equal(Strings.OpenStageRepairing, opening.StageText);
        Assert.True(opening.CanCancel);

        opening.StageChanged(OpenStage.Ready);
        Assert.Equal(Strings.OpenStageChecking, opening.StageText);
    }

    [Fact]
    public async Task Close_library_returns_to_the_start_page()
    {
        var shell = Shell(Ui());
        shell.StartDemo(3);

        await shell.CloseLibraryAsync();

        Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        Assert.Null(shell.Library);
        Assert.Null(shell.Host);
    }

    [Fact]
    public async Task Open_another_closes_the_current_one_first()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        var dialogs = new FakeDialogService().PickFolder(f.Root);
        var ui = Ui(dialogs, platform: f.Platform());
        var shell = new ShellViewModel(ui, new AppHostFactory(f.Platform()));

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, Create: false));
        var first = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        Assert.NotNull(first.Host);

        await shell.OpenAnotherLibraryAsync();

        Assert.Null(first.Host);                                   // the first library is closed before anything else happens
        Assert.Equal([Strings.StartPickLibraryFolder], dialogs.FolderTitles);
        var second = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        Assert.NotNull(second.Host);                               // and the one the picker answered with is open
        Assert.NotSame(first, second);
        await shell.CloseLibraryAsync();
    }

    [Fact]
    public async Task Open_another_with_a_cancelled_picker_stays_on_the_start_page()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        var dialogs = new FakeDialogService();                     // nothing queued: the user cancelled
        var ui = Ui(dialogs, platform: f.Platform());
        var shell = new ShellViewModel(ui, new AppHostFactory(f.Platform()));

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, Create: false));
        await shell.OpenAnotherLibraryAsync();

        Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        Assert.Null(shell.Host);
    }

    [Fact]
    public async Task Any_other_open_failure_shows_the_start_page_with_the_message()
    {
        using var dir = new TempDir();
        var ui = Ui();
        Remember(dir.Path, ui);
        var shell = Shell(ui, _ => throw new IOException("the disk is not there"));

        await shell.StartAsync();

        var start = Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        Assert.Contains("the disk is not there", start.ErrorText, StringComparison.Ordinal);
        Assert.Equal(dir.Path, ui.AppSettings.Load().LastLibraryPath);   // not a "not a library": the path stays remembered
    }

    [Fact]
    public async Task Request_close_disposes_the_host_once()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        var ui = Ui(platform: f.Platform());
        var shell = new ShellViewModel(ui, new AppHostFactory(f.Platform()));
        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, Create: false));
        var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        var host = page.Host!;

        var closing = shell.RequestCloseAsync();
        Assert.True(shell.IsClosing);
        Assert.True(await closing);
        Assert.False(shell.IsClosing);

        // A second request while the first one runs is ignored, and the page it opened is gone.
        Assert.False(shell.IsClosing);
        Assert.Null(page.Host);
        Assert.True(await shell.RequestCloseAsync());   // idempotent: nothing is disposed twice
    }

    [Fact]
    public void Demo_mode_shows_the_library_page_without_a_host()
    {
        var shell = Shell(Ui());

        shell.StartDemo(12);

        var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        Assert.Equal(12, page.DemoItemCount);
        Assert.Null(page.Host);
        Assert.Equal(12, page.Tiles.Count);
    }

    [Fact]
    public void The_sidebar_has_the_navigation_and_the_later_entries_disabled()
    {
        var shell = Shell(Ui());
        shell.StartDemo(0);
        var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);

        Assert.Equal(["inbox", "all", "trash", "folders", "smart", "downloads"], page.NavItems.Select(n => n.Key));
        Assert.Equal(["inbox", "all", "trash"], page.NavItems.Where(n => n.Enabled).Select(n => n.Key));
        Assert.Equal(page.NavItems[0], page.SelectedView);
        Assert.Equal([RightPaneTab.Info, RightPaneTab.Jobs, RightPaneTab.Review, RightPaneTab.Check],
            page.RightPane.Tabs.Select(t => t.Key));
        Assert.Equal(RightPaneTab.Info, page.RightPane.SelectedTab);
    }

    [Fact]
    public void The_status_bar_counts_items_and_shows_activity()
    {
        var shell = Shell(Ui());
        shell.StartDemo(7);
        var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        page.SetItemCount(7);

        Assert.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.GridItemCount, 7), page.StatusText);
        page.SetActivity("Working…");
        Assert.Equal("Working…", page.ActivityText);
    }

    /// <summary>Opens a real host on the platform the fixture built the library on.</summary>
    private sealed class AppHostFactory(PlatformServices platform) : ILibraryHostFactory
    {
        public Task<LibraryHost> OpenAsync(HostOpenRequest request, IProgress<OpenStage> progress, CancellationToken ct) =>
            LibraryHost.OpenAsync(request, platform, progress, ct);
    }

    private sealed class DelegateHostFactory(Func<HostOpenRequest, Task<LibraryHost>> open) : ILibraryHostFactory
    {
        public Task<LibraryHost> OpenAsync(HostOpenRequest request, IProgress<OpenStage> progress, CancellationToken ct) => open(request);
    }
}