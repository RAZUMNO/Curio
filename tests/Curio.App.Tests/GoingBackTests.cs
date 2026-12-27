using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Data.Library;
using Curio.Media.Files;
using Microsoft.Data.Sqlite;

namespace Curio.App.Tests;

/// <summary>Going back to an older Curio (MU spec §7.5): the start page of a library that is too new restores a backup.</summary>
public sealed class GoingBackTests
{
    private static ShellViewModel Shell(HostFixture f, FakeDialogService dialogs, FakeToastService toasts)
    {
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(f.Tmp.Path, "settings.json")), f.Platform(), dialogs, toasts);
        shell.OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, f.Platform(), p, ct, f.Options());
        return shell;
    }

    [AvaloniaFact]
    public async Task Going_back_from_the_start_page()
    {
        using var f = new HostFixture();
        await using (var h = await f.OpenAsync(create: true))
        {
            h.Session.Backups.Create("before update", "0.2.0");
            f.Clock.Advance(TimeSpan.FromMinutes(1));
            h.Session.Backups.Create("daily");   // newer, but not the one from before the update
        }

        f.Sql("PRAGMA user_version = 8");
        f.Clock.Advance(TimeSpan.FromMinutes(1));
        var dialogs = new FakeDialogService();
        var toasts = new FakeToastService();
        var shell = Shell(f, dialogs, toasts);

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
        var page = Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        Assert.Equal(Strings.StartErrorTooNew, page.ErrorText);
        Assert.Equal(Strings.BannerRestoreBackup, page.RestoreText);

        await page.RestoreCommand.ExecuteAsync(null);   // cancelled
        Assert.Same(page, shell.CurrentPage);
        Assert.Empty(Directory.GetFiles(f.Root, "library-replaced-*"));

        BackupRow? preselected = null;
        dialogs.BackupDialog = vm =>
        {
            preselected = vm.Selected;
            return Task.FromResult<BackupFile?>(vm.Selected!.File);
        };
        await page.RestoreCommand.ExecuteAsync(null);

        Assert.Equal(BackupKind.BeforeUpdate, preselected!.File.Kind);
        Assert.False(dialogs.BackupDialogs[^1].IsAway);
        Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        Assert.Contains(toasts.Shown, t => t.Text.Contains(Path.GetFileName(preselected.File.Path), StringComparison.Ordinal));
        Assert.Single(Directory.GetFiles(f.Root, "library-replaced-*.db"));
        await shell.CloseLibraryAsync();
    }

    // A damaged database whose restore changed nothing and that still does not open is not one that is too new.
    [AvaloniaFact]
    public async Task A_damaged_library_that_still_does_not_open_gets_its_newest_backup_selected()
    {
        using var f = new HostFixture();
        var configured = Path.Combine(f.Tmp.Path, "drive");
        await using (var h = await f.OpenAsync(create: true))
        {
            h.Session.Backups.Create("before update", "0.2.0");
            f.Clock.Advance(TimeSpan.FromMinutes(1));
            h.Session.Backups.Create("daily");
            await h.Session.SaveSettingsAsync(h.Session.Settings with { BackupFolder = configured });
        }

        var dialogs = new FakeDialogService();
        var shell = Shell(f, dialogs, new FakeToastService());
        shell.OpenForTests = (_, _, _) =>
            Task.FromException<LibraryHost>(new LibraryOpenException(OpenFailure.Unreadable, "x", new SqliteException("x", 11)));
        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
        BackupKind? preselected = null;
        dialogs.BackupDialog = vm =>
        {
            preselected = vm.Selected!.File.Kind;
            return Task.FromResult<BackupFile?>(null);
        };

        await Assert.IsType<StartPageViewModel>(shell.CurrentPage).RestoreCommand.ExecuteAsync(null);

        Assert.Equal(BackupKind.Backup, preselected);
    }

    // Restore newest does not take the default folder's backup by itself while the chosen folder is away.
    [AvaloniaFact]
    public async Task With_the_backup_folder_away_the_list_is_offered()
    {
        using var f = new HostFixture();
        var configured = Path.Combine(f.Tmp.Path, "drive");
        await using (var h = await f.OpenAsync(create: true))
        {
            h.Session.Backups.Create("daily");
            await h.Session.SaveSettingsAsync(h.Session.Settings with { BackupFolder = configured });
        }

        var dialogs = new FakeDialogService();
        var shell = Shell(f, dialogs, new FakeToastService());
        var open = shell.OpenForTests!;
        var fail = true;
        shell.OpenForTests = (r, p, ct) => fail
            ? Task.FromException<LibraryHost>(new LibraryOpenException(OpenFailure.Unreadable, "x", new SqliteException("x", 11)))
            : open(r, p, ct);
        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
        var page = Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        fail = false;
        string? note = null;
        dialogs.BackupDialog = vm =>
        {
            note = vm.AwayText;
            Assert.Empty(Directory.GetFiles(f.Root, "library-damaged-*"));
            return Task.FromResult<BackupFile?>(null);
        };

        await page.RestoreCommand.ExecuteAsync(null);

        Assert.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.RestoreFolderAway, configured), note);
        Assert.Single(dialogs.BackupDialogs[0].Rows);
        Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        Assert.Empty(Directory.GetFiles(f.Root, "library-replaced-*"));
        await shell.CloseLibraryAsync();
    }
}
