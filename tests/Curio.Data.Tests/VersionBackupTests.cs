using System.Diagnostics;
using Curio.Core.Files;
using Curio.Core.Library;
using Curio.Data.Library;
using Curio.Data.Sql;
using Curio.Media.Files;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tests;

public sealed class VersionBackupTests : IDisposable
{
    private const string Mine = "0123456789abcdef0123456789abcdef";
    private const string Theirs = "fedcba9876543210fedcba9876543210";
    private readonly List<SqliteDatabase> _opened = [];
    private readonly TempDir _tmp = new();
    private readonly FakeClock _clock = new(1_700_000_000_000);   // 2023-11-14 22:13:20 UTC

    public void Dispose()
    {
        foreach (var db in _opened) db.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _tmp.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Root => Path.Combine(_tmp.Path, "lib");
    private string Database => Path.Combine(Root, "library.db");
    private string Default => Path.Combine(Root, "backups");

    private async Task Create(string? version, string? backupFolder = null)
    {
        await using var s = await LibrarySession.CreateAsync(Root, _clock, new FileStore(), version);
        if (backupFolder is not null) await s.SaveSettingsAsync(s.Settings with { BackupFolder = backupFolder });
    }

    // An hour later, as the version given; how often the "updating" screen was asked for.
    private async Task<int> Open(string? version, IFileStore? files = null)
    {
        _clock.NowMs += 3_600_000;
        var told = 0;
        await using var s = await LibrarySession.OpenAsync(Root, _clock, files ?? new FileStore(), () => told++, version);
        return told;
    }

    private static string[] Names(string folder) => Directory.Exists(folder)
        ? [.. Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)]
        : [];

    private static List<string> Rows(string database, string sql)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = database, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read()) rows.Add(r.GetString(0));
        return rows;
    }

    private static string? LastVersion(string database) =>
        Rows(database, "SELECT value FROM settings WHERE key = 'last_version'").SingleOrDefault();

    private static void Execute(string database, string sql)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public async Task The_first_open_by_another_version_makes_one_backup()
    {
        await Create("0.2.0");

        Assert.Equal(1, await Open("0.3.0"));
        Assert.Equal(["library-before-0.3.0-20231114-231320.db"], Names(Default));
        Assert.Equal("0.3.0", LastVersion(Database));

        // Going back counts too.
        Assert.Equal(1, await Open("0.1.0"));
        Assert.Equal(["library-before-0.1.0-20231115-001320.db", "library-before-0.3.0-20231114-231320.db"], Names(Default));
    }

    [Fact]
    public async Task The_same_version_makes_none()
    {
        await Create("0.2.0");

        Assert.Equal(0, await Open("0.2.0"));
        Assert.Equal(0, await Open(null));

        Assert.Empty(Names(Default));
        Assert.Equal("0.2.0", LastVersion(Database));
    }

    [Fact]
    public async Task A_library_that_never_saw_a_version_is_backed_up()
    {
        await Create(null);
        Assert.Null(LastVersion(Database));

        await Open("0.2.0");
        await Open("0.2.0");

        Assert.Equal(["library-before-0.2.0-20231114-231320.db"], Names(Default));
    }

    [Fact]
    public async Task A_new_library_is_not_backed_up()
    {
        await Create("0.2.0");

        Assert.Empty(Names(Default));
        Assert.Equal("0.2.0", LastVersion(Database));
    }

    [Fact]
    public async Task A_format_change_makes_one_backup_and_not_two()
    {
        await Create("0.1.0");
        var told = 0;

        await using (var s = await LibrarySession.OpenAsync(Root, _clock, new FileStore(), (c, hook) =>
                     {
                         hook();
                         using var cmd = c.CreateCommand();
                         cmd.CommandText = "CREATE TABLE later(x)";
                         cmd.ExecuteNonQuery();
                         return 0;
                     }, () => told++, "0.2.0"))
        {
            Assert.Null(s.VersionBackupError);
        }

        var backup = Path.Combine(Default, Assert.Single(Names(Default)));
        Assert.StartsWith("library-before-0.2.0-", Path.GetFileName(backup), StringComparison.Ordinal);
        Assert.Empty(Rows(backup, "SELECT name FROM sqlite_master WHERE name = 'later'"));
        Assert.Equal(1, told);
        Assert.Equal("0.2.0", LastVersion(Database));
    }

    [Fact]
    public async Task The_backup_is_what_the_old_version_left()
    {
        await Create("0.1.0");
        // As a restore leaves it, and without an id, which the open would take over from the files folder.
        Execute(Database, "INSERT INTO settings(key, value) VALUES('restored_aside', 'library-replaced-20231114-221320.db')");
        const string Settings = "SELECT key || '=' || value FROM settings WHERE key <> 'restored_aside' ORDER BY key";
        var left = Rows(Database, Settings);

        await Open("0.2.0");

        var backup = Path.Combine(Default, Assert.Single(Names(Default)));
        Assert.Equal(left, Rows(backup, Settings));
        Assert.Equal("0.1.0", LastVersion(backup));
        Assert.Empty(Rows(backup, "SELECT key FROM settings WHERE key = 'restored_aside'"));
        Assert.Equal(["7"], Rows(backup, "SELECT CAST(user_version AS TEXT) FROM pragma_user_version"));
    }

    [Fact]
    public async Task Without_the_backup_folder_it_goes_to_the_default_one_and_is_listed()
    {
        var configured = Path.Combine(_tmp.Path, "drive", "backups");
        await Create("0.1.0", configured);
        await File.WriteAllTextAsync(Path.Combine(_tmp.Path, "drive"), "a file where the folder would be", Ct);
        _clock.NowMs += 3_600_000;

        await using var s = await LibrarySession.OpenAsync(Root, _clock, new FileStore(), () => { }, "0.2.0");

        Assert.Null(s.VersionBackupError);
        var listed = Assert.Single(BackupService.List(s.Files, s.Layout));
        Assert.Equal((BackupKind.BeforeUpdate, "0.2.0", _clock.NowMs), (listed.Kind, listed.Version, listed.TimeMs));
        Assert.Equal(Default, Path.GetDirectoryName(listed.Path));
        await s.DisposeAsync();

        Assert.Equal(Path.GetFileName(listed.Path), await LibraryRestore.RestoreAsync(Root, listed.Path, new FileStore(), _clock));
    }

    [Fact]
    public async Task A_version_that_cannot_be_noted_does_not_lock_the_library()
    {
        await Create("0.1.0");
        // As a full disk would fail the write.
        Execute(Database, "CREATE TRIGGER full BEFORE INSERT ON settings WHEN NEW.key = 'last_version' "
            + "BEGIN SELECT RAISE(ABORT, 'database or disk is full'); END");

        await Open("0.2.0");

        Assert.Single(Names(Default));
        Assert.Equal("0.1.0", LastVersion(Database));
    }

    [Fact]
    public async Task A_backup_that_fails_does_not_lock_the_library()
    {
        await Create("0.1.0");
        var full = new FullDisk();

        await using (var s = await LibrarySession.OpenAsync(Root, _clock, full, () => { }, "0.2.0"))
        {
            Assert.Contains(FullDisk.Message, s.VersionBackupError, StringComparison.Ordinal);
        }

        Assert.Empty(Names(Default));
        Assert.Empty(Names(Path.Combine(Root, ".backup-tmp")));
        Assert.Equal("0.2.0", LastVersion(Database));

        // By now the new version has had the library: a backup would not be "before" it.
        await using var again = await LibrarySession.OpenAsync(Root, _clock, full, () => { }, "0.2.0");
        Assert.Null(again.VersionBackupError);
        Assert.Empty(Names(Default));
    }

    [Fact]
    public async Task A_backup_that_fails_before_a_format_change_does()
    {
        await Create("0.1.0");
        var migrated = false;

        await Assert.ThrowsAsync<IOException>(() => LibrarySession.OpenAsync(Root, _clock, new FullDisk(), (_, hook) =>
        {
            hook();
            migrated = true;
            return 0;
        }, appVersion: "0.2.0"));

        Assert.False(migrated);
        Assert.Empty(Names(Default));
        Assert.Equal("0.1.0", LastVersion(Database));
    }

    // A database that says whose it is, in the journal mode of a live library: reading it must not leave a -wal behind.
    private void Owned(string path, string? id)
    {
        // Made under a plain name: a connection string would trim the odder ones.
        var plain = Path.Combine(_tmp.Path, "owned.db");
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = plain, Pooling = false }.ToString()))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE settings(key TEXT PRIMARY KEY, value TEXT)"
                + (id is null ? "" : $"; INSERT INTO settings VALUES('library_id', '{id}')");
            cmd.ExecuteNonQuery();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Move(plain, path);
    }

    // Both folders hold the same kind of files: one set of them is kept.
    private (BackupService Service, string Configured) Folders(params string[] inDefault)
    {
        var configured = Path.Combine(_tmp.Path, "drive");
        Directory.CreateDirectory(configured);
        Directory.CreateDirectory(Default);
        foreach (var name in inDefault) Owned(Path.Combine(Default, name), Mine);
        var layout = LibraryPaths.DefaultLayout(Root).WithBackupFolder(configured);
        if (!File.Exists(Database)) Owned(Database, Mine);
        var db = new SqliteDatabase(Database);
        _opened.Add(db);
        return (new BackupService(layout, db, _clock, new FileStore()), configured);
    }

    [Fact]
    public void Two_are_kept_and_the_daily_rotation_leaves_them_alone()
    {
        string[] others = ["library-20230101-000000.db", "library-replaced-20230101-000000.db", "notes.txt"];
        var (service, configured) = Folders(
            [.. others, "library-before-0.1.0-20230101-000000.db", "library-before-0.2.0-20230301-000000.db",
                "library-before-9.0.0-20300101-000000.db"]);
        Owned(Path.Combine(configured, "library-before-0.3.0-20230401-000000.db"), Mine);
        Owned(Path.Combine(configured, "library-before-0.1.5-20230201-000000.db"), Mine);
        Owned(Path.Combine(configured, "library-20230101-000000.db"), Mine);
        string[] inDefault = Names(Default);

        service.Rotate(keep: 0, weeks: 0);

        Assert.Equal(inDefault, Names(Default));
        Assert.Equal(["library-before-0.1.5-20230201-000000.db", "library-before-0.3.0-20230401-000000.db"], Names(configured));

        service.RotateBefore(made: null);

        // The one stamped ahead was made while the clock was wrong: it takes no place of the two.
        Assert.Equal(["library-20230101-000000.db", "library-before-0.2.0-20230301-000000.db", "library-before-9.0.0-20300101-000000.db",
            "library-replaced-20230101-000000.db", "notes.txt"], Names(Default));
        Assert.Equal(["library-before-0.3.0-20230401-000000.db"], Names(configured));
    }

    [Fact]
    public void The_backup_just_made_is_never_deleted()
    {
        var (service, _) = Folders("library-before-0.1.0-20230101-000000.db", "library-before-0.2.0-20230201-000000.db",
            "library-before-0.3.0-20230301-000000.db");

        service.RotateBefore(Path.Combine(Default, "library-before-0.1.0-20230101-000000.db"), keep: 1);

        Assert.Equal(["library-before-0.1.0-20230101-000000.db", "library-before-0.3.0-20230301-000000.db"], Names(Default));
    }

    [Theory]
    [InlineData("library-before-1.2-20230101-000000.db")]
    [InlineData("library-before-1.2.3-20261399-000000.db")]
    [InlineData("library-before-1.2.3-20230101-000000.db.bak")]
    [InlineData("library-before-01.2.3-20230101-000000.db")]
    [InlineData("library-before-1.2.70000-20230101-000000.db")]
    [InlineData("library-before-1.2.3-20230101-000000 (copy).db")]
    [InlineData("Library-before-1.2.3-20230101-000000.db")]
    [InlineData("library-before-1.2.3-20230101-000000.db\n")]
    public void Names_that_are_not_ours_are_never_deleted(string name)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() && name.EndsWith('\n'), "Windows has no such file name");
        var (service, _) = Folders(name, "library-before-0.2.0-20230201-000000.db");

        service.RotateBefore(made: null, keep: 0);
        service.Rotate(keep: 0, weeks: 0);

        Assert.Equal([name], Names(Default));
        Assert.Empty(BackupService.NewestFirst(new FileStore(), Default));
        Assert.Empty(BackupService.List(new FileStore(), LibraryPaths.DefaultLayout(Root)));
    }

    [Fact]
    public void A_backup_before_an_update_and_a_daily_one_of_the_same_second_are_both_looked_at()
    {
        Folders("library-20230101-000000.db", "library-before-0.2.0-20230101-000000.db");
        var files = new FileStore();

        Assert.Equal(["library-20230101-000000.db", "library-before-0.2.0-20230101-000000.db"],
            BackupService.NewestFirst(files, Default).Select(p => Path.GetFileName(p)));
        Assert.Equal(["library-before-0.2.0-20230101-000000.db"],
            BackupService.NewestFirst(files, Default, "library-20230101-000000.db").Select(p => Path.GetFileName(p)));
        Assert.Empty(BackupService.NewestFirst(files, Default, "library-before-0.2.0-20230101-000000.db"));
    }

    [Fact]
    public async Task A_half_copy_that_a_crash_left_is_swept()
    {
        await using var s = await LibrarySession.CreateAsync(Root, _clock, new FileStore());
        var half = Path.Combine(Default, "library-before-0.2.0-20230101-000000.db.partial");
        Directory.CreateDirectory(Default);
        await File.WriteAllTextAsync(half, "x", Ct);

        await s.Backups.CreateAsync("test");

        Assert.False(File.Exists(half));
    }

    [Fact]
    public async Task A_damaged_library_can_be_repaired_from_it()
    {
        await Create(null);
        await Open("0.2.0");
        var backup = Assert.Single(Names(Default));
        await File.WriteAllTextAsync(Database, new string('x', 8192), Ct);

        Assert.Equal(backup, await LibraryRestore.RestoreAsync(Root, Path.Combine(Default, backup!), new FileStore(), _clock));

        await Open("0.2.0");
    }

    [Fact]
    public async Task A_database_locked_by_another_program_fails_after_one_wait_not_two()
    {
        await Create("0.1.0");
        await using var other = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
        await other.OpenAsync(Ct);
        await using (var cmd = other.CreateCommand())
        {
            cmd.CommandText = "PRAGMA locking_mode=EXCLUSIVE; BEGIN EXCLUSIVE; COMMIT";
            await cmd.ExecuteNonQueryAsync(Ct);
        }

        var watch = Stopwatch.StartNew();
        var e = await Assert.ThrowsAsync<SqliteException>(() =>
            LibrarySession.OpenAsync(Root, _clock, new FileStore(), null, appVersion: "0.2.0", busyWaitSeconds: 6));

        Assert.Equal(5, e.SqliteErrorCode);
        // One wait, not two.
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(11));
    }

    private static string? Row(string database, string key) =>
        Rows(database, $"SELECT value FROM settings WHERE key = '{key}'").SingleOrDefault();

    // A migration of one made-up script: the hook, then the script's own transaction, as the migrator does it.
    private static void Script(SqliteConnection c, int version)
    {
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"CREATE TABLE later{version}(x); PRAGMA user_version = {version}";
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    private async Task Migrating(string version, Action<SqliteConnection, Action> migrate)
    {
        _clock.NowMs += 3_600_000;
        await using var s = await LibrarySession.OpenAsync(Root, _clock, new FileStore(), (c, hook) =>
        {
            migrate(c, hook);
            return 0;
        }, appVersion: version);
    }

    private Task Failing(string version) => Assert.ThrowsAsync<InvalidOperationException>(() => Migrating(version, (_, hook) =>
    {
        hook();
        throw new InvalidOperationException("the script fails");
    }));

    [Fact]
    public async Task A_migration_that_keeps_failing_leaves_one_backup()
    {
        await Create("0.1.0");

        for (var i = 0; i < 3; i++) await Failing("0.2.0");

        Assert.Single(Names(Default));
    }

    // The note holds a full path: the library, or its backup folder, may have been moved since.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_noted_backup_is_found_again_by_its_name(bool configured)
    {
        var folder = configured ? Path.Combine(_tmp.Path, "drive") : Default;
        await Create("0.1.0", configured ? folder : null);
        await Failing("0.2.0");
        var name = Assert.Single(Names(folder));
        Execute(Database, $"UPDATE settings SET value = '0.2.0|{Path.Combine(_tmp.Path, "gone", name)}' WHERE key = 'version_backup'");

        await Failing("0.2.0");

        Assert.Equal([name], Names(folder));
    }

    [Fact]
    public async Task A_kill_after_the_migration_leaves_one_backup_of_the_old_format()
    {
        await Create("0.1.0");
        await Assert.ThrowsAsync<SimulatedCrashException>(() => Migrating("0.2.0", (c, hook) =>
        {
            hook();
            Script(c, 8);
            throw new SimulatedCrashException("after the migration");
        }));

        await Migrating("0.2.0", (_, _) => { });

        var backup = Path.Combine(Default, Assert.Single(Names(Default)));
        Assert.Equal(["7"], Rows(backup, "SELECT CAST(user_version AS TEXT) FROM pragma_user_version"));
        Assert.Null(Row(Database, "version_backup"));
        Assert.Equal("0.2.0", LastVersion(Database));
    }

    [Fact]
    public async Task A_second_script_that_fails_and_then_succeeds_keeps_the_backup_from_before()
    {
        await Create("0.1.0");
        await Open("0.1.1");
        var older = Assert.Single(Names(Default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Migrating("0.2.0", (c, hook) =>
        {
            hook();
            Script(c, 8);
            throw new InvalidOperationException("script 2 fails");
        }));
        var before = Assert.Single(Names(Default), n => n != older);

        await Migrating("0.2.0", (c, hook) =>
        {
            hook();
            Script(c, 9);
        });

        Assert.Equal([before, older], Names(Default).OrderByDescending(n => n, StringComparer.Ordinal));
        Assert.Equal(["7"], Rows(Path.Combine(Default, before), "SELECT CAST(user_version AS TEXT) FROM pragma_user_version"));
    }

    [Fact]
    public async Task After_going_back_the_next_update_makes_a_new_backup()
    {
        await Create("0.1.0");
        await Failing("0.2.0");

        await Open("0.1.0");
        Assert.Null(Row(Database, "version_backup"));
        await Open("0.2.0");

        Assert.Equal(2, Names(Default).Length);
    }

    [Theory]
    [InlineData("'last_version'")]
    [InlineData("'last_version', 'version_backup'")]
    public async Task A_row_that_cannot_be_written_deletes_nothing(string keys)
    {
        await Create("0.1.0");
        await Open("0.1.1");
        await Open("0.1.2");
        var older = Names(Default);
        Execute(Database, $"CREATE TRIGGER full BEFORE INSERT ON settings WHEN NEW.key IN ({keys}) "
            + "BEGIN SELECT RAISE(ABORT, 'database or disk is full'); END");

        await Open("0.2.0");
        await Open("0.2.0");

        Assert.Subset(Names(Default).ToHashSet(), older.ToHashSet());
        // With the note of the backup, it is made once; without even that, at each open.
        Assert.Equal(keys.Contains("version_backup", StringComparison.Ordinal) ? 4 : 3, Names(Default).Length);
    }

    [Fact]
    public async Task Neither_a_backup_nor_a_restored_library_carries_the_note_of_one()
    {
        await Create("0.1.0");
        await Failing("0.2.0");
        Assert.NotNull(Row(Database, "version_backup"));

        await Open("0.3.0");
        Assert.All(Names(Default), n => Assert.Null(Row(Path.Combine(Default, n), "version_backup")));

        // A database put aside with the note in it.
        var aside = Path.Combine(Root, "library-replaced-20230101-000000.db");
        File.Copy(Database, aside);
        Execute(aside, "INSERT INTO settings(key, value) VALUES('version_backup', '0.2.0|somewhere')");

        await LibraryRestore.RestoreAsync(Root, aside, new FileStore(), _clock);

        Assert.Null(Row(Database, "version_backup"));
    }

    [Fact]
    public void Another_librarys_backups_in_a_shared_folder_stay()
    {
        var (service, configured) = Folders("library-before-0.3.0-20230301-000000.db");
        Owned(Path.Combine(configured, "library-before-0.2.0-20230201-000000.db"), Mine);
        Owned(Path.Combine(configured, "library-before-0.1.0-20230101-000000.db"), Theirs);
        Owned(Path.Combine(configured, "library-before-0.1.1-20230102-000000.db"), null);
        File.WriteAllText(Path.Combine(configured, "library-before-0.1.2-20230103-000000.db"), "no database");
        Owned(Path.Combine(configured, "library-before-9.0.0-20230401-000000.db"), Theirs);

        service.RotateBefore(made: null, keep: 1);

        Assert.Equal(["library-before-0.1.0-20230101-000000.db", "library-before-0.1.1-20230102-000000.db",
            "library-before-0.1.2-20230103-000000.db", "library-before-9.0.0-20230401-000000.db"], Names(configured));
        Assert.Equal(["library-before-0.3.0-20230301-000000.db"], Names(Default));
    }

    [Fact]
    public void One_backup_under_two_paths_counts_once()
    {
        var (service, configured) = Folders("library-before-0.1.0-20230101-000000.db", "library-before-0.2.0-20230201-000000.db");
        foreach (var name in Names(Default)) File.Copy(Path.Combine(Default, name), Path.Combine(configured, name));
        var layout = LibraryPaths.DefaultLayout(Root).WithBackupFolder(configured);
        Assert.Equal(2, BackupService.List(new FileStore(), layout).Count);

        service.RotateBefore(made: null);

        Assert.Equal(2, Names(Default).Length);
        Assert.Equal(2, Names(configured).Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_folder_that_cannot_be_read_does_not_hide_the_other(bool configuredFails)
    {
        var (_, configured) = Folders("library-before-0.1.0-20230101-000000.db");
        Owned(Path.Combine(configured, "library-before-0.2.0-20230201-000000.db"), Mine);
        var layout = LibraryPaths.DefaultLayout(Root).WithBackupFolder(configured);

        var listed = Assert.Single(BackupService.List(new Unreadable(configuredFails ? configured : Default), layout));

        Assert.Equal(configuredFails ? "0.1.0" : "0.2.0", listed.Version);
        Assert.Throws<UnauthorizedAccessException>(() => BackupService.List(new Unreadable(configured, Default, Root), layout));
    }

    private sealed class Unreadable(params string[] folders) : IFileStore
    {
        private readonly FileStore _inner = new();

        public IEnumerable<FileStat> Enumerate(string directory) =>
            folders.Contains(directory) ? throw new UnauthorizedAccessException("denied") : _inner.Enumerate(directory);

        public void Flush(Stream stream) => _inner.Flush(stream);
        public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);
        public Stream OpenRead(string path) => _inner.OpenRead(path);
        public Stream CreateNew(string path) => _inner.CreateNew(path);
        public void Delete(string path) => _inner.Delete(path);
        public bool Exists(string path) => _inner.Exists(path);
        public FileStat? Stat(string path) => _inner.Stat(path);
        public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
        public bool IsLink(string path) => _inner.IsLink(path);
        public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);
    }

    // Nothing reaches the disk: what a full one does to a backup.
    private sealed class FullDisk : IFileStore
    {
        public const string Message = "There is not enough space on the disk.";

        private readonly FileStore _inner = new();

        public void Flush(Stream stream) => throw new IOException(Message);
        public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);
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
