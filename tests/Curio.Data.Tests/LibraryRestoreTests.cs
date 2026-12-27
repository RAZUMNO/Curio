using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Data.Library;
using Curio.Data.Migrations;
using Curio.Data.Sql;
using Curio.Media.Files;

namespace Curio.Data.Tests;

public class LibraryRestoreTests
{
    private static string? Setting(string dbPath, string key)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.Cmd("SELECT value FROM settings WHERE key=$k").P("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    [Fact]
    public async Task Restores_the_newest_backup_and_keeps_the_damaged_database_beside_it()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);   // 2023-11-14 22:13:20 UTC
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore()))
        {
            await s.SaveSettingsAsync(s.Settings with { TrashDays = 11 });
            await s.Backups.CreateAsync("older");
            clock.NowMs += 1000;
            await s.SaveSettingsAsync(s.Settings with { TrashDays = 12 });
            await s.Backups.CreateAsync("newest");
            await s.SaveSettingsAsync(s.Settings with { TrashDays = 13 });   // after the newest backup: the restore loses it
        }

        clock.NowMs += 60_000;
        var name = await LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock);

        Assert.Equal("library-20231114-221321.db", name);
        var damaged = Assert.Single(Directory.GetFiles(tmp.Path, "library-damaged-*.db"));
        Assert.Equal("library-damaged-20231114-221421.db", Path.GetFileName(damaged));
        // The damaged database's journal files (reading its settings may have created them) travel with it: none stays beside the restored copy.
        Assert.False(File.Exists(Path.Combine(tmp.Path, "library.db-wal")));
        Assert.False(File.Exists(Path.Combine(tmp.Path, "library.db-shm")));
        Assert.Equal("13", Setting(damaged, "trash_days"));                 // kept as it was
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.restore-*"));
        await using var again = await LibrarySession.OpenAsync(tmp.Path, clock, new FileStore());
        Assert.Equal(12, again.Settings.TrashDays);
    }

    [Theory]
    [InlineData("not a database")]
    [InlineData("damaged pages")]
    [InlineData("empty")]
    public async Task A_backup_that_is_not_a_whole_database_is_passed_over_for_the_next_older_one(string damage)
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        string older, newest;
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore()))
        {
            await s.SaveSettingsAsync(s.Settings with { TrashDays = 11 });
            older = await s.Backups.CreateAsync("older");
            clock.NowMs += 1000;
            newest = await s.Backups.CreateAsync("newest");
        }

        Damage(newest, damage);
        var bytes = File.ReadAllBytes(newest);

        var name = await LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock);

        Assert.Equal(Path.GetFileName(older), name);
        Assert.Equal(bytes, File.ReadAllBytes(newest));
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.restore-*"));
        await using var again = await LibrarySession.OpenAsync(tmp.Path, clock, new FileStore());
        Assert.Equal(11, again.Settings.TrashDays);
    }

    [Fact]
    public async Task When_no_backup_is_whole_nothing_is_changed()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        string backup;
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore())) backup = await s.Backups.CreateAsync("only");
        Damage(backup, "not a database");
        var database = File.ReadAllBytes(Path.Combine(tmp.Path, "library.db"));

        var e = await Assert.ThrowsAsync<InvalidDataException>(() => LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock));

        Assert.Equal(LibraryRestore.NoUsableBackup, e.Message);
        Assert.Equal(database, File.ReadAllBytes(Path.Combine(tmp.Path, "library.db")));
        Assert.Empty(Directory.GetFiles(tmp.Path, "library-damaged-*"));
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.restore-*"));
    }

    private static void Damage(string backup, string damage)
    {
        if (damage == "empty")
        {
            File.WriteAllBytes(backup, []);
            return;
        }

        if (damage == "not a database")
        {
            File.WriteAllText(backup, new string('x', 5000));
            return;
        }

        // The header and the first page (the schema) stay; every page after them is noise.
        var bytes = File.ReadAllBytes(backup);
        var page = (bytes[16] << 8) | bytes[17];
        Array.Fill(bytes, (byte)0x5A, page, bytes.Length - page);
        File.WriteAllBytes(backup, bytes);
    }

    [Fact]
    public async Task Uses_the_backup_folder_the_damaged_database_names()
    {
        using var tmp = new TempDir();
        var custom = Path.Combine(tmp.Path, "elsewhere");
        var clock = new FakeClock(1_700_000_000_000);
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore()))
        {
            await s.SaveSettingsAsync(s.Settings with { BackupFolder = custom });
            await s.Backups.CreateAsync("custom");
        }

        var name = await LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock);
        Assert.Equal(Path.GetFileName(Assert.Single(Directory.GetFiles(custom))), name);
    }

    [Fact]
    public async Task Refuses_while_the_library_is_open_and_when_there_is_no_backup()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore()))
        {
            await s.Backups.CreateAsync("one");
            await Assert.ThrowsAsync<LibraryInUseException>(() => LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock));
            Assert.Empty(Directory.GetFiles(tmp.Path, "library-damaged-*"));
        }

        foreach (var backup in Directory.GetFiles(Path.Combine(tmp.Path, "backups"))) File.Delete(backup);
        var e = await Assert.ThrowsAsync<FileNotFoundException>(() => LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock));
        Assert.Equal(LibraryRestore.NoBackup, e.Message);
        Assert.True(File.Exists(Path.Combine(tmp.Path, "library.db")));
        Assert.Empty(Directory.GetFiles(tmp.Path, "library-damaged-*"));
    }

    [Fact]
    public async Task A_database_that_cannot_be_read_is_replaced_by_the_chosen_backup_and_its_journal_files_travel_with_it()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore()))
            await s.Backups.CreateAsync("good");

        var garbage = new byte[8192];
        Array.Fill(garbage, (byte)0x5A);
        File.WriteAllBytes(Path.Combine(tmp.Path, "library.db"), garbage);
        File.WriteAllText(Path.Combine(tmp.Path, "library.db-wal"), "wal");
        File.WriteAllText(Path.Combine(tmp.Path, "library.db-shm"), "shm");

        var backup = Assert.Single(LibraryRestore.List(tmp.Path, new FileStore())).Path;
        await LibraryRestore.RestoreAsync(tmp.Path, backup, new FileStore(), clock);   // first restore
        var damaged = Assert.Single(Directory.GetFiles(tmp.Path, "library-replaced-*.db"));
        Assert.Equal(garbage, File.ReadAllBytes(damaged));
        Assert.Equal("wal", File.ReadAllText(damaged + "-wal"));
        Assert.True(File.Exists(damaged + "-shm"));   // SQLite may rewrite the shared-memory index while the settings are read
        Assert.False(File.Exists(Path.Combine(tmp.Path, "library.db-wal")));
        Assert.False(File.Exists(Path.Combine(tmp.Path, "library.db-shm")));
        await using (await LibrarySession.OpenAsync(tmp.Path, clock, new FileStore())) { }

        // A second restore in the same second does not overwrite the first copy set aside.
        await LibraryRestore.RestoreAsync(tmp.Path, backup, new FileStore(), clock);
        Assert.Equal(2, Directory.GetFiles(tmp.Path, "library-replaced-*.db").Length);
        Assert.Equal(garbage, File.ReadAllBytes(damaged));
    }

    [Fact]
    public async Task A_failure_of_the_last_rename_puts_the_damaged_database_back_and_deletes_nothing()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore()))
        {
            await s.SaveSettingsAsync(s.Settings with { TrashDays = 13 });
            await s.Backups.CreateAsync("one");
        }

        var before = File.ReadAllBytes(Path.Combine(tmp.Path, "library.db"));
        var files = new MoveFaultStore((from, _) => from.EndsWith(".restore-tmp", StringComparison.Ordinal) ? new IOException("injected") : null);   // only the last rename fails
        await Assert.ThrowsAsync<IOException>(() => LibraryRestore.RestoreNewestAsync(tmp.Path, files, clock));

        Assert.Equal(before, File.ReadAllBytes(Path.Combine(tmp.Path, "library.db")));
        Assert.Empty(Directory.GetFiles(tmp.Path, "library-damaged-*"));
        await using var again = await LibrarySession.OpenAsync(tmp.Path, clock, new FileStore());
        Assert.Equal(13, again.Settings.TrashDays);
    }

    [Theory]
    [InlineData("-wal")]
    [InlineData("-shm")]
    public async Task A_failure_to_move_a_journal_file_puts_every_file_back_and_deletes_nothing(string failing)
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore()))
            await s.Backups.CreateAsync("good");
        var backup = Assert.Single(Directory.GetFiles(Path.Combine(tmp.Path, "backups")));

        var garbage = new byte[8192];
        Array.Fill(garbage, (byte)0x5A);
        var db = Path.Combine(tmp.Path, "library.db");
        File.WriteAllBytes(db, garbage);
        File.WriteAllText(db + "-wal", "wal");
        File.WriteAllText(db + "-shm", "shm");

        // library.db has moved to library-replaced-*.db when the journal file's move fails (an antivirus scan holds it).
        var files = new MoveFaultStore((_, to) => Path.GetFileName(to).StartsWith("library-replaced-", StringComparison.Ordinal)
            && to.EndsWith(".db" + failing, StringComparison.Ordinal) ? new IOException("injected") : null);
        await Assert.ThrowsAsync<IOException>(() => LibraryRestore.RestoreAsync(tmp.Path, backup, files, clock));

        Assert.Equal(garbage, File.ReadAllBytes(db));
        Assert.Equal("wal", File.ReadAllText(db + "-wal"));
        Assert.True(File.Exists(db + "-shm"));   // SQLite may rewrite the shared-memory index while the settings are read
        Assert.Empty(Directory.GetFiles(tmp.Path, "library-replaced-*"));
    }

    [Fact]
    public async Task No_backup_names_the_folder_it_looked_in()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        var custom = Path.Combine(tmp.Path, "elsewhere");
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore()))
            await s.SaveSettingsAsync(s.Settings with { BackupFolder = custom });

        var e = await Assert.ThrowsAsync<FileNotFoundException>(() => LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock));
        Assert.Equal(LibraryRestore.NoBackup, e.Message);
        Assert.Equal(custom, e.FileName);

        var defaults = await Assert.ThrowsAsync<FileNotFoundException>(async () =>
        {
            File.WriteAllBytes(Path.Combine(tmp.Path, "library.db"), new byte[8192]);   // unreadable: the default folder
            await LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock);
        });
        Assert.Equal(Path.Combine(tmp.Path, "backups"), defaults.FileName);
    }

    private const long Noon = 1_700_000_000_000;

    // Three backups with trash_days 11, 12 and 13, and 14 in the database itself.
    private static async Task<(string Oldest, string Middle, string Newest)> ThreeBackups(string root, FakeClock clock)
    {
        await using var s = await LibrarySession.CreateAsync(root, clock, new FileStore());
        async Task<string> At(int days)
        {
            await s.SaveSettingsAsync(s.Settings with { TrashDays = days });
            var path = await s.Backups.CreateAsync("test");
            clock.NowMs += 1000;
            return path;
        }

        var made = (await At(11), await At(12), await At(13));
        await s.SaveSettingsAsync(s.Settings with { TrashDays = 14 });
        return made;
    }

    private static async Task<int> TrashDays(string root, FakeClock clock)
    {
        await using var s = await LibrarySession.OpenAsync(root, clock, new FileStore());
        return s.Settings.TrashDays;
    }

    private static IReadOnlyList<BackupFile> Listed(string root) => BackupService.List(new FileStore(), LibraryPaths.DefaultLayout(root));

    private static string Db(string root) => Path.Combine(root, "library.db");

    private static void Run(string db, string sql)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.Cmd(sql);
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public async Task Restore_puts_the_chosen_backup_in_place()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (_, middle, _) = await ThreeBackups(tmp.Path, clock);

        var name = await LibraryRestore.RestoreAsync(tmp.Path, middle, new FileStore(), clock);

        Assert.Equal(Path.GetFileName(middle), name);
        var replaced = Assert.Single(Directory.GetFiles(tmp.Path, "library-replaced-*.db"));
        Assert.Equal("library-replaced-20231114-221323.db", Path.GetFileName(replaced));
        Assert.Empty(Directory.GetFiles(tmp.Path, "library-damaged-*"));
        Assert.Equal("14", Setting(replaced, "trash_days"));
        Assert.NotNull(Setting(Db(tmp.Path), "restored_at"));
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.restore-*"));
        Assert.Equal(12, await TrashDays(tmp.Path, clock));
    }

    [Fact]
    public async Task The_replaced_database_can_be_restored_again()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (oldest, _, _) = await ThreeBackups(tmp.Path, clock);
        await LibraryRestore.RestoreAsync(tmp.Path, oldest, new FileStore(), clock);
        Assert.Equal(11, await TrashDays(tmp.Path, clock));
        var replaced = Assert.Single(Listed(tmp.Path), b => b.Kind == BackupKind.Replaced);
        var bytes = File.ReadAllBytes(replaced.Path);
        clock.NowMs += 60_000;

        await LibraryRestore.RestoreAsync(tmp.Path, replaced.Path, new FileStore(), clock);

        Assert.Equal(14, await TrashDays(tmp.Path, clock));
        Assert.Equal(bytes, File.ReadAllBytes(replaced.Path));   // the source stays as it was
        Assert.Equal(2, Directory.GetFiles(tmp.Path, "library-replaced-*.db").Length);
    }

    [Fact]
    public async Task A_replaced_database_with_a_wal_keeps_its_last_changes()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        await ThreeBackups(tmp.Path, clock);
        var replaced = Path.Combine(tmp.Path, "library-replaced-20231114-000000.db");
        var scratch = Path.Combine(tmp.Path, "scratch.db");
        File.Copy(Db(tmp.Path), scratch);
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = scratch, Pooling = false }.ToString()))
        {
            c.Open();
            using (var cmd = c.Cmd("PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; UPDATE settings SET value='99' WHERE key='trash_days'"))
                cmd.ExecuteNonQuery();
            // Copied while the connection is open: the change is in the -wal alone, as after a crash.
            File.Copy(scratch, replaced);
            File.Copy(scratch + "-wal", replaced + "-wal");
        }

        var alone = Path.Combine(tmp.Path, "alone.db");
        File.Copy(replaced, alone);
        Assert.Equal("14", Setting(alone, "trash_days"));

        await LibraryRestore.RestoreAsync(tmp.Path, replaced, new FileStore(), clock);

        Assert.Equal(99, await TrashDays(tmp.Path, clock));
        Assert.True(File.Exists(replaced + "-wal"));
    }

    [Theory]
    [InlineData("newer", LibraryRestore.TooNew)]
    [InlineData("damaged pages", LibraryRestore.NoUsableBackup)]
    [InlineData("not a database", LibraryRestore.NoUsableBackup)]
    [InlineData("empty", LibraryRestore.NoUsableBackup)]
    [InlineData("foreign", LibraryRestore.NoUsableBackup)]
    [InlineData("foreign with a version", LibraryRestore.NoUsableBackup)]
    public async Task A_newer_or_damaged_or_foreign_file_changes_nothing(string what, string reason)
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (_, _, newest) = await ThreeBackups(tmp.Path, clock);
        if (what == "newer") Run(newest, "PRAGMA user_version = 999");
        else if (what.StartsWith("foreign", StringComparison.Ordinal))
        {
            File.Delete(newest);
            Run(newest, "CREATE TABLE notes(text)" + (what == "foreign" ? "" : "; PRAGMA user_version = 2"));
        }
        else Damage(newest, what);
        var before = File.ReadAllBytes(Db(tmp.Path));

        var e = await Assert.ThrowsAsync<InvalidDataException>(() => LibraryRestore.RestoreAsync(tmp.Path, newest, new FileStore(), clock));

        Assert.Equal(reason, e.Message);
        Assert.Equal(before, File.ReadAllBytes(Db(tmp.Path)));
        Assert.Empty(Directory.GetFiles(tmp.Path, "library-replaced-*"));
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.restore-*"));
    }

    [Fact]
    public async Task Newest_restore_passes_over_a_backup_of_a_newer_Curio()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (_, middle, newest) = await ThreeBackups(tmp.Path, clock);
        Run(newest, "PRAGMA user_version = 999");

        Assert.Equal(Path.GetFileName(middle), await LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock));
    }

    [Fact]
    public async Task An_early_backup_is_refused_and_changes_nothing()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (_, _, newest) = await ThreeBackups(tmp.Path, clock);
        Run(newest, "PRAGMA user_version = 6");
        var (database, backup) = (File.ReadAllBytes(Db(tmp.Path)), File.ReadAllBytes(newest));

        var e = await Assert.ThrowsAsync<InvalidDataException>(() => LibraryRestore.RestoreAsync(tmp.Path, newest, new FileStore(), clock));

        Assert.Equal(LibraryRestore.TooOld, e.Message);
        Assert.Equal(database, File.ReadAllBytes(Db(tmp.Path)));
        Assert.Equal(backup, File.ReadAllBytes(newest));
        Assert.Empty(Directory.GetFiles(tmp.Path, "library-replaced-*"));
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.restore-*"));
    }

    [Fact]
    public async Task Repairing_passes_over_an_early_backup()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (_, middle, newest) = await ThreeBackups(tmp.Path, clock);
        Run(newest, "PRAGMA user_version = 6");

        Assert.Equal(Path.GetFileName(middle), await LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock));
        Assert.Equal(12, await TrashDays(tmp.Path, clock));
    }

    [Fact]
    public async Task Only_listed_files_are_accepted()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (oldest, _, _) = await ThreeBackups(tmp.Path, clock);
        var elsewhere = Path.Combine(tmp.Path, "library-20231114-000000.db");   // a backup's name outside the backup folder
        File.Copy(oldest, elsewhere);
        var before = File.ReadAllBytes(Db(tmp.Path));

        foreach (var path in new[] { elsewhere, Db(tmp.Path), Path.Combine(tmp.Path, "backups", "library-20000101-000000.db") })
        {
            var e = await Assert.ThrowsAsync<FileNotFoundException>(() => LibraryRestore.RestoreAsync(tmp.Path, path, new FileStore(), clock));
            Assert.Equal(LibraryRestore.NoBackup, e.Message);
        }

        Assert.Equal(before, File.ReadAllBytes(Db(tmp.Path)));
        Assert.Empty(Directory.GetFiles(tmp.Path, "library-replaced-*"));
    }

    [Fact]
    public async Task A_backup_from_before_a_folder_move_uses_todays_folders()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var files = Path.Combine(tmp.Path, "files-now");
        var backups = Path.Combine(tmp.Path, "backups-now");
        string old;
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore()))
            old = await s.Backups.CreateAsync("before");
        // The backup was taken before the folders changed, with a move under way.
        Run(old, "INSERT INTO settings(key, value) VALUES('files_root_move_pending', '/nowhere')");
        Run(Db(tmp.Path), $"INSERT INTO settings(key, value) VALUES('files_root', '{files}'), ('backup_folder', '{backups}')");
        Directory.CreateDirectory(backups);
        var moved = Path.Combine(backups, Path.GetFileName(old));
        File.Move(old, moved);
        clock.NowMs += 1000;

        await LibraryRestore.RestoreAsync(tmp.Path, moved, new FileStore(), clock);

        Assert.Equal(files, Setting(Db(tmp.Path), "files_root"));
        Assert.Equal(backups, Setting(Db(tmp.Path), "backup_folder"));
        Assert.Null(Setting(Db(tmp.Path), "files_root_move_pending"));
        Assert.Null(Setting(Db(tmp.Path), "restored_move"));
    }

    [Fact]
    public async Task A_folder_unset_today_is_unset_after_the_restore()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (oldest, _, _) = await ThreeBackups(tmp.Path, clock);
        Run(oldest, "INSERT INTO settings(key, value) VALUES('files_root', '/gone/files'), ('backup_folder', '/gone/backups')");

        await LibraryRestore.RestoreAsync(tmp.Path, oldest, new FileStore(), clock);

        Assert.Null(Setting(Db(tmp.Path), "files_root"));
        Assert.Null(Setting(Db(tmp.Path), "backup_folder"));
    }

    [Fact]
    public async Task Over_a_database_that_cannot_be_read_the_backups_folders_stay()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (_, _, newest) = await ThreeBackups(tmp.Path, clock);
        Run(newest, "INSERT INTO settings(key, value) VALUES('files_root', '/then/files')");
        File.WriteAllText(Db(tmp.Path), new string('x', 5000));

        await LibraryRestore.RestoreAsync(tmp.Path, newest, new FileStore(), clock);

        Assert.Equal("/then/files", Setting(Db(tmp.Path), "files_root"));
    }

    // The last rename fails and everything moved is put back: the prepared copy stays beside a healthy library.
    private static async Task FailedAtTheLastRename(string root, string backup, FakeClock clock)
    {
        var files = new MoveFaultStore((from, _) => from.EndsWith(".restore-tmp", StringComparison.Ordinal) ? new IOException("injected") : null);
        await Assert.ThrowsAsync<IOException>(() => LibraryRestore.RestoreAsync(root, backup, files, clock));
        Assert.True(File.Exists(Db(root) + ".restore-tmp"));
    }

    [Fact]
    public async Task A_copy_left_by_a_restore_that_was_put_back_is_never_installed()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (oldest, _, _) = await ThreeBackups(tmp.Path, clock);
        await FailedAtTheLastRename(tmp.Path, oldest, clock);
        File.Delete(Db(tmp.Path));   // lost for another reason
        File.WriteAllText(Db(tmp.Path) + "-wal", "wal");

        await Assert.ThrowsAsync<FileNotFoundException>(() => LibrarySession.OpenAsync(tmp.Path, clock, new FileStore()));

        Assert.False(File.Exists(Db(tmp.Path)));
        Assert.Equal("wal", File.ReadAllText(Db(tmp.Path) + "-wal"));
        Assert.Empty(Directory.GetFiles(tmp.Path, "library-replaced-*"));
    }

    [Fact]
    public async Task A_copy_left_beside_the_database_is_deleted_at_the_next_open()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (oldest, _, _) = await ThreeBackups(tmp.Path, clock);
        await FailedAtTheLastRename(tmp.Path, oldest, clock);

        Assert.Equal(14, await TrashDays(tmp.Path, clock));

        Assert.Empty(Directory.GetFiles(tmp.Path, "*.restore-*"));
    }

    // The app dies after the copy and before it is marked: the source's own row must not pass it off as finished.
    [Fact]
    public async Task A_copy_that_was_never_marked_is_not_installed_because_of_a_row_its_source_carried()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (oldest, _, _) = await ThreeBackups(tmp.Path, clock);
        const string aside = "library-replaced-20231101-000000.db";
        File.Copy(oldest, Path.Combine(tmp.Path, aside));
        Run(oldest, $"INSERT INTO settings(key, value) VALUES('restored_aside', '{aside}')");
        var dies = new HookStore { OnFlush = () => throw new IOException("power cut"), OnDelete = _ => throw new IOException("power cut") };
        await Assert.ThrowsAsync<IOException>(() => LibraryRestore.RestoreAsync(tmp.Path, oldest, dies, clock));
        Assert.Single(Directory.GetFiles(tmp.Path, "*.restore-*"));
        File.Delete(Db(tmp.Path));

        await Assert.ThrowsAsync<FileNotFoundException>(() => LibrarySession.OpenAsync(tmp.Path, clock, new FileStore()));

        Assert.False(File.Exists(Db(tmp.Path)));
    }

    [Fact]
    public async Task The_row_that_marks_a_copy_is_gone_once_the_library_is_open()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (oldest, _, _) = await ThreeBackups(tmp.Path, clock);
        await LibraryRestore.RestoreAsync(tmp.Path, oldest, new FileStore(), clock);
        Assert.NotNull(Setting(Db(tmp.Path), "restored_aside"));
        clock.NowMs += 1000;

        string backup;
        await using (var s = await LibrarySession.OpenAsync(tmp.Path, clock, new FileStore())) backup = await s.Backups.CreateAsync("after");

        Assert.Null(Setting(Db(tmp.Path), "restored_aside"));
        Assert.Null(Setting(backup, "restored_aside"));
    }

    // library.db with its last change in the -wal alone, as after a crash.
    private static void LeaveChangeInWal(string root)
    {
        var scratch = Path.Combine(root, "scratch.db");
        File.Copy(Db(root), scratch);
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = scratch, Pooling = false }.ToString());
        c.Open();
        using (var cmd = c.Cmd("PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; UPDATE settings SET value='99' WHERE key='trash_days'"))
            cmd.ExecuteNonQuery();
        File.Copy(scratch, Db(root), overwrite: true);
        File.Copy(scratch + "-wal", Db(root) + "-wal", overwrite: true);
    }

    [Fact]
    public async Task A_database_whose_wal_cannot_be_put_back_stays_aside_and_the_next_open_finishes()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (oldest, _, _) = await ThreeBackups(tmp.Path, clock);
        LeaveChangeInWal(tmp.Path);
        var files = new MoveFaultStore((from, to) =>
            from.EndsWith(".restore-tmp", StringComparison.Ordinal) || Path.GetFileName(to) == "library.db-wal" ? new IOException("held") : null);

        var e = await Assert.ThrowsAsync<RestoreUnfinishedException>(() => LibraryRestore.RestoreAsync(tmp.Path, oldest, files, clock));

        Assert.Equal(Path.GetFileName(oldest), e.Backup);
        Assert.False(File.Exists(Db(tmp.Path)));
        var replaced = Assert.Single(Directory.GetFiles(tmp.Path, "library-replaced-*.db"));
        Assert.True(File.Exists(replaced + "-wal"));
        Assert.Equal(11, await TrashDays(tmp.Path, clock));
        clock.NowMs += 60_000;
        await LibraryRestore.RestoreAsync(tmp.Path, replaced, new FileStore(), clock);
        Assert.Equal(99, await TrashDays(tmp.Path, clock));
    }

    // A read that fails for another reason than damage must not pass for "nothing to take over".
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_database_that_cannot_be_read_for_another_reason_than_damage_stops_the_restore(bool afterTheBackupFolderWasRead)
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (oldest, _, _) = await ThreeBackups(tmp.Path, clock);
        var before = File.ReadAllBytes(Db(tmp.Path));
        void Block()   // SQLite cannot open its journal
        {
            File.Delete(Db(tmp.Path) + "-wal");   // empty: a read-only open leaves it behind
            Directory.CreateDirectory(Db(tmp.Path) + "-wal");
        }

        var files = new HookStore();
        if (afterTheBackupFolderWasRead) files.OnList = _ => Block();
        else Block();

        await Assert.ThrowsAsync<SqliteException>(() => LibraryRestore.RestoreNewestAsync(tmp.Path, files, clock));

        Assert.Equal(before, File.ReadAllBytes(Db(tmp.Path)));
        Assert.Empty(Directory.GetFiles(tmp.Path, "library-damaged-*"));
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.restore-*"));
    }

    [Fact]
    public async Task A_failure_while_preparing_leaves_no_partial_copy()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (oldest, _, _) = await ThreeBackups(tmp.Path, clock);
        var full = new HookStore { OnFlush = () => throw new IOException("disk full") };

        var e = await Assert.ThrowsAsync<IOException>(() => LibraryRestore.RestoreAsync(tmp.Path, oldest, full, clock));

        Assert.Equal("disk full", e.Message);
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.restore-*"));
    }

    private sealed class HookStore : IFileStore
    {
        private readonly FileStore _inner = new();

        public Action? OnFlush { get; init; }

        public Action<string>? OnDelete { get; init; }

        public Action<string>? OnList { get; set; }

        public Stream OpenRead(string path) => _inner.OpenRead(path);
        public Stream CreateNew(string path) => _inner.CreateNew(path);

        public void Flush(Stream stream)
        {
            OnFlush?.Invoke();
            _inner.Flush(stream);
        }

        public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);

        public void Delete(string path)
        {
            OnDelete?.Invoke(path);
            _inner.Delete(path);
        }

        public bool Exists(string path) => _inner.Exists(path);
        public FileStat? Stat(string path) => _inner.Stat(path);

        public IEnumerable<FileStat> Enumerate(string directory)
        {
            OnList?.Invoke(directory);
            return _inner.Enumerate(directory);
        }

        public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
        public bool IsLink(string path) => _inner.IsLink(path);
        public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);
    }

    // The app dies (or nothing can be moved any more) after library.db took its new name and before the copy took its place.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_restore_cut_short_between_its_renames_is_finished_at_the_next_open(bool withWal)
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (oldest, _, _) = await ThreeBackups(tmp.Path, clock);
        if (withWal) File.WriteAllText(Db(tmp.Path) + "-wal", "wal");
        var cut = false;
        // Only library.db's own rename works: the next one fails, and so does every attempt to put things back.
        var moves = new MoveFaultStore((from, to) =>
        {
            if (!cut && Path.GetFileName(from) is "library.db" or "library.db.restore-copy") return null;
            cut = true;
            return new IOException("power cut");
        });
        await Assert.ThrowsAsync<RestoreUnfinishedException>(() => LibraryRestore.RestoreAsync(tmp.Path, oldest, moves, clock));
        Assert.False(File.Exists(Db(tmp.Path)));

        Assert.Equal(11, await TrashDays(tmp.Path, clock));

        var replaced = Assert.Single(Directory.GetFiles(tmp.Path, "library-replaced-*.db"));
        if (withWal) Assert.Equal("wal", File.ReadAllText(replaced + "-wal"));
        else Assert.Equal("14", Setting(replaced, "trash_days"));
    }

    [Fact]
    public async Task A_half_copied_temporary_file_is_never_taken_for_the_database()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        await ThreeBackups(tmp.Path, clock);
        File.Move(Db(tmp.Path), Path.Combine(tmp.Path, "kept.db"));
        File.WriteAllText(Db(tmp.Path) + ".restore-tmp", "half a copy");

        await Assert.ThrowsAsync<FileNotFoundException>(() => LibrarySession.OpenAsync(tmp.Path, clock, new FileStore()));

        Assert.False(File.Exists(Db(tmp.Path)));
    }

    // ---- going back: a library a newer Curio has had

    // A backup made before the update, in the configured folder; then the library is a newer Curio's.
    private static async Task<(string Root, string Configured, string Before)> TooNewLibrary(TempDir tmp, FakeClock clock)
    {
        var root = Path.Combine(tmp.Path, "lib");
        var configured = Path.Combine(tmp.Path, "drive");
        string before;
        await using (var s = await LibrarySession.CreateAsync(root, clock, new FileStore(), "0.1.0"))
        {
            await s.SaveSettingsAsync(s.Settings with { BackupFolder = configured, TrashDays = 11 });
            before = s.Backups.Create("before update", "0.2.0");
            await s.SaveSettingsAsync(s.Settings with { TrashDays = 12 });
        }

        Run(Db(root), "PRAGMA user_version = 8");
        clock.NowMs += 60_000;
        return (root, configured, before);
    }

    [Fact]
    public async Task A_library_that_is_too_new_can_be_replaced_by_a_backup()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (root, configured, before) = await TooNewLibrary(tmp, clock);
        await Assert.ThrowsAsync<DatabaseTooNewException>(() => LibrarySession.OpenAsync(root, clock, new FileStore()));

        var name = await LibraryRestore.RestoreAsync(root, before, new FileStore(), clock);

        Assert.Equal(Path.GetFileName(before), name);
        var replaced = Assert.Single(Directory.GetFiles(root, "library-replaced-*.db"));
        Assert.Equal("12", Setting(replaced, "trash_days"));
        Assert.NotNull(Setting(Db(root), "restored_at"));
        await using var s = await LibrarySession.OpenAsync(root, clock, new FileStore(), () => { }, "0.1.0");
        Assert.Equal((11, configured), (s.Settings.TrashDays, s.Settings.BackupFolder));
    }

    [Fact]
    public async Task The_backups_of_a_closed_library_are_listed()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (root, configured, before) = await TooNewLibrary(tmp, clock);
        var fallback = Path.Combine(root, "backups", "library-before-0.1.5-20200101-000000.db");
        Directory.CreateDirectory(Path.GetDirectoryName(fallback)!);
        File.Copy(before, fallback);
        File.AppendAllText(fallback, "x");   // another size: another backup

        var listed = LibraryRestore.List(root, new FileStore());

        Assert.Equal([before, fallback], listed.Select(b => b.Path));
        Assert.Null(LibraryRestore.BackupFolderAway(root, new FileStore()));
        Directory.Delete(configured, recursive: true);
        Assert.Equal([fallback], LibraryRestore.List(root, new FileStore()).Select(b => b.Path));
        Assert.Equal(configured, LibraryRestore.BackupFolderAway(root, new FileStore()));
    }

    [Theory]
    [InlineData("PRAGMA user_version = 8", LibraryRestore.TooNew)]
    [InlineData("PRAGMA user_version = 6", LibraryRestore.TooOld)]
    public async Task A_backup_that_is_too_new_as_well_is_refused_and_changes_nothing(string sql, string reason)
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (root, _, before) = await TooNewLibrary(tmp, clock);
        Run(before, sql);
        var database = File.ReadAllBytes(Db(root));

        var e = await Assert.ThrowsAsync<InvalidDataException>(() => LibraryRestore.RestoreAsync(root, before, new FileStore(), clock));

        Assert.Equal(reason, e.Message);
        Assert.Equal(database, File.ReadAllBytes(Db(root)));
        Assert.Empty(Directory.GetFiles(root, "library-replaced-*"));
        Assert.Empty(Directory.GetFiles(root, "*.restore-*"));
    }

    [Fact]
    public async Task A_restore_that_fails_half_way_leaves_the_too_new_library()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (root, _, before) = await TooNewLibrary(tmp, clock);
        var database = File.ReadAllBytes(Db(root));

        await Assert.ThrowsAsync<IOException>(() => LibraryRestore.RestoreAsync(root, before, new CopyNeverArrives(), clock));

        Assert.Equal(database, File.ReadAllBytes(Db(root)));
        Assert.Empty(Directory.GetFiles(root, "library-replaced-*"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Restore_newest_takes_the_newest_of_both_folders(bool newestInDefault)
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var root = Path.Combine(tmp.Path, "lib");
        var configured = Path.Combine(tmp.Path, "drive");
        string older, newer;
        await using (var s = await LibrarySession.CreateAsync(root, clock, new FileStore()))
        {
            await s.SaveSettingsAsync(s.Settings with { BackupFolder = configured });
            older = s.Backups.Create("daily");
            clock.NowMs += 60_000;
            newer = s.Backups.Create("before update", "0.2.0");
        }

        var moved = newestInDefault ? newer : older;
        Directory.CreateDirectory(Path.Combine(root, "backups"));
        File.Move(moved, Path.Combine(root, "backups", Path.GetFileName(moved)));

        Assert.Equal(Path.GetFileName(newer), await LibraryRestore.RestoreNewestAsync(root, new FileStore(), clock));
    }

    [Fact]
    public async Task With_the_backup_folder_away_restore_newest_takes_nothing_by_itself()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(Noon);
        var (root, configured, before) = await TooNewLibrary(tmp, clock);
        Run(Db(root), "PRAGMA user_version = 7");
        Directory.CreateDirectory(Path.Combine(root, "backups"));
        File.Move(before, Path.Combine(root, "backups", Path.GetFileName(before)));
        Directory.Delete(configured, recursive: true);
        var database = File.ReadAllBytes(Db(root));

        var e = await Assert.ThrowsAsync<FileNotFoundException>(() => LibraryRestore.RestoreNewestAsync(root, new FileStore(), clock));

        Assert.Equal((LibraryRestore.FolderAway, configured), (e.Message, e.FileName));
        Assert.Equal(database, File.ReadAllBytes(Db(root)));
        Assert.Empty(Directory.GetFiles(root, "library-damaged-*"));
    }

    // The checked copy cannot take the database's name, after the database was set aside.
    private sealed class CopyNeverArrives : IFileStore
    {
        private readonly FileStore _inner = new();

        public void MoveAtomic(string from, string to)
        {
            if (from.EndsWith(".restore-tmp", StringComparison.Ordinal)) throw new IOException("held by another program");
            _inner.MoveAtomic(from, to);
        }

        public void Flush(Stream stream) => _inner.Flush(stream);
        public Stream OpenRead(string path) => _inner.OpenRead(path);
        public Stream CreateNew(string path) => _inner.CreateNew(path);
        public void Delete(string path) => _inner.Delete(path);
        public bool Exists(string path) => _inner.Exists(path);
        public FileStat? Stat(string path) => _inner.Stat(path);
        public IEnumerable<FileStat> Enumerate(string directory) => _inner.Enumerate(directory);
        public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
        public bool IsLink(string path) => _inner.IsLink(path);
        public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);
    }
}
