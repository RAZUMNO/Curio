using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Data.Library;
using Curio.Data.Tests;
using Curio.Media.Files;
using Microsoft.Data.Sqlite;

namespace Curio.App.Tests;

/// <summary>A library whose database does not open can still be restored, from the start page (final review J-I2).</summary>
public sealed class DamagedLibraryStartPageTests
{
    private static async Task<(HostFixture F, FakeDialogService Dialogs, ShellViewModel Shell, TempDir Tmp)> ShellAsync()
    {
        var f = new HostFixture();
        var tmp = new TempDir();
        var dialogs = new FakeDialogService();
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), f.Platform(), dialogs);
        shell.OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, f.Platform(), p, ct, f.Options());
        await f.CreateAndCloseAsync();
        return (f, dialogs, shell, tmp);
    }

    private static void Backup(HostFixture f, string sql = "")
    {
        if (sql.Length > 0) f.Sql(sql);
        var folder = Path.Combine(f.Root, "backups");
        Directory.CreateDirectory(folder);
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(f.Root, "library.db"), Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        f.Clock.Advance(TimeSpan.FromSeconds(2));
        cmd.CommandText = $"VACUUM INTO '{Path.Combine(folder, $"library-{DateTimeOffset.FromUnixTimeMilliseconds(f.Clock.NowMs).UtcDateTime:yyyyMMdd-HHmmss}.db")}'";
        cmd.ExecuteNonQuery();
    }

    private static void Damage(HostFixture f)
    {
        var garbage = new byte[8192];
        Array.Fill(garbage, (byte)0x5A);
        File.WriteAllBytes(Path.Combine(f.Root, "library.db"), garbage);
    }

    private static void PickSelected(FakeDialogService dialogs) =>
        dialogs.BackupDialog = vm => Task.FromResult<BackupFile?>(vm.Selected!.File);

    // Where the backups are is not known then, so nothing is restored by itself.
    [AvaloniaFact]
    public async Task A_damaged_database_offers_the_restore_shows_the_list_and_opens_after_it()
    {
        var (f, dialogs, shell, tmp) = await ShellAsync();
        using var _ = f;
        using var __ = tmp;
        Backup(f);
        Damage(f);

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
        var page = Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        Assert.Equal(Strings.BannerRestoreBackup, page.RestoreText);

        dialogs.ConfirmAnswer = false;
        await page.RestoreCommand.ExecuteAsync(null);
        Assert.Same(page, shell.CurrentPage);   // declined: nothing happened
        Assert.Empty(Directory.GetFiles(f.Root, "library-damaged-*"));

        dialogs.ConfirmAnswer = true;
        PickSelected(dialogs);
        await page.RestoreCommand.ExecuteAsync(null);

        Assert.Single(dialogs.BackupDialogs);
        Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        Assert.Equal(Strings.ConfirmRestoreMessage, dialogs.Confirms[^1].Message);
        await shell.CloseLibraryAsync();
    }

    // Final review L-5.
    [AvaloniaFact]
    public async Task An_emptied_database_offers_the_restore_too()
    {
        var (f, dialogs, shell, tmp) = await ShellAsync();
        using var _ = f;
        using var __ = tmp;
        Backup(f, "INSERT OR REPLACE INTO settings(key, value) VALUES ('trash_days', '11')");
        foreach (var suffix in new[] { "-wal", "-shm" }) File.Delete(Path.Combine(f.Root, "library.db" + suffix));
        File.WriteAllBytes(Path.Combine(f.Root, "library.db"), []);

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
        var page = Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        Assert.True(page.CanRestore);
        dialogs.ConfirmAnswer = true;
        PickSelected(dialogs);
        await page.RestoreCommand.ExecuteAsync(null);

        Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        await shell.CloseLibraryAsync();
        Assert.Equal(["11"], f.Rows("SELECT value FROM settings WHERE key = 'trash_days'"));
    }

    [AvaloniaFact]
    public async Task A_restored_backup_that_does_not_open_either_is_followed_by_the_next_older_one()
    {
        var (f, dialogs, shell, tmp) = await ShellAsync();
        using var _ = f;
        using var __ = tmp;
        Backup(f, "INSERT OR REPLACE INTO settings(key, value) VALUES ('trash_days', '11')");
        Backup(f, "INSERT OR REPLACE INTO settings(key, value) VALUES ('trash_days', '12')");
        var open = shell.OpenForTests!;
        var fails = true;   // the database, and what is first restored over it
        shell.OpenForTests = (r, p, ct) => fails
            ? Task.FromException<LibraryHost>(new LibraryOpenException(OpenFailure.Unreadable, "x", new SqliteException("x", 11)))
            : open(r, p, ct);
        var asked = new List<string?>();
        shell.RestoreForTests = async (root, platform, olderThan) =>
        {
            asked.Add(olderThan);
            var name = await LibraryHost.RestoreNewestBackupAsync(root, platform, olderThan);
            fails = olderThan is null;
            return name;
        };
        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
        await Assert.IsType<StartPageViewModel>(shell.CurrentPage).RestoreCommand.ExecuteAsync(null);

        var again = Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        Assert.Equal(Strings.StartRestoreOlder, again.RestoreText);
        await again.RestoreCommand.ExecuteAsync(null);

        Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        Assert.Equal(Strings.ConfirmRestoreOlderMessage, dialogs.Confirms[^1].Message);
        Assert.Equal(2, asked.Count);
        Assert.NotNull(asked[1]);
        await shell.CloseLibraryAsync();
        Assert.Equal(["11"], f.Rows("SELECT value FROM settings WHERE key = 'trash_days'"));
    }

    // Another library's newer backup in the same folder is neither selected in the list nor taken as the newest.
    [AvaloniaFact]
    public async Task With_two_libraries_in_one_folder_only_this_ones_backup_is_selected_and_restored()
    {
        var (f, dialogs, shell, tmp) = await ShellAsync();
        using var _ = f;
        using var __ = tmp;
        var shared = Path.Combine(tmp.Path, "drive");
        string mine;
        await using (var h = await f.OpenAsync())
        {
            await h.Session.SaveSettingsAsync(h.Session.Settings with { BackupFolder = shared });
            mine = h.Session.Backups.Create("daily");
        }

        var theirs = Path.Combine(shared, "library-20991231-000000.db");
        File.Copy(mine, theirs);
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = theirs, Pooling = false }.ToString()))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"UPDATE settings SET value = '{Guid.NewGuid():N}' WHERE key = 'library_id'";
            Assert.Equal(1, cmd.ExecuteNonQuery());
        }

        Assert.Equal(mine, new RestoreBackupViewModel(LibraryRestore.List(f.Root, new FileStore())).Selected!.File.Path);

        var open = shell.OpenForTests!;
        var fails = true;
        shell.OpenForTests = (r, p, ct) => fails
            ? Task.FromException<LibraryHost>(new LibraryOpenException(OpenFailure.Unreadable, "x", new SqliteException("x", 11)))
            : open(r, p, ct);
        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
        var page = Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        fails = false;
        dialogs.ConfirmAnswer = true;
        string? restored = null;
        shell.RestoreForTests = async (root, platform, olderThan) =>
            restored = await LibraryHost.RestoreNewestBackupAsync(root, platform, olderThan);

        await page.RestoreCommand.ExecuteAsync(null);

        Assert.Equal(Path.GetFileName(mine), restored);
        await shell.CloseLibraryAsync();
    }

    // "Restore newest" could not tell which backup is this library's: the list says why it opened.
    [AvaloniaFact]
    public async Task The_list_says_why_it_opened_instead_of_restoring()
    {
        var (f, dialogs, shell, tmp) = await ShellAsync();
        using var _ = f;
        using var __ = tmp;
        Backup(f);
        shell.OpenForTests = (_, _, _) => Task.FromException<LibraryHost>(
            new LibraryOpenException(OpenFailure.Unreadable, "x", new SqliteException("x", 11)));
        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
        dialogs.ConfirmAnswer = true;
        shell.RestoreForTests = (_, _, _) => Task.FromException<string>(new FileNotFoundException(
            LibraryRestore.Choose));

        await Assert.IsType<StartPageViewModel>(shell.CurrentPage).RestoreCommand.ExecuteAsync(null);

        var list = Assert.Single(dialogs.BackupDialogs);
        Assert.Equal(Strings.RestoreChooseOne, list.AwayText);
        Assert.True(list.IsAway);
        await shell.CloseLibraryAsync();
    }

    // The first line of the list can be the database that a restore put aside: not what "newest backup" means.
    [AvaloniaTheory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void Asked_to_choose_the_list_does_not_start_at_a_replaced_database(bool chooseOne, int selected)
    {
        BackupFile[] files =
        [
            new("library-replaced", 3, 1, BackupKind.Replaced),
            new("library-newer", 2, 1, BackupKind.Backup),
            new("library-older", 1, 1, BackupKind.Backup),
        ];

        var list = new RestoreBackupViewModel(files, chooseOne: chooseOne);

        Assert.Same(list.Rows[selected], list.Selected);
    }

    [AvaloniaFact]
    public void A_folder_that_cannot_be_read_is_said_before_the_choice()
    {
        var list = new RestoreBackupViewModel([], away: "/backups", chooseOne: true);

        Assert.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.RestoreFolderAway, "/backups"), list.AwayText);
    }

    [AvaloniaTheory]
    [InlineData(5, false)]    // SQLITE_BUSY
    [InlineData(14, false)]   // SQLITE_CANTOPEN
    [InlineData(11, true)]    // SQLITE_CORRUPT
    [InlineData(26, true)]    // SQLITE_NOTADB
    public async Task Only_a_damaged_database_is_offered_the_restore(int code, bool offered)
    {
        var (f, _, shell, tmp) = await ShellAsync();
        using var __ = f;
        using var ___ = tmp;
        shell.OpenForTests = (_, _, _) => Task.FromException<LibraryHost>(
            new LibraryOpenException(OpenFailure.Unreadable, "x", new SqliteException("x", code)));

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));

        Assert.Equal(offered, Assert.IsType<StartPageViewModel>(shell.CurrentPage).CanRestore);
    }
}
