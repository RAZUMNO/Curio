using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Files;
using Curio.Data.Tests;
using Curio.Media.Video;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Curio.App.Tests;

/// <summary>
/// Banners: one sentence per host notice, the actions each carries, and the promise that a provider's name is only ever
/// inside a sentence (never "Network" or "Cloud Files" as a name of its own).
/// </summary>
public class BannerTests
{
    private static UiContext Ui(FakeDialogService? dialogs = null, RecordingToastService? toasts = null) =>
        new(new ImmediateUiDispatcher(), dialogs ?? new FakeDialogService(), toasts ?? new RecordingToastService(), new InMemorySettingsStore());

    /// <summary>The same context on <paramref name="f"/>'s platform, so a banner's action restores and reopens on the very store
    /// the host opened the library with.</summary>
    private static UiContext WithPlatform(UiContext ui, HostFixture f) => ui with { Platform = f.Platform() };

    /// <summary>
    /// A shell that opens real hosts on <paramref name="f"/>'s platform, so a banner can close and reopen the library.
    /// </summary>
    private static ShellViewModel Shell(HostFixture f, UiContext ui, HostOptions? options = null) =>
        new(ui, new AppHostFactory(f, options));

    /// <summary>
    /// A kind that has a provider's own name puts it inside the sentence; the detector's real values are the ones the app sees,
    /// so the test uses them rather than a made-up name for every kind.
    /// </summary>
    [Theory]
    [InlineData(SyncHitKind.KnownClient, "Dropbox")]
    [InlineData(SyncHitKind.CloudFilesSyncRoot, "OneDrive")]
    [InlineData(SyncHitKind.FolderName, "Dropbox")]
    public void A_sync_banner_names_the_provider_when_there_is_one(SyncHitKind kind, string provider)
    {
        foreach (var target in new[] { SyncTarget.Database, SyncTarget.FilesRoot })
        {
            var banner = Assert.IsType<BannerViewModel>(BannerViewModel.For(new SyncFolderHit(kind, provider), target));

            Assert.Contains(provider, banner.Text, StringComparison.Ordinal);   // the name is inside the sentence
            Assert.DoesNotContain("Network", banner.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Cloud Files", banner.Text, StringComparison.Ordinal);
            Assert.Equal(target == SyncTarget.Database ? BannerTone.Warning : BannerTone.Info, banner.Tone);
            Assert.False(banner.Dismissable);
            Assert.Empty(banner.Actions);
        }
    }

    /// <summary>
    /// The words that name a kind of place on their own ("Network", "Cloud Files") are never shown as if they were a name:
    /// the detector hands them out exactly that way, so the sentence says what the place is instead.
    /// </summary>
    [Theory]
    [InlineData(SyncHitKind.NetworkDrive, "Network")]
    [InlineData(SyncHitKind.CloudFilesSyncRoot, "Cloud Files")]
    [InlineData(SyncHitKind.CloudFilesSyncRoot, "")]
    public void A_sync_banner_never_shows_a_kind_as_a_name(SyncHitKind kind, string provider)
    {
        foreach (var target in new[] { SyncTarget.Database, SyncTarget.FilesRoot })
        {
            var banner = Assert.IsType<BannerViewModel>(BannerViewModel.For(new SyncFolderHit(kind, provider), target));

            Assert.False(string.IsNullOrWhiteSpace(banner.Text));
            Assert.DoesNotContain("Network", banner.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Cloud Files", banner.Text, StringComparison.Ordinal);
            Assert.Equal(target == SyncTarget.Database ? BannerTone.Warning : BannerTone.Info, banner.Tone);
            Assert.False(banner.Dismissable);
            Assert.Empty(banner.Actions);
        }
    }

    /// <summary>A network drive and an unnamed cloud root are not the same sentence, and neither is a folder that only looks
    /// like a sync folder.</summary>
    [Fact]
    public void Every_sync_kind_gets_its_own_sentence()
    {
        var network = HostNoticeText.SyncSentence(new SyncFolderHit(SyncHitKind.NetworkDrive, "Network"), SyncTarget.Database);
        var cloud = HostNoticeText.SyncSentence(new SyncFolderHit(SyncHitKind.CloudFilesSyncRoot, "Cloud Files"), SyncTarget.Database);
        var folder = HostNoticeText.SyncSentence(new SyncFolderHit(SyncHitKind.FolderName, "Dropbox"), SyncTarget.Database);
        var client = HostNoticeText.SyncSentence(new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox"), SyncTarget.Database);

        Assert.Equal(4, new[] { network, cloud, folder, client }.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("Dropbox", folder, StringComparison.Ordinal);   // a folder name may appear as a folder name
    }

    [Fact]
    public async Task Integrity_banner_restores_and_reopens()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        string backup;
        await using (var host = await f.OpenAsync(create: false))   // the library is there already: open it, do not create it
        {
            backup = Path.GetFileName(await host.Session.Backups.CreateAsync("test"));
        }

        Damage(f);
        var dialogs = new FakeDialogService();
        dialogs.ConfirmAnswers.Enqueue(true);
        var toasts = new RecordingToastService();
        var ui = WithPlatform(Ui(dialogs, toasts), f);
        var shell = Shell(f, ui, FastMaintenance(f));

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, Create: false));
        await RunMaintenanceAsync(shell);
        var banner = Banner<IntegrityNotice>(shell);
        Assert.Equal(BannerTone.Error, banner.Tone);
        Assert.Equal(Strings.BannerIntegrity, banner.Text);
        var restore = Assert.Single(banner.Actions);
        Assert.Equal(Strings.BannerRestoreBackup, restore.Label);

        await restore.Run();

        Assert.Equal(Strings.CommonCloseLibrary, dialogs.ConfirmTitles.Single());
        Assert.Contains(backup, Assert.Single(toasts.Shown).Text, StringComparison.Ordinal);
        Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);   // reopened
        await shell.CloseLibraryAsync();
    }

    [Fact]
    public async Task Integrity_banner_without_backup_says_so_and_reopens_the_library()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        Damage(f);
        var dialogs = new FakeDialogService();
        dialogs.ConfirmAnswers.Enqueue(true);
        var toasts = new RecordingToastService();
        var shell = Shell(f, WithPlatform(Ui(dialogs, toasts), f), FastMaintenance(f));

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, Create: false));
        await RunMaintenanceAsync(shell);
        await Assert.Single(Banner<IntegrityNotice>(shell).Actions).Run();

        Assert.Equal([Strings.CommonCloseLibrary, Strings.BannerNoBackup], dialogs.ConfirmTitles);
        Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);   // the library was open when the user pressed the button
        Assert.Empty(toasts.Shown);                               // and there is nothing to tell them but the sentence
        await shell.CloseLibraryAsync();
    }

    [Fact]
    public async Task Integrity_banner_ignored_when_the_user_says_no()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        Damage(f);
        var dialogs = new FakeDialogService();
        dialogs.ConfirmAnswers.Enqueue(false);
        var shell = Shell(f, WithPlatform(Ui(dialogs), f), FastMaintenance(f));

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, Create: false));
        await RunMaintenanceAsync(shell);
        await Assert.Single(Banner<IntegrityNotice>(shell).Actions).Run();

        Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);   // the library stays open
        Assert.Equal(Strings.CommonCloseLibrary, Assert.Single(dialogs.ConfirmTitles));
        await shell.CloseLibraryAsync();
    }

    [Fact]
    public async Task Move_pending_banner_retry_and_abandon()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        f.Sql("INSERT INTO settings(key, value) VALUES ('files_root_move_pending', 'not/an/absolute/path')");
        var dialogs = new FakeDialogService();
        dialogs.ConfirmAnswers.Enqueue(true);   // "Abandon the move" is confirmed
        var shell = Shell(f, WithPlatform(Ui(dialogs), f));

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, Create: false));
        var banner = Banner<MovePendingNotice>(shell);
        Assert.Equal(BannerTone.Warning, banner.Tone);
        Assert.Equal([Strings.CommonRetry, Strings.BannerAbandonMove], banner.Actions.Select(a => a.Label));

        await banner.Actions[1].Run();   // abandoned, after the confirmation

        Assert.Equal(Strings.BannerAbandonMove, dialogs.ConfirmTitles.Single());
        Assert.DoesNotContain(Library(shell).Banners, (BannerViewModel b) => b.Notice is MovePendingNotice);
        Assert.Null(Setting(f, "files_root_move_pending"));
        await shell.CloseLibraryAsync();
    }

    /// <summary>
    /// "Try again" on a move that still cannot run: the user is told why, and the banner stays — swallowing the failure would
    /// leave them pressing a button that does nothing.
    /// </summary>
    [Fact]
    public async Task A_retry_that_cannot_run_yet_tells_the_user_and_keeps_the_banner()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        f.Sql("INSERT INTO settings(key, value) VALUES ('files_root_move_pending', 'not/an/absolute/path')");
        var toasts = new RecordingToastService();
        var shell = Shell(f, WithPlatform(Ui(new FakeDialogService(), toasts), f));

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, Create: false));
        var banner = Banner<MovePendingNotice>(shell);

        await banner.Actions[0].Run();   // "Try again": the pending target is refused

        Assert.NotEmpty(toasts.Shown);
        Assert.Contains(banner, Library(shell).Banners);
        Assert.Equal("not/an/absolute/path", Setting(f, "files_root_move_pending"));
        await shell.CloseLibraryAsync();
    }

    [Fact]
    public async Task Abandoning_a_move_the_user_did_not_confirm_keeps_it()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        f.Sql("INSERT INTO settings(key, value) VALUES ('files_root_move_pending', 'not/an/absolute/path')");
        var dialogs = new FakeDialogService();
        dialogs.ConfirmAnswers.Enqueue(false);
        var shell = Shell(f, WithPlatform(Ui(dialogs), f));

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, Create: false));
        var banner = Banner<MovePendingNotice>(shell);
        await banner.Actions[1].Run();

        Assert.Equal("not/an/absolute/path", Setting(f, "files_root_move_pending"));
        Assert.Contains(banner, Library(shell).Banners);   // the move is still pending, so its banner stays
        await shell.CloseLibraryAsync();
    }

    [Fact]
    public void Duplicate_notices_show_once()
    {
        var page = new LibraryPageViewModel(null, Ui());
        var notice = new SyncFolderNotice(new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox"), SyncTarget.Database);

        page.AddNotice(notice);
        page.AddNotice(new SyncFolderNotice(new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox"), SyncTarget.Database));
        page.AddNotice(new SyncFolderNotice(new SyncFolderHit(SyncHitKind.KnownClient, "OneDrive"), SyncTarget.Database));
        page.AddNotice(new PauseNotice("import", "disk_full"));   // Task 14's banners: not shown yet

        Assert.Equal(2, page.Banners.Count);   // the same provider twice is one banner; another provider is another
        Assert.Equal(HostNoticeText.SyncSentence(new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox"), SyncTarget.Database),
            page.Banners[0].Text);
        Assert.Equal(HostNoticeText.SyncSentence(new SyncFolderHit(SyncHitKind.KnownClient, "OneDrive"), SyncTarget.Database),
            page.Banners[1].Text);
    }

    [Theory]
    [InlineData(FfmpegStatus.Missing)]
    [InlineData(FfmpegStatus.Tampered)]
    public void Ffmpeg_banner(FfmpegStatus status)
    {
        var banner = Assert.IsType<BannerViewModel>(BannerViewModel.For(new FfmpegNotice(status)));

        Assert.Equal(Strings.BannerFfmpeg, banner.Text);
        Assert.Equal(BannerTone.Warning, banner.Tone);
        Assert.True(banner.Dismissable);
        Assert.Empty(banner.Actions);
    }

    [Fact]
    public void A_backup_failure_is_a_dismissable_warning_and_a_pause_is_not_shown()
    {
        var backup = Assert.IsType<BannerViewModel>(BannerViewModel.For(new BackupFailedNotice("the disk is full")));
        Assert.Equal(HostNoticeText.BackupFailedSentence("the disk is full"), backup.Text);
        Assert.Equal(BannerTone.Warning, backup.Tone);
        Assert.True(backup.Dismissable);

        Assert.Null(BannerViewModel.For(new PauseNotice("import", "disk_full")));
    }

    [Fact]
    public void A_dismissed_banner_is_gone_and_the_next_one_shows()
    {
        var page = new LibraryPageViewModel(null, Ui());
        page.AddNotice(new BackupFailedNotice("the disk is full"));

        page.Banners[0].DismissCommand.Execute(null);

        Assert.Empty(page.Banners);
        page.AddNotice(new BackupFailedNotice("the disk is full"));   // it was dismissed, so it comes back
        Assert.Single(page.Banners);
    }

    private static LibraryPageViewModel Library(ShellViewModel shell) =>
        Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);

    /// <summary>
    /// The banner a notice became. The page shows every notice the host found while it opened as well (this fixture has no
    /// ffmpeg, so a video banner is always among them), so a test picks the one it means by its notice.
    /// </summary>
    private static BannerViewModel Banner<T>(ShellViewModel shell) =>
        Assert.Single(Library(shell).Banners, b => b.Notice is T);

    /// <summary>
    /// Runs the start-up maintenance the grid's first paint would start and waits for it: the integrity notice comes from its
    /// quick check, and a banner's action closes the library, which waits for the maintenance to finish.
    /// </summary>
    private static async Task RunMaintenanceAsync(ShellViewModel shell)
    {
        Library(shell).RunFirstPaint();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await shell.Host!.Maintenance.WhenFinishedAsync.WaitAsync(timeout.Token);
    }

    /// <summary>Opens a real host through the platform the fixture built the library on.</summary>
    private sealed class AppHostFactory(HostFixture f, HostOptions? options = null) : ILibraryHostFactory
    {
        public Task<LibraryHost> OpenAsync(HostOpenRequest request, IProgress<OpenStage> progress, CancellationToken ct) =>
            LibraryHost.OpenAsync(request, f.Platform(), progress, ct, options ?? f.Options());
    }

    /// <summary>
    /// The fixture's options with the start-up maintenance running at once instead of five seconds after the first paint:
    /// a banner's action awaits <see cref="ShellViewModel.CloseLibraryAsync"/>, which waits for the maintenance, so without
    /// this the test would sit on the real delay.
    /// </summary>
    private static HostOptions FastMaintenance(HostFixture f) => f.Options() with
    {
        MaintenanceDelay = (span, ct) =>
            span == MaintenanceRunner.StartDelay ? Task.CompletedTask
            : span == MaintenanceRunner.IdleDropInterval ? Task.Delay(System.Threading.Timeout.Infinite, ct)
            : Task.Delay(5, ct),
    };

    /// <summary>A settings row of the closed library, or null.</summary>
    private static string? Setting(HostFixture f, string key)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(f.Root, "library.db"), Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key = $key";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() is { } v ? (string)v : null;
    }

    /// <summary>Zeroes a page of the closed library's rows: <c>quick_check</c> reports it, the library still opens.</summary>
    private static void Damage(HostFixture f)
    {
        f.Sql("CREATE TABLE junk(id INTEGER PRIMARY KEY, v TEXT); CREATE INDEX ix_junk ON junk(v);" +
              "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i < 5000) INSERT INTO junk(v) SELECT hex(randomblob(16)) FROM n");
        var path = Path.Combine(f.Root, "library.db");
        using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
        fs.Position = fs.Length - 4096 * 3;
        fs.Write(new byte[4096]);
    }
}