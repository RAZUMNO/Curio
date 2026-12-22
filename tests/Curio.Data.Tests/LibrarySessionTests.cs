using Microsoft.Data.Sqlite;
using Curio.Core.Library;
using Curio.Data.Library;
using Curio.Data.Migrations;
using Curio.Data.Sql;
using Curio.Media.Files;

namespace Curio.Data.Tests;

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
        // Moving the library folder must work once the session is disposed (no open handles). Linux lets you rename a
        // folder that has open files, so this check only bites on Windows; on Linux it is a smoke test.
        var moved = tmp.Path + "-moved";
        Directory.Move(tmp.Path, moved);
        Directory.Move(moved, tmp.Path);
    }

    [Fact]
    public async Task Thumbs_db_is_created_with_the_library_and_kept_across_opens()
    {
        using var tmp = new TempDir();
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()))
        {
            Assert.Equal(s.Layout.ThumbsDb, s.Thumbs.Db.Path);
            Assert.Equal(1, s.Thumbs.Db.UserVersion);
            await s.Thumbs.PutAsync(1, Curio.Core.Thumbs.ThumbKind.T256, new Curio.Core.Thumbs.EncodedThumb([1], 1, 1), "k");
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore());
        Assert.NotNull(again.Thumbs.Get(1, Curio.Core.Thumbs.ThumbKind.T256));
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("too_new")]
    [InlineData("failed_migration")]
    public async Task Corrupt_thumbs_db_is_recreated(string damage)
    {
        using var tmp = new TempDir();
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()))
        {
            await s.Thumbs.PutAsync(1, Curio.Core.Thumbs.ThumbKind.T256, new Curio.Core.Thumbs.EncodedThumb([1], 1, 1), "k");
            await s.Db.Writer.RunAsync((c, tx) => c.Cmd("INSERT INTO settings(key, value) VALUES('near_match_distance', '5')", tx).RunNonQuery(),
                TestContext.Current.CancellationToken);
        }

        var thumbs = Path.Combine(tmp.Path, "thumbs.db");
        if (damage == "garbage")
        {
            await File.WriteAllBytesAsync(thumbs, Enumerable.Repeat((byte)0x5A, 8192).ToArray(), TestContext.Current.CancellationToken);
            await File.WriteAllBytesAsync(thumbs + "-wal", Enumerable.Repeat((byte)0x33, 100).ToArray(), TestContext.Current.CancellationToken);
        }
        else if (damage == "too_new")
        {
            await using var db = new SqliteDatabase(thumbs);
            using var c = db.OpenReader();
            c.Cmd("PRAGMA user_version = 99").RunNonQuery();
        }
        else
        {
            // Version 0 with a table in the way: 0001 fails (SQLITE_ERROR "table thumbs already exists").
            File.Delete(thumbs);
            await using var db = new SqliteDatabase(thumbs);
            using var c = db.OpenReader();
            c.Cmd("CREATE TABLE thumbs(x)").RunNonQuery();
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore());
        Assert.Equal(5, again.Settings.NearMatchDistance);   // library.db untouched
        Assert.Equal(1, again.Thumbs.Db.UserVersion);
        Assert.Null(again.Thumbs.Get(1, Curio.Core.Thumbs.ThumbKind.T256));
        await again.Thumbs.PutAsync(2, Curio.Core.Thumbs.ThumbKind.T256, new Curio.Core.Thumbs.EncodedThumb([2], 1, 1), "k");
        Assert.NotNull(again.Thumbs.Get(2, Curio.Core.Thumbs.ThumbKind.T256));
    }

    [Fact]
    public async Task Open_reports_a_pending_migration_before_the_pre_migration_backup()
    {
        using var tmp = new TempDir();
        await using (await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore())) { }

        var backups = Path.Combine(tmp.Path, "backups");
        var reported = 0;
        var backupsWhenReported = -1;
        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(1_700_000_000_000), new FileStore(),
            (_, beforeFirstMigration) => { beforeFirstMigration(); return 2; },
            () =>
            {
                reported++;
                backupsWhenReported = Directory.Exists(backups) ? Directory.GetFiles(backups).Length : 0;
            });
        Assert.Equal(1, reported);
        Assert.Equal(0, backupsWhenReported);            // reported first, then the backup is written
        Assert.Single(Directory.GetFiles(backups));
    }

    [Fact]
    public async Task Open_without_pending_migrations_does_not_report_migrating()
    {
        using var tmp = new TempDir();
        await using (await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore())) { }
        var reported = 0;
        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore(), () => reported++);
        Assert.Equal(0, reported);
    }

    /// <summary>
    /// Overwrites the root pages of <paramref name="table"/> and of its indexes with bytes no page type has, so reading them
    /// fails with SQLITE_CORRUPT while the rest of the file opens. The database must be closed (its WAL checkpointed).
    /// </summary>
    internal static void OverwriteTablePages(string dbPath, string table)
    {
        long pageSize;
        var roots = new List<long>();
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString()))
        {
            c.Open();
            pageSize = (long)c.Cmd("PRAGMA page_size").RunScalar()!;
            using var cmd = c.Cmd("SELECT rootpage FROM sqlite_master WHERE tbl_name=$t AND rootpage > 0").P("$t", table);
            using var r = cmd.ExecuteReader();
            while (r.Read()) roots.Add(r.GetInt64(0));
        }

        Assert.False(File.Exists(dbPath + "-wal") && new FileInfo(dbPath + "-wal").Length > 0, "the WAL still holds pages");
        using var f = new FileStream(dbPath, FileMode.Open, FileAccess.Write);
        var garbage = Enumerable.Repeat((byte)0xFF, (int)pageSize).ToArray();
        foreach (var page in roots)
        {
            f.Position = (page - 1) * pageSize;
            f.Write(garbage);
        }
    }

    [Fact]
    public async Task A_thumbs_db_that_cannot_be_opened_for_now_fails_the_open_and_is_kept()
    {
        using var tmp = new TempDir();
        await using (await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()))
        {
        }

        // A directory where thumbs.db belongs: SQLite cannot open it (SQLITE_CANTOPEN), which is not damage to the file.
        var thumbs = Path.Combine(tmp.Path, "thumbs.db");
        File.Delete(thumbs);
        Directory.CreateDirectory(thumbs);

        var e = await Assert.ThrowsAsync<SqliteException>(() => LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore()));
        Assert.Equal(14, e.SqliteErrorCode);   // SQLITE_CANTOPEN
        Assert.True(Directory.Exists(thumbs));

        // The failed open let go of the library: once the cause is gone it opens.
        Directory.Delete(thumbs);
        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore());
        Assert.Equal(1, again.Thumbs.Db.UserVersion);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_transient_thumbs_db_error_is_retried_once_and_never_deletes_the_file(int failures)
    {
        using var tmp = new TempDir();
        var thumbs = tmp.File("thumbs.db");
        var clock = new FakeClock(0);
        var files = new FileStore();
        await using (var store = await Curio.Data.Thumbs.ThumbnailStore.OpenAsync(thumbs, clock, files))
            await store.PutAsync(1, Curio.Core.Thumbs.ThumbKind.T256, new Curio.Core.Thumbs.EncodedThumb([1], 1, 1), "k");

        var calls = 0;
        Task<Curio.Data.Thumbs.ThumbnailStore> Open() =>
            ++calls <= failures
                ? Task.FromException<Curio.Data.Thumbs.ThumbnailStore>(new SqliteException("disk I/O error", 10))   // SQLITE_IOERR
                : Curio.Data.Thumbs.ThumbnailStore.OpenAsync(thumbs, clock, files);

        if (failures == 1)
        {
            await using var opened = await LibrarySession.OpenThumbsAsync(thumbs, clock, files, Open);
            Assert.NotNull(opened.Get(1, Curio.Core.Thumbs.ThumbKind.T256));
        }
        else
        {
            var e = await Assert.ThrowsAsync<SqliteException>(() => LibrarySession.OpenThumbsAsync(thumbs, clock, files, Open));
            Assert.Equal(10, e.SqliteErrorCode);
            await using var kept = await Curio.Data.Thumbs.ThumbnailStore.OpenAsync(thumbs, clock, files);
            Assert.NotNull(kept.Get(1, Curio.Core.Thumbs.ThumbKind.T256));
        }

        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Closing_the_library_flushes_thumbnail_touches_and_leaves_nothing_open()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(10);
        LibrarySession? s = null;
        await TempDir.AssertClosesWithFinalizersHeldAsync(tmp.Path,
            async () =>
            {
                s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore());
                await s.Thumbs.PutAsync(1, Curio.Core.Thumbs.ThumbKind.T768, new Curio.Core.Thumbs.EncodedThumb([1], 1, 1), "k");
                clock.NowMs = 20;
                s.Thumbs.Touch(1, Curio.Core.Thumbs.ThumbKind.T768);
                _ = s.Thumbs.Get(1, Curio.Core.Thumbs.ThumbKind.T768);
                _ = s.Thumbs.Size();
            },
            async () => await s!.DisposeAsync());

        await using var db = new SqliteDatabase(Path.Combine(tmp.Path, "thumbs.db"));
        using var c = db.OpenReader();
        Assert.Equal(20L, (long)c.Cmd("SELECT last_access FROM thumbs WHERE file_id=1").RunScalar()!);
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
        Assert.Equal(LatestLibraryVersion(), s.Db.UserVersion);

        using var b = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backups[0], Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        b.Open();
        using var q = b.CreateCommand();
        q.CommandText = "SELECT x FROM legacy";
        Assert.Equal(42L, q.ExecuteScalar());
        q.CommandText = "PRAGMA user_version";
        Assert.Equal(0L, q.ExecuteScalar());
    }

    [Fact]
    public async Task Opening_an_up_to_date_library_writes_no_backup_even_days_later()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using (await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore())) { }
        clock.NowMs += 2L * 24 * 3600 * 1000;
        await using var s = await LibrarySession.OpenAsync(tmp.Path, clock, new FileStore());
        Assert.True(s.Backups.IsDailyDue());
        Assert.False(Directory.Exists(s.Layout.BackupFolder) && Directory.GetFiles(s.Layout.BackupFolder).Length > 0);
    }

    [Fact]
    public async Task Pre_migration_backup_goes_to_the_configured_backup_folder()
    {
        using var tmp = new TempDir();
        var custom = Path.Combine(tmp.Path, "custom-backups");
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()))
            await s.SaveSettingsAsync(s.Settings with { BackupFolder = custom });

        var migrated = 0;
        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(1_700_000_000_000), new FileStore(),
            (_, beforeFirstMigration) => { beforeFirstMigration(); migrated++; return 2; });
        Assert.Equal(1, migrated);
        Assert.Single(Directory.GetFiles(custom));
        Assert.False(Directory.Exists(Path.Combine(tmp.Path, "backups")) && Directory.GetFiles(Path.Combine(tmp.Path, "backups")).Length > 0);
    }

    [Fact]
    public async Task Pre_migration_backup_uses_the_default_folder_when_the_configured_one_is_not_a_full_path()
    {
        using var tmp = new TempDir();
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()))
        {
            await s.Db.Writer.RunAsync((c, tx) =>
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO settings(key,value) VALUES('backup_folder','relative/dir')";
                return cmd.ExecuteNonQuery();
            }, TestContext.Current.CancellationToken);
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(1_700_000_000_000), new FileStore(),
            (_, beforeFirstMigration) => { beforeFirstMigration(); return 2; });
        Assert.Single(Directory.GetFiles(Path.Combine(tmp.Path, "backups")));
        Assert.False(Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "relative")));
    }

    [Fact]
    public async Task A_failed_create_leaves_nothing_behind_and_can_be_retried()
    {
        using var tmp = new TempDir();
        var root = Path.Combine(tmp.Path, "newlib");
        var failing = new EnsureDirectoryFaultStore(d => d.EndsWith(".staging", StringComparison.Ordinal));
        await Assert.ThrowsAsync<IOException>(() => LibrarySession.CreateAsync(root, new FakeClock(0), failing));
        Assert.False(Directory.Exists(root));

        await using var ok = await LibrarySession.CreateAsync(root, new FakeClock(0), new FileStore());
        Assert.True(File.Exists(Path.Combine(root, "library.db")));
    }

    [Fact]
    public async Task A_failed_create_in_an_existing_folder_removes_only_what_it_made()
    {
        using var tmp = new TempDir();
        File.WriteAllText(Path.Combine(tmp.Path, "mine.txt"), "keep");
        var failing = new EnsureDirectoryFaultStore(d => d.EndsWith(".staging", StringComparison.Ordinal));
        await Assert.ThrowsAsync<IOException>(() => LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), failing));
        Assert.Equal(["mine.txt"], Directory.GetFileSystemEntries(tmp.Path).Select(p => Path.GetFileName(p)!).ToArray());
        await using var ok = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore());
    }

    [Fact]
    public async Task Create_and_open_report_failures_through_the_returned_task()
    {
        using var tmp = new TempDir();
        Task<LibrarySession>? t = null;
        Assert.Null(Record.Exception(() => { t = LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore()); }));
        await Assert.ThrowsAsync<FileNotFoundException>(() => t!);

        await using (await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore())) { }
        Assert.Null(Record.Exception(() => { t = LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()); }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => t!);
    }

    [Fact]
    public async Task Invalid_stored_paths_and_out_of_range_numbers_fall_back_to_defaults()
    {
        using var tmp = new TempDir();
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()))
        {
            await s.Db.Writer.RunAsync((c, tx) =>
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO settings(key,value) VALUES ('files_root','relative/files'), ('backup_folder',''),
                      ('near_match_distance','-3'), ('trash_days','0'), ('pixel_limit','-1'),
                      ('animation_work_cap','0'), ('low_detail_floor','17')
                    """;
                return cmd.ExecuteNonQuery();
            }, TestContext.Current.CancellationToken);
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore());
        Assert.Equal(new LibrarySettings(), again.Settings);
        Assert.Equal(Path.Combine(tmp.Path, "files"), again.Layout.FilesRoot);
        Assert.Equal(Path.Combine(tmp.Path, "backups"), again.Layout.BackupFolder);
        Assert.False(Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "relative")));
    }

    [Fact]
    public async Task Saving_invalid_settings_stores_the_normalised_values()
    {
        using var tmp = new TempDir();
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()))
        {
            await s.SaveSettingsAsync(s.Settings with { FilesRoot = "rel", NearMatchDistance = 999, TrashDays = -5, BackupFolder = "" });
            Assert.Equal(new LibrarySettings(), s.Settings);
            Assert.Equal(Path.Combine(tmp.Path, "files"), s.Layout.FilesRoot);
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore());
        Assert.Equal(new LibrarySettings(), again.Settings);
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(2.5, 2.5)]
    [InlineData(16.0, 16.0)]
    [InlineData(16.5, 0.02)]
    [InlineData(-0.1, 0.02)]
    [InlineData(double.NaN, 0.02)]
    [InlineData(double.PositiveInfinity, 0.02)]
    public async Task Low_detail_floor_accepts_the_dct_energy_scale_0_to_16(double saved, double expected)
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore());
        await s.SaveSettingsAsync(s.Settings with { LowDetailFloor = saved });
        Assert.Equal(expected, s.Settings.LowDetailFloor);
    }

    private static int LatestLibraryVersion()
    {
        const string prefix = "Curio.Data.Migrations.Library.";
        return typeof(Migrator).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
            .Max(n => int.Parse(n.AsSpan(prefix.Length, 4)));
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
            await SetFilesRootRowAsync(s, custom.FilesRoot!);   // only a files-root move writes it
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

    [Fact]
    public async Task Saved_locations_are_normalised_full_paths_without_a_trailing_separator()
    {
        using var tmp = new TempDir();
        var sep = Path.DirectorySeparatorChar;
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()))
        {
            await s.SaveSettingsAsync(s.Settings with { BackupFolder = $"{tmp.Path}{sep}.{sep}bk{sep}{sep}" });
            Assert.Equal(tmp.File("bk"), s.Settings.BackupFolder);
            Assert.Equal(tmp.File("bk"), s.Layout.BackupFolder);
            await SetFilesRootRowAsync(s, $"{tmp.Path}{sep}x{sep}..{sep}elsewhere{sep}");   // as stored by an older build
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore());
        Assert.Equal((tmp.File("elsewhere"), tmp.File("bk")), (again.Settings.FilesRoot, again.Settings.BackupFolder));
        Assert.Equal((tmp.File("elsewhere"), tmp.File("bk")), (again.Layout.FilesRoot, again.Layout.BackupFolder));
        using var c = again.Db.OpenReader();
        Assert.Equal(tmp.File("bk"), c.Cmd("SELECT value FROM settings WHERE key='backup_folder'").RunScalar());
    }

    [Fact]
    public async Task The_settings_repository_normalises_what_it_saves()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore());
        var repo = new SettingsRepository(s.Db, s.Layout.LibraryRoot);

        var saved = await repo.SaveAsync(new LibrarySettings { BackupFolder = Path.Combine(tmp.Path, ".backup-tmp", "bk"), TrashDays = 0, FilesRoot = tmp.File("x") });

        Assert.Equal(new LibrarySettings(), saved);
        Assert.Equal(new LibrarySettings(), await repo.LoadAsync());
    }

    /// <summary>
    /// A backup folder in <c>.backup-tmp</c> (every file there is deleted before each backup) or in the files root (its
    /// <c>.staging</c> and <c>.trash</c> included) is refused: the default applies. Windows path rules: case does not matter.
    /// </summary>
    [Theory]
    [InlineData(".backup-tmp")]
    [InlineData(".backup-tmp/old")]
    [InlineData(".BACKUP-TMP/old")]
    [InlineData("files")]
    [InlineData("files/bk")]
    [InlineData("Files/bk")]
    [InlineData("files/.staging")]
    [InlineData("files/.trash/bk")]
    public async Task A_backup_folder_inside_the_backup_temp_folder_or_the_files_root_falls_back_to_the_default(string relative)
    {
        using var tmp = new TempDir();
        var folder = Path.Combine([tmp.Path, .. relative.Split('/')]);
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()))
        {
            await s.SaveSettingsAsync(s.Settings with { BackupFolder = folder });
            Assert.Null(s.Settings.BackupFolder);
            Assert.Equal(tmp.File("backups"), s.Layout.BackupFolder);
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore());
        Assert.Equal(tmp.File("backups"), again.Layout.BackupFolder);
    }

    /// <summary>Minor 7: the settings UI asks why a backup folder would fall back to the default, to refuse it with a message instead.</summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("relative/bk", SettingsRepository.BackupFolderInvalid)]
    [InlineData("@lib/.backup-tmp", SettingsRepository.BackupFolderReserved)]
    [InlineData("@lib/.BACKUP-TMP/old", SettingsRepository.BackupFolderReserved)]
    [InlineData("@media", SettingsRepository.BackupFolderReserved)]
    [InlineData("@media/.trash/bk", SettingsRepository.BackupFolderReserved)]
    [InlineData("@lib/files/bk", null)]   // the default files folder is just a folder once the files root is elsewhere
    [InlineData("@lib/backups/", null)]
    [InlineData("@other/bk", null)]
    public void The_settings_ui_can_ask_why_a_backup_folder_would_not_be_used(string? folder, string? key)
    {
        var top = Path.Combine(Path.GetTempPath(), "ts-validate");
        var resolved = folder?.Replace("@lib", Path.Combine(top, "lib")).Replace("@media", Path.Combine(top, "media"))
            .Replace("@other", Path.Combine(top, "other")).Replace('/', Path.DirectorySeparatorChar);

        Assert.Equal(key, SettingsRepository.ValidateBackupFolder(Path.Combine(top, "lib"), Path.Combine(top, "media"), resolved));
    }

    /// <summary>Round 2 C: the default backup folder is no exception: with the files root around it, the default is refused like any folder.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("@lib/backups")]
    public void The_default_backup_folder_is_refused_when_the_files_root_holds_it(string? folder)
    {
        var top = Path.Combine(Path.GetTempPath(), "ts-validate");
        var lib = Path.Combine(top, "lib");
        var resolved = folder?.Replace("@lib", lib).Replace('/', Path.DirectorySeparatorChar);

        Assert.Equal(SettingsRepository.BackupFolderReserved, SettingsRepository.ValidateBackupFolder(lib, Path.Combine(lib, "backups"), resolved));
        Assert.Equal(SettingsRepository.BackupFolderReserved, SettingsRepository.ValidateBackupFolder(lib, lib, resolved));
        Assert.Null(SettingsRepository.ValidateBackupFolder(lib, Path.Combine(top, "media"), resolved));
    }

    [Fact]
    public async Task The_backup_folder_rule_follows_a_custom_files_root()
    {
        using var tmp = new TempDir();
        await using (var first = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()))
            await SetFilesRootRowAsync(first, tmp.File("media"));
        await using var s = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore());
        await s.SaveSettingsAsync(s.Settings with { BackupFolder = Path.Combine(tmp.File("media"), "bk") });
        Assert.Null(s.Settings.BackupFolder);

        // The default files location is just a folder once the files root is elsewhere; a sibling of the root is fine too.
        await s.SaveSettingsAsync(s.Settings with { BackupFolder = Path.Combine(tmp.File("files"), "bk") });
        Assert.Equal(Path.Combine(tmp.File("files"), "bk"), s.Settings.BackupFolder);
        await s.SaveSettingsAsync(s.Settings with { BackupFolder = tmp.File("media-bk") });
        Assert.Equal(tmp.File("media-bk"), s.Settings.BackupFolder);
    }

    [Fact]
    public async Task A_stored_backup_folder_inside_the_backup_temp_folder_is_not_used_for_the_pre_migration_backup()
    {
        using var tmp = new TempDir();
        var bad = Path.Combine(tmp.Path, ".backup-tmp", "kept");
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()))
        {
            await s.Db.Writer.RunAsync((c, tx) =>
                c.Cmd("INSERT INTO settings(key,value) VALUES('backup_folder',$v)", tx).P("$v", bad).RunNonQuery(), TestContext.Current.CancellationToken);
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(1_700_000_000_000), new FileStore(),
            (_, beforeFirstMigration) => { beforeFirstMigration(); return 2; });
        Assert.Single(Directory.GetFiles(tmp.File("backups")));
        Assert.False(Directory.Exists(bad));
        Assert.Equal(tmp.File("backups"), again.Layout.BackupFolder);
    }

    /// <summary>Only a files-root move changes the files root (spec §3): a save keeps the stored one, whatever the snapshot says.</summary>
    [Fact]
    public async Task Saving_settings_never_changes_the_files_root()
    {
        using var tmp = new TempDir();
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()))
        {
            await s.SaveSettingsAsync(s.Settings with { FilesRoot = tmp.File("elsewhere"), TrashDays = 9 });
            Assert.Equal(((string?)null, 9), (s.Settings.FilesRoot, s.Settings.TrashDays));
            Assert.Equal(tmp.File("files"), s.Layout.FilesRoot);
            await SetFilesRootRowAsync(s, tmp.File("media"));
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore());
        Assert.Equal(tmp.File("media"), again.Layout.FilesRoot);
        await again.SaveSettingsAsync(again.Settings with { FilesRoot = null, TrashDays = 4 });   // a snapshot from before
        Assert.Equal((tmp.File("media"), 4), (again.Settings.FilesRoot, again.Settings.TrashDays));
        Assert.Equal(tmp.File("media"), again.Layout.FilesRoot);
        using var c = again.Db.OpenReader();
        Assert.Equal(tmp.File("media"), c.Cmd("SELECT value FROM settings WHERE key='files_root'").RunScalar());
    }

    /// <summary>Writes the <c>files_root</c> row as a files-root move's switch does (no files move); reopen to use it.</summary>
    internal static Task SetFilesRootRowAsync(LibrarySession s, string root) => s.Db.Writer.RunAsync((c, tx) =>
        c.Cmd("INSERT INTO settings(key, value) VALUES('files_root', $v) ON CONFLICT(key) DO UPDATE SET value=excluded.value", tx)
            .P("$v", root).RunNonQuery(), TestContext.Current.CancellationToken);

    [Fact]
    public async Task Settings_cannot_be_saved_while_a_files_root_move_holds_the_library()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore());
        using (await s.Maintenance.EnterExclusiveAsync(TestContext.Current.CancellationToken))
        {
            // The save checks the backup folder against the move's folders, which the move is about to change.
            await Assert.ThrowsAsync<LibraryBusyException>(() => s.SaveSettingsAsync(s.Settings with { TrashDays = 3 }));
        }

        Assert.Equal(30, s.Settings.TrashDays);
        await s.SaveSettingsAsync(s.Settings with { TrashDays = 3 });
        Assert.Equal(3, s.Settings.TrashDays);
    }

    /// <summary>Holds what is posted to it until the test runs it: newest first, the order that undoes commit order.</summary>
    private sealed class NewestFirstContext : SynchronizationContext
    {
        private readonly List<(SendOrPostCallback Callback, object? State)> _posted = [];

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_posted) _posted.Add((d, state));
        }

        /// <summary>Runs everything posted so far, newest first, on this context.</summary>
        public void RunPosted()
        {
            List<(SendOrPostCallback Callback, object? State)> batch;
            lock (_posted)
            {
                batch = [.. _posted];
                _posted.Clear();
            }

            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                for (var i = batch.Count - 1; i >= 0; i--) batch[i].Callback(batch[i].State);
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }
    }

    /// <summary>
    /// Final review M5: two overlapping saves end with <see cref="LibrarySession.Settings"/>, <see cref="LibrarySession.Layout"/>
    /// and the DB agreeing, whatever order their continuations run in (here: the reverse of their commits).
    /// </summary>
    [Fact]
    public async Task Overlapping_settings_saves_leave_memory_and_db_in_step()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore());
        var context = new NewestFirstContext();
        Task first, second;
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            first = s.SaveSettingsAsync(s.Settings with { TrashDays = 10, BackupFolder = tmp.File("bk-1") });
            second = s.SaveSettingsAsync(s.Settings with { TrashDays = 20, BackupFolder = tmp.File("bk-2") });
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        for (var round = 0; round < 20 && !(first.IsCompleted && second.IsCompleted); round++)
        {
            await s.Db.Writer.RunAsync((_, _) => 0, TestContext.Current.CancellationToken);   // every queued save has committed
            context.RunPosted();
        }

        await first;
        await second;
        var stored = await new SettingsRepository(s.Db, s.Layout.LibraryRoot).LoadAsync();
        Assert.Equal(stored, s.Settings);
        Assert.Equal(stored.BackupFolder, s.Layout.BackupFolder);
        Assert.Equal(20, s.Settings.TrashDays);   // the later save wins
    }

    // Final review L-5: an empty library.db (a failed disk, a sync client) must not open as a new, empty library.
    [Theory]
    [InlineData("thumbs.db")]
    [InlineData("a backup")]
    [InlineData("the folder's mark")]
    [InlineData("a stored file")]
    public async Task An_emptied_database_beside_what_a_library_had_is_damaged(string left)
    {
        using var tmp = new TempDir();
        await using (await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore())) { }
        var files = Path.Combine(tmp.Path, "files");
        foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(Path.Combine(tmp.Path, "library.db" + suffix));
        await File.WriteAllBytesAsync(Path.Combine(tmp.Path, "library.db"), [], TestContext.Current.CancellationToken);
        if (left != "thumbs.db") File.Delete(Path.Combine(tmp.Path, "thumbs.db"));
        if (left != "the folder's mark") File.Delete(Path.Combine(files, ".curio-library"));
        if (left == "a backup")
        {
            Directory.CreateDirectory(Path.Combine(tmp.Path, "backups"));
            await File.WriteAllTextAsync(Path.Combine(tmp.Path, "backups", "library-20260101-000000.db"), "x", TestContext.Current.CancellationToken);
        }
        if (left == "a stored file")
        {
            Directory.CreateDirectory(Path.Combine(files, "ab"));
            await File.WriteAllTextAsync(Path.Combine(files, "ab", "ab" + new string('0', 62) + ".png"), "x", TestContext.Current.CancellationToken);
        }

        var e = await Assert.ThrowsAsync<SqliteException>(() => LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore()));

        Assert.Equal(26, e.SqliteErrorCode);
        // Nothing was migrated into it: a restore still sets it aside.
        using var c = new SqliteConnection($"Data Source={Path.Combine(tmp.Path, "library.db")};Pooling=False");
        c.Open();
        using var tables = c.CreateCommand();
        tables.CommandText = "SELECT count(*) FROM sqlite_master";
        Assert.Equal(0L, tables.ExecuteScalar());
    }

    [Fact]
    public async Task A_create_that_crashed_before_its_schema_still_opens()
    {
        using var tmp = new TempDir();
        await File.WriteAllBytesAsync(Path.Combine(tmp.Path, "library.db"), [], TestContext.Current.CancellationToken);

        await using var session = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore());

        Assert.True(await session.AttachFilesRootAsync(() => Task.CompletedTask));
    }
}

public sealed class FakeClock(long now) : Curio.Core.Time.IClock
{
    public long NowMs { get; set; } = now;
}
