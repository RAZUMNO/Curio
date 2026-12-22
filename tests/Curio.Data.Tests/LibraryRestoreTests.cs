using Microsoft.Data.Sqlite;
using Curio.Data.Library;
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
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.restore-tmp"));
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
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.restore-tmp*"));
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
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.restore-tmp*"));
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
    public async Task A_database_that_cannot_be_read_still_restores_from_the_default_folder_and_its_journal_files_travel_with_it()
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

        await LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock);   // first restore
        var damaged = Assert.Single(Directory.GetFiles(tmp.Path, "library-damaged-*.db"));
        Assert.Equal(garbage, File.ReadAllBytes(damaged));
        Assert.Equal("wal", File.ReadAllText(damaged + "-wal"));
        Assert.True(File.Exists(damaged + "-shm"));   // SQLite may rewrite the shared-memory index while the settings are read
        Assert.False(File.Exists(Path.Combine(tmp.Path, "library.db-wal")));
        Assert.False(File.Exists(Path.Combine(tmp.Path, "library.db-shm")));
        await using (await LibrarySession.OpenAsync(tmp.Path, clock, new FileStore())) { }

        // A second restore in the same second does not overwrite the first damaged copy.
        await LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock);
        Assert.Equal(2, Directory.GetFiles(tmp.Path, "library-damaged-*.db").Length);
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

        var garbage = new byte[8192];
        Array.Fill(garbage, (byte)0x5A);
        var db = Path.Combine(tmp.Path, "library.db");
        File.WriteAllBytes(db, garbage);
        File.WriteAllText(db + "-wal", "wal");
        File.WriteAllText(db + "-shm", "shm");

        // library.db has moved to library-damaged-*.db when the journal file's move fails (an antivirus scan holds it).
        var files = new MoveFaultStore((_, to) => Path.GetFileName(to).StartsWith("library-damaged-", StringComparison.Ordinal)
            && to.EndsWith(".db" + failing, StringComparison.Ordinal) ? new IOException("injected") : null);
        await Assert.ThrowsAsync<IOException>(() => LibraryRestore.RestoreNewestAsync(tmp.Path, files, clock));

        Assert.Equal(garbage, File.ReadAllBytes(db));
        Assert.Equal("wal", File.ReadAllText(db + "-wal"));
        Assert.True(File.Exists(db + "-shm"));   // SQLite may rewrite the shared-memory index while the settings are read
        Assert.Empty(Directory.GetFiles(tmp.Path, "library-damaged-*"));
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
}
