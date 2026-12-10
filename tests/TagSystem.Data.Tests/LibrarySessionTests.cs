using Microsoft.Data.Sqlite;
using TagSystem.Core.Library;
using TagSystem.Data.Library;
using TagSystem.Media.Files;

namespace TagSystem.Data.Tests;

public class LibrarySessionTests
{
    [Fact]
    public async Task Create_open_and_lock()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore()))
        {
            await s.SaveSettingsAsync(s.Settings with { NearMatchDistance = 6 });
            await Assert.ThrowsAsync<LibraryInUseException>(() => LibrarySession.OpenAsync(tmp.Path, clock, new FileStore()));
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, clock, new FileStore());
        Assert.Equal(6, again.Settings.NearMatchDistance);
        Assert.Equal(Path.Combine(tmp.Path, "files"), again.Layout.FilesRoot);
    }

    [Fact]
    public async Task Create_refuses_an_existing_library_and_releases_the_lock()
    {
        using var tmp = new TempDir();
        await using (await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore())) { }
        await Assert.ThrowsAsync<InvalidOperationException>(() => LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()));
        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore());
    }

    [Fact]
    public async Task Open_of_a_missing_library_fails_without_creating_files()
    {
        using var tmp = new TempDir();
        await Assert.ThrowsAsync<FileNotFoundException>(() => LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore()));
        Assert.Empty(Directory.GetFileSystemEntries(tmp.Path));
    }

    [Fact]
    public async Task A_stale_lock_file_does_not_block_opening()
    {
        using var tmp = new TempDir();
        await using (await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore())) { }
        File.WriteAllText(Path.Combine(tmp.Path, "library.lock"), "left behind by a crash");
        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore());
    }

    [Fact]
    public async Task Disposed_session_leaves_no_files_open()
    {
        using var tmp = new TempDir();
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()))
            await s.Backups.CreateAsync("test");
        // Moving the library folder must work once the session is disposed (no open handles).
        var moved = tmp.Path + "-moved";
        Directory.Move(tmp.Path, moved);
        Directory.Move(moved, tmp.Path);
    }

    [Fact]
    public async Task Pending_migration_on_a_non_empty_database_writes_one_backup_first()
    {
        using var tmp = new TempDir();
        var db = Path.Combine(tmp.Path, "library.db");
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE legacy(x INTEGER); INSERT INTO legacy VALUES (42);";
            cmd.ExecuteNonQuery();
        }

        await using var s = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(1_700_000_000_000), new FileStore());
        var backups = Directory.GetFiles(s.Layout.BackupFolder);
        Assert.Single(backups);
        Assert.Equal(1, s.Db.UserVersion);

        using var b = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backups[0], Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        b.Open();
        using var q = b.CreateCommand();
        q.CommandText = "SELECT x FROM legacy";
        Assert.Equal(42L, q.ExecuteScalar());
        q.CommandText = "PRAGMA user_version";
        Assert.Equal(0L, q.ExecuteScalar());
    }

    [Fact]
    public async Task Fresh_library_writes_no_backup_and_no_daily_backup_at_open()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore());
        Assert.False(Directory.Exists(s.Layout.BackupFolder) && Directory.GetFiles(s.Layout.BackupFolder).Length > 0);
    }

    [Fact]
    public async Task Settings_round_trip_all_fields_and_ignore_unknown_keys_and_bad_values()
    {
        using var tmp = new TempDir();
        var custom = new LibrarySettings
        {
            FilesRoot = Path.Combine(tmp.Path, "elsewhere"),
            BackupFolder = Path.Combine(tmp.Path, "bk"),
            NearMatchDistance = 3,
            LowDetailFloor = 0.125,
            PixelLimit = 5,
            AnimationWorkCap = 6,
            TrashDays = 9,
            RememberDeleted = false,
            DeleteOriginalsDefault = true,
        };
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()))
        {
            await s.SaveSettingsAsync(custom);
            await s.Db.Writer.RunAsync((c, tx) =>
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO settings(key,value) VALUES('future_key','x'); UPDATE settings SET value='garbage' WHERE key='trash_days'";
                return cmd.ExecuteNonQuery();
            }, TestContext.Current.CancellationToken);
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore());
        Assert.Equal(custom with { TrashDays = 30 }, again.Settings);
        Assert.Equal(custom.FilesRoot, again.Layout.FilesRoot);
        Assert.Equal(custom.BackupFolder, again.Layout.BackupFolder);
    }
}

public sealed class FakeClock(long now) : TagSystem.Core.Time.IClock
{
    public long NowMs { get; set; } = now;
}
