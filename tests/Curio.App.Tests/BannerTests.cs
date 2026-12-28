using Avalonia.Headless.XUnit;
using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Files;
using Curio.Data.Maintenance;
using Curio.Data.Tests;
using Curio.Media.Video;
using Xunit;

namespace Curio.App.Tests;

public class BannerTests
{
    private static string Provider(SyncHitKind kind) => kind switch
    {
        SyncHitKind.NetworkDrive => "Network",
        SyncHitKind.CloudFilesSyncRoot => "Cloud Files",
        _ => "Dropbox",
    };

    [AvaloniaTheory]
    [InlineData(SyncHitKind.CloudFilesSyncRoot, SyncTarget.Database)]
    [InlineData(SyncHitKind.CloudFilesSyncRoot, SyncTarget.FilesRoot)]
    [InlineData(SyncHitKind.KnownClient, SyncTarget.Database)]
    [InlineData(SyncHitKind.KnownClient, SyncTarget.FilesRoot)]
    [InlineData(SyncHitKind.NetworkDrive, SyncTarget.Database)]
    [InlineData(SyncHitKind.NetworkDrive, SyncTarget.FilesRoot)]
    [InlineData(SyncHitKind.FolderName, SyncTarget.Database)]
    [InlineData(SyncHitKind.FolderName, SyncTarget.FilesRoot)]
    public void Sync_banner_text_per_kind(SyncHitKind kind, SyncTarget target)
    {
        var notice = new SyncFolderNotice(new SyncFolderHit(kind, Provider(kind)), target);

        var text = HostNoticeText.Text(notice);

        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.Equal(target == SyncTarget.Database ? BannerTone.Warning : BannerTone.Info, HostNoticeText.Tone(notice));
        Assert.False(HostNoticeText.Dismissable(notice));
        Assert.Empty(HostNoticeText.Actions(notice, Actions()));
        // "Network" and "Cloud Files" are the detector's fallback names, never shown to the user
        Assert.DoesNotContain("Network", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Cloud Files", text, StringComparison.Ordinal);
        if (kind is SyncHitKind.KnownClient or SyncHitKind.FolderName) Assert.Contains("Dropbox", text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void Sync_banner_names_a_cloud_provider_when_it_has_a_name()
    {
        var notice = new SyncFolderNotice(new SyncFolderHit(SyncHitKind.CloudFilesSyncRoot, "Contoso Drive"), SyncTarget.FilesRoot);

        var text = HostNoticeText.Text(notice);

        Assert.Contains("Contoso Drive", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Cloud Files", text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void Sync_banner_for_the_database_and_the_files_root_differ()
    {
        var hit = new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox");

        Assert.NotEqual(HostNoticeText.Text(new SyncFolderNotice(hit, SyncTarget.Database)),
            HostNoticeText.Text(new SyncFolderNotice(hit, SyncTarget.FilesRoot)));
    }

    [AvaloniaFact]
    public void Integrity_banner_has_the_restore_action_and_no_dismiss()
    {
        var notice = new IntegrityNotice("database disk image is malformed");

        var text = HostNoticeText.Text(notice);

        Assert.Contains("database disk image is malformed", text, StringComparison.Ordinal);
        Assert.Equal(BannerTone.Error, HostNoticeText.Tone(notice));
        Assert.False(HostNoticeText.Dismissable(notice));
        Assert.Equal(Strings.BannerRestoreBackup, Assert.Single(HostNoticeText.Actions(notice, Actions())).Label);
    }

    // Final review L-4: the banner says "use Locate folder", so it has that button.
    [AvaloniaFact]
    public void The_restored_banner_offers_Locate_folder_only_when_it_names_an_unfinished_move()
    {
        var moved = new RestoredNotice(0, 0, 0, "D:\\files", true);

        Assert.Equal(Strings.BannerFilesRootLocate, Assert.Single(HostNoticeText.Actions(moved, Actions())).Label);
        Assert.Empty(HostNoticeText.Actions(moved with { MoveTarget = null }, Actions()));
    }

    // Final review L-6: an unreadable backup is passed over, so no title or banner promises "the newest backup".
    [AvaloniaFact]
    public void Restore_texts_do_not_promise_the_newest_backup()
    {
        foreach (var text in new[] { Strings.BannerIntegrity, Strings.BannerRestoreBackup, Strings.ConfirmRestoreTitle })
        {
            Assert.DoesNotContain("newest backup", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [AvaloniaFact]
    public void Backup_failed_and_ffmpeg_banners_are_warnings_and_dismissable()
    {
        var backup = new BackupFailedNotice("disk full");
        var ffmpeg = new FfmpegNotice(FfmpegStatus.Missing);

        Assert.Equal(BannerTone.Warning, HostNoticeText.Tone(backup));
        Assert.True(HostNoticeText.Dismissable(backup));
        Assert.Contains("disk full", HostNoticeText.Text(backup)!, StringComparison.Ordinal);
        Assert.Equal(BannerTone.Warning, HostNoticeText.Tone(ffmpeg));
        Assert.True(HostNoticeText.Dismissable(ffmpeg));
        Assert.Equal(Strings.BannerFfmpeg, HostNoticeText.Text(ffmpeg));
        Assert.Equal(Strings.BannerFfmpeg, HostNoticeText.Text(new FfmpegNotice(FfmpegStatus.Tampered)));
        Assert.Empty(HostNoticeText.Actions(backup, Actions()));
    }

    [AvaloniaFact]
    public void Pauses_of_the_files_root_have_no_banner_here()
    {
        Assert.Null(HostNoticeText.Text(new PauseNotice("import", "files_root_unavailable")));   // Task 21's
    }

    [AvaloniaTheory]
    [InlineData("store_error", nameof(Strings.ExportBannerStoreError))]
    public async Task A_paused_export_says_what_to_do_and_can_be_tried_again(string reason, string key)
    {
        var notice = new PauseNotice("export", reason);
        var resumed = new List<string>();

        Assert.Equal(Strings.ResourceManager.GetString(key, Strings.Culture), HostNoticeText.Text(notice));
        var action = Assert.Single(HostNoticeText.Actions(notice, Actions() with
        {
            ResumeJobs = type =>
            {
                resumed.Add(type);
                return Task.CompletedTask;
            },
        }));
        Assert.Equal("Try again", action.Label);
        await action.Run();
        Assert.Equal(["export"], resumed);
    }

    [AvaloniaFact]
    public void Ffmpeg_banner_is_dismissable()
    {
        var shell = UiTestHarness.DemoShell(0);

        shell.AddBanner(new FfmpegNotice(FfmpegStatus.Tampered));

        var banner = Assert.Single(shell.Banners);
        Assert.Equal(Strings.BannerFfmpeg, banner.Text);
        Assert.Equal(BannerTone.Warning, banner.Tone);
        Assert.True(banner.Dismissable);
        Assert.Empty(banner.Actions);
        banner.DismissCommand.Execute(null);
        Assert.Empty(shell.Banners);
    }

    [AvaloniaFact]
    public void Duplicate_notices_show_once()
    {
        var shell = UiTestHarness.DemoShell(0);

        shell.AddBanner(new FfmpegNotice(FfmpegStatus.Missing));
        shell.AddBanner(new FfmpegNotice(FfmpegStatus.Missing));
        shell.AddBanner(new SyncFolderNotice(new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox"), SyncTarget.Database));
        shell.AddBanner(new SyncFolderNotice(new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox"), SyncTarget.Database));
        shell.AddBanner(new SyncFolderNotice(new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox"), SyncTarget.FilesRoot));

        Assert.Equal(3, shell.Banners.Count);
        Assert.Single(shell.Banners, b => b.Text == Strings.BannerFfmpeg);
    }

    [AvaloniaFact]
    public async Task Integrity_banner_restores_and_reopens()
    {
        using var f = new HostFixture();
        string backup;
        await using (var host = await f.OpenAsync(create: true))
        {
            backup = Path.GetFileName(await host.Session.Backups.CreateAsync("test"));
        }

        using var tmp = new TempDir();
        var toasts = new FakeToastService();
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), f.Platform(), toasts: toasts);
        try
        {
            await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
            shell.AddBanner(new IntegrityNotice("database disk image is malformed"));
            var banner = Assert.Single(shell.Banners, b => b.Tone == BannerTone.Error);
            Assert.False(banner.Dismissable);
            Assert.False(banner.Dismissable);

            await Assert.Single(banner.Actions).RunCommand.ExecuteAsync(null);

            var toast = Assert.Single(toasts.Shown);
            Assert.Contains(backup, toast.Text, StringComparison.Ordinal);
            Assert.NotEmpty(Directory.GetFiles(f.Root, "library-damaged-*.db"));
            var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);   // reopened
            Assert.NotNull(page.Host);
        }
        finally
        {
            await shell.CloseLibraryAsync();
        }
    }

    [AvaloniaFact]
    public async Task Integrity_banner_without_backup_says_so()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        var backups = Path.Combine(f.Root, "backups");
        if (Directory.Exists(backups)) Directory.Delete(backups, recursive: true);

        using var tmp = new TempDir();
        var toasts = new FakeToastService();
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), f.Platform(), toasts: toasts);
        try
        {
            await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
            shell.AddBanner(new IntegrityNotice("database disk image is malformed"));

            await shell.Banners.Single(b => b.Tone == BannerTone.Error).Actions[0].RunCommand.ExecuteAsync(null);

            var toast = Assert.Single(toasts.Shown);
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.ToastBackupMissing, backups), toast.Text);
            Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);   // reopened all the same
        }
        finally
        {
            await shell.CloseLibraryAsync();
        }
    }

    [AvaloniaFact]
    public async Task Move_pending_banner_retry_and_abandon()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        f.Sql("INSERT INTO settings(key, value) VALUES ('files_root_move_pending', 'not/an/absolute/path')");
        using var tmp = new TempDir();
        var toasts = new FakeToastService();
        var dialogs = new FakeDialogService();
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), f.Platform(), dialogs, toasts);
        try
        {
            await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
            var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
            var banner = shell.Banners.Single(b => b.Actions.Count == 2);
            Assert.Equal(BannerTone.Warning, banner.Tone);
            Assert.Equal([Strings.BannerMoveRetry, Strings.BannerMoveAbandon], banner.Actions.Select(a => a.Label));
            Assert.Equal("not/an/absolute/path", page.Host!.Move.PendingTarget);

            await banner.Actions[0].RunCommand.ExecuteAsync(null);   // Try again: the target is not a path
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.ToastMoveStillPending, Strings.MoveErrorInvalid), Assert.Single(toasts.Shown).Text);
            Assert.Contains(banner, shell.Banners);                 // the banner stays

            await banner.Actions[1].RunCommand.ExecuteAsync(null);   // Abandon the move (confirmed)
            Assert.Single(dialogs.Confirms);
            Assert.Null(page.Host.Move.PendingTarget);
            Assert.DoesNotContain(banner, shell.Banners);
            Assert.Contains(toasts.Shown, t => t.Text == Strings.ToastMoveAbandoned);
        }
        finally
        {
            await shell.CloseLibraryAsync();
        }
    }

    [AvaloniaFact]
    public async Task Abandon_move_does_nothing_when_not_confirmed()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        f.Sql("INSERT INTO settings(key, value) VALUES ('files_root_move_pending', 'not/an/absolute/path')");
        using var tmp = new TempDir();
        var dialogs = new FakeDialogService { ConfirmAnswer = false };
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), f.Platform(), dialogs);
        try
        {
            await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
            var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
            var banner = shell.Banners.Single(b => b.Actions.Count == 2);

            await banner.Actions[1].RunCommand.ExecuteAsync(null);

            Assert.Single(dialogs.Confirms);
            Assert.Equal("not/an/absolute/path", page.Host!.Move.PendingTarget);
            Assert.Contains(banner, shell.Banners);
        }
        finally
        {
            await shell.CloseLibraryAsync();
        }
    }

    [AvaloniaFact]
    public void Move_resumed_text_names_the_folder_where_old_copies_are_left()
    {
        var pending = ShellViewModel.MoveResumedText(new MoveResult(MoveOutcome.MovedCleanupPending, 2, "/old/files"));

        Assert.Contains("/old/files", pending, StringComparison.Ordinal);
        Assert.Equal(Strings.ToastMoveResumed, ShellViewModel.MoveResumedText(new MoveResult(MoveOutcome.Moved, 0, null)));
        Assert.Equal(Strings.ToastMoveResumed, ShellViewModel.MoveResumedText(new MoveResult(MoveOutcome.NothingPending, 0, null)));
    }

    [AvaloniaFact]
    public async Task Any_restore_failure_shows_the_toast_and_reopens_the_library()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        using var tmp = new TempDir();
        var toasts = new FakeToastService();
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), f.Platform(), toasts: toasts);
        shell.RestoreForTests = (_, _, _) => Task.FromException<string>(new NotSupportedException("no backup store"));
        try
        {
            await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
            shell.AddBanner(new IntegrityNotice("database disk image is malformed"));

            await shell.Banners.Single(b => b.Tone == BannerTone.Error).Actions[0].RunCommand.ExecuteAsync(null);

            var toast = Assert.Single(toasts.Shown);
            Assert.Contains("no backup store", toast.Text, StringComparison.Ordinal);
            var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);   // reopened all the same
            Assert.NotNull(page.Host);
            Assert.Equal(f.Root, page.Host!.Session.Layout.LibraryRoot);
        }
        finally
        {
            await shell.CloseLibraryAsync();
        }
    }

    private static HostNoticeActions Actions() => new(() => Task.CompletedTask, () => Task.CompletedTask, () => Task.CompletedTask, _ => Task.CompletedTask,
        () => Task.CompletedTask, () => Task.CompletedTask, () => Task.CompletedTask);
}
