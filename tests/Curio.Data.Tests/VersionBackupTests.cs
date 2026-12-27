using System.Diagnostics;
using Curio.Core.Files;
using Curio.Core.Library;
using Curio.Data.Library;
using Curio.Media.Files;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tests;

public sealed class VersionBackupTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeClock _clock = new(1_700_000_000_000);   // 2023-11-14 22:13:20 UTC

    public void Dispose() => _tmp.Dispose();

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

    // Both folders hold the same kind of files: one set of them is kept.
    private (BackupService Service, string Configured) Folders(params string[] inDefault)
    {
        var configured = Path.Combine(_tmp.Path, "drive");
        Directory.CreateDirectory(configured);
        Directory.CreateDirectory(Default);
        foreach (var name in inDefault) File.WriteAllText(Path.Combine(Default, name), "x");
        var layout = LibraryPaths.DefaultLayout(Root).WithBackupFolder(configured);
        return (new BackupService(layout, null!, _clock, new FileStore()), configured);
    }

    [Fact]
    public void Two_are_kept_and_the_daily_rotation_leaves_them_alone()
    {
        string[] others = ["library-20230101-000000.db", "library-replaced-20230101-000000.db", "notes.txt"];
        var (service, configured) = Folders(
            [.. others, "library-before-0.1.0-20230101-000000.db", "library-before-0.2.0-20230301-000000.db",
                "library-before-9.0.0-20300101-000000.db"]);
        File.WriteAllText(Path.Combine(configured, "library-before-0.3.0-20230401-000000.db"), "x");
        File.WriteAllText(Path.Combine(configured, "library-before-0.1.5-20230201-000000.db"), "x");
        File.WriteAllText(Path.Combine(configured, "library-20230101-000000.db"), "x");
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

        Assert.Equal(backup, await LibraryRestore.RestoreNewestAsync(Root, new FileStore(), _clock));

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
        var e = await Assert.ThrowsAsync<SqliteException>(() => Open("0.2.0"));

        Assert.Equal(5, e.SqliteErrorCode);
        // One wait is 30 seconds (Microsoft.Data.Sqlite's), two were 60.
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(48));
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
