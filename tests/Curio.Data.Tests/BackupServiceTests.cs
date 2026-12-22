using Curio.Core.Files;
using Microsoft.Data.Sqlite;
using Curio.Data.Library;
using Curio.Media.Files;

namespace Curio.Data.Tests;

public class BackupServiceTests
{
    [Fact]
    public async Task Pre_migration_backup_falls_back_to_default_folder()
    {
        using var tmp = new TempDir();
        var root = Path.Combine(tmp.Path, "lib");
        var configured = Path.Combine(tmp.Path, "drive", "backups");
        var clock = new FakeClock(1_700_000_000_000);
        await using (var s = await LibrarySession.CreateAsync(root, clock, new FileStore()))
            await s.SaveSettingsAsync(s.Settings with { BackupFolder = configured });
        await File.WriteAllTextAsync(Path.Combine(tmp.Path, "drive"), "a file where the folder would be", TestContext.Current.CancellationToken);

        await using var again = await LibrarySession.OpenAsync(root, clock, new FileStore(), (_, hook) =>
        {
            hook();
            return 0;
        });

        var backup = Assert.Single(Directory.GetFiles(Path.Combine(root, "backups")));
        AssertValidBackup(backup);
    }

    [Fact]
    public async Task A_backup_is_on_the_disk_before_it_takes_its_name()
    {
        using var tmp = new TempDir();
        var store = new FlushOrderStore();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(1_700_000_000_000), store);
        store.Events.Clear();

        var backup = await s.Backups.CreateAsync("test");

        var moved = store.Events.FindIndex(e => e.StartsWith("move ", StringComparison.Ordinal) && e.EndsWith(" " + backup, StringComparison.Ordinal));
        Assert.True(moved > 0);
        Assert.Contains("flush " + store.Events[moved].Split(' ')[1], store.Events.Take(moved));
    }

    private sealed class FlushOrderStore : IFileStore
    {
        private readonly FileStore _inner = new();

        public List<string> Events { get; } = [];

        public void Flush(Stream stream)
        {
            _inner.Flush(stream);
            Events.Add("flush " + ((FileStream)stream).Name);
        }

        public void MoveAtomic(string from, string to)
        {
            Events.Add($"move {from} {to}");
            _inner.MoveAtomic(from, to);
        }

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

    [Fact]
    public async Task Backups_are_complete_files_rotated_to_seven()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore());
        Assert.True(s.Backups.IsDailyDue());
        var created = new List<string>();
        for (var i = 0; i < 9; i++)
        {
            created.Add(await s.Backups.CreateAsync("test"));
            clock.NowMs += 1000;
        }

        s.Backups.Rotate(7);
        var files = Directory.GetFiles(s.Layout.BackupFolder);
        Assert.Equal(7, files.Length);
        Assert.Equal(created.Skip(2).Order(StringComparer.Ordinal), files.Order(StringComparer.Ordinal));
        Assert.All(created.Take(2), f => Assert.False(File.Exists(f)));
        Assert.All(files, f => Assert.Matches(@"library-\d{8}-\d{6}\.db$", f));
        Assert.False(s.Backups.IsDailyDue());
        clock.NowMs += 25L * 3600 * 1000;
        Assert.True(s.Backups.IsDailyDue());
        Assert.Empty(Directory.GetFiles(s.Layout.BackupTempDir));
    }

    [Fact]
    public async Task Two_backups_in_the_same_second_both_survive_and_the_later_one_counts_as_newer()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(1_700_000_000_000), new FileStore());
        var a = await s.Backups.CreateAsync("a");
        var b = await s.Backups.CreateAsync("b");
        var c = await s.Backups.CreateAsync("c");
        Assert.Equal(3, new[] { a, b, c }.Distinct().Count());
        Assert.Equal(3, Directory.GetFiles(s.Layout.BackupFolder).Length);
        s.Backups.Rotate(1);
        Assert.Equal([c], Directory.GetFiles(s.Layout.BackupFolder));
    }

    [Fact]
    public async Task Parallel_backups_in_the_same_second_are_all_complete_and_openable()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(1_700_000_000_000), new FileStore());
        var paths = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => s.Backups.CreateAsync("p" + i))).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.Equal(4, paths.Distinct().Count());
        Assert.Equal(4, Directory.GetFiles(s.Layout.BackupFolder).Length);
        Assert.Empty(Directory.GetFiles(s.Layout.BackupTempDir));
        foreach (var path in paths) AssertValidBackup(path);
    }

    [Fact]
    public async Task Cross_volume_move_falls_back_to_copy_and_leaves_no_partial_file()
    {
        using var tmp = new TempDir();
        var store = new MoveFaultStore((from, _) => from.EndsWith(".tmp", StringComparison.Ordinal)
            ? new IOException("different device", unchecked((int)0x80070011)) : null);
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(1_700_000_000_000), store);
        var path = await s.Backups.CreateAsync("x");
        AssertValidBackup(path);
        Assert.Equal([path], Directory.GetFiles(s.Layout.BackupFolder));
        Assert.Empty(Directory.GetFiles(s.Layout.BackupTempDir));
    }

    [Fact]
    public async Task A_failed_move_propagates_and_leaves_no_temp_or_backup_files()
    {
        using var tmp = new TempDir();
        var store = new MoveFaultStore((_, _) => new IOException("disk on fire"));
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(1_700_000_000_000), store);
        var e = await Assert.ThrowsAsync<IOException>(() => s.Backups.CreateAsync("x"));
        Assert.Equal("disk on fire", e.Message);
        Assert.Empty(Directory.GetFiles(s.Layout.BackupTempDir));
        Assert.Empty(Directory.GetFiles(s.Layout.BackupFolder));
    }

    [Fact]
    public async Task A_backup_dated_in_the_future_does_not_suppress_the_daily_backup()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore());
        await s.Backups.CreateAsync("x");
        Assert.False(s.Backups.IsDailyDue());
        clock.NowMs -= 3L * 24 * 3600 * 1000;   // the clock jumped back: the backup now lies in the future
        Assert.True(s.Backups.IsDailyDue());
    }

    [Fact]
    public async Task A_backup_first_removes_what_crashed_backups_left_and_nothing_else()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore());
        var finished = await s.Backups.CreateAsync("x");
        clock.NowMs += 1000;
        Directory.CreateDirectory(s.Layout.BackupTempDir);
        string[] leftovers =
        [
            Path.Combine(s.Layout.BackupTempDir, "library-20231114-221320-0123456789abcdef0123456789abcdef.db.tmp"),
            Path.Combine(s.Layout.BackupTempDir, "library-20231114-221320-0123456789abcdef0123456789abcdef.db.tmp-journal"),
            Path.Combine(s.Layout.BackupFolder, "library-20231114-221320.db.partial"),     // a cross-volume copy
            Path.Combine(s.Layout.BackupFolder, "library-20231114-221320-2.db.partial"),
        ];
        string[] kept =
        [
            finished,
            Path.Combine(s.Layout.BackupFolder, "notes.txt"),
            Path.Combine(s.Layout.BackupFolder, "library-garbage.db"),
            Path.Combine(s.Layout.BackupFolder, "mine.db.partial"),   // not a backup's name: not ours
        ];
        foreach (var path in leftovers.Concat(kept.Skip(1))) await File.WriteAllTextAsync(path, "x", TestContext.Current.CancellationToken);

        var next = await s.Backups.CreateAsync("y");

        Assert.All(leftovers, path => Assert.False(File.Exists(path), path));
        Assert.All(kept.Append(next), path => Assert.True(File.Exists(path), path));
        AssertValidBackup(finished);
        Assert.Empty(Directory.GetFiles(s.Layout.BackupTempDir));
    }

    private static void AssertValidBackup(string path)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "PRAGMA integrity_check";
        Assert.Equal("ok", q.ExecuteScalar());
        q.CommandText = "SELECT count(*) FROM sqlite_master WHERE name='settings'";
        Assert.Equal(1L, q.ExecuteScalar());
    }

    [Fact]
    public async Task Rotate_and_daily_check_ignore_foreign_files()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore());
        await s.Backups.CreateAsync("x");
        File.WriteAllText(Path.Combine(s.Layout.BackupFolder, "notes.txt"), "mine");
        File.WriteAllText(Path.Combine(s.Layout.BackupFolder, "library-garbage.db"), "x");
        s.Backups.Rotate(0);
        Assert.True(File.Exists(Path.Combine(s.Layout.BackupFolder, "notes.txt")));
        Assert.True(File.Exists(Path.Combine(s.Layout.BackupFolder, "library-garbage.db")));
        Assert.True(s.Backups.IsDailyDue());
    }

    [Fact]
    public async Task NewestIn_finds_the_latest_stamp_and_suffix_and_null_when_there_is_none()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore());
        Assert.Null(BackupService.NewestIn(s.Files, s.Layout.BackupFolder));                 // folder not there yet
        Assert.Null(BackupService.NewestIn(s.Files, Path.Combine(tmp.Path, "nowhere")));

        await s.Backups.CreateAsync("a");
        clock.NowMs += 1000;
        await s.Backups.CreateAsync("b");
        var sameSecond = await s.Backups.CreateAsync("c");                                   // library-<stamp>-1.db
        File.WriteAllText(Path.Combine(s.Layout.BackupFolder, "library-99991231-235959.db.partial"), "x");
        File.WriteAllText(Path.Combine(s.Layout.BackupFolder, "notes.txt"), "x");

        Assert.Equal(sameSecond, BackupService.NewestIn(s.Files, s.Layout.BackupFolder));
    }
}
