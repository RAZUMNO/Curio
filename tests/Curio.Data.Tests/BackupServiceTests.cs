using System.Globalization;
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

    [Fact]
    public async Task Rotate_keeps_seven_newest_and_four_weekly()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(At("2026-01-04 12:00"));
        await using var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore());
        for (var day = 0; day < 60; day++)   // one a day up to Wednesday 2026-03-04
        {
            Touch(s, clock.NowMs);
            clock.NowMs += 24L * 3600 * 1000;
        }

        s.Backups.Rotate();

        Assert.Equal(
            [
                "library-20260201-120000.db", "library-20260208-120000.db", "library-20260215-120000.db", "library-20260222-120000.db",   // Sundays
                "library-20260226-120000.db", "library-20260227-120000.db", "library-20260228-120000.db", "library-20260301-120000.db",
                "library-20260302-120000.db", "library-20260303-120000.db", "library-20260304-120000.db",
            ],
            Left(s));
    }

    [Fact]
    public async Task Weeks_without_backups_are_skipped()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(At("2026-03-15 12:00")), new FileStore());
        // Five old weeks, two months without any, then seven days in March.
        foreach (var day in new[] { "01-02", "01-07", "01-09", "01-14", "01-21", "01-28" }) Touch(s, At($"2026-{day} 12:00"));
        for (var day = 9; day <= 15; day++) Touch(s, At($"2026-03-{day:00} 12:00"));

        s.Backups.Rotate();

        Assert.Equal(
            [
                "library-20260109-120000.db", "library-20260114-120000.db", "library-20260121-120000.db", "library-20260128-120000.db",
                "library-20260309-120000.db", "library-20260310-120000.db", "library-20260311-120000.db", "library-20260312-120000.db",
                "library-20260313-120000.db", "library-20260314-120000.db", "library-20260315-120000.db",
            ],
            Left(s));
    }

    [Fact]
    public async Task Several_backups_in_a_day_do_not_push_out_a_weekly_one()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(At("2026-03-04 12:00")), new FileStore());
        foreach (var day in new[] { "02-01", "02-08", "02-15", "02-22" }) Touch(s, At($"2026-{day} 12:00"));
        // Pre-migration backups, three of them in one second, between two daily ones.
        foreach (var time in new[] { "03-02 12:00", "03-03 08:00", "03-03 09:00", "03-03 10:00", "03-03 12:00", "03-04 12:00" }) Touch(s, At($"2026-{time}"));
        foreach (var suffix in new[] { 1, 2 }) File.WriteAllText(Path.Combine(s.Layout.BackupFolder, $"library-20260303-120000-{suffix}.db"), "");

        s.Backups.Rotate();

        Assert.Equal(
            [
                "library-20260201-120000.db", "library-20260208-120000.db", "library-20260215-120000.db", "library-20260222-120000.db",
                "library-20260303-080000.db", "library-20260303-090000.db", "library-20260303-100000.db", "library-20260303-120000-1.db",
                "library-20260303-120000-2.db", "library-20260303-120000.db", "library-20260304-120000.db",
            ],
            Left(s));
    }

    private const long Day = 24L * 3600 * 1000;

    private static List<string> Names(LibrarySession s) =>
        [.. Directory.GetFiles(s.Layout.BackupFolder).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal)];

    // What a start does with the daily backup; the name of the one made, or null when none was due.
    private static async Task<string?> Daily(LibrarySession s)
    {
        if (!s.Backups.IsDailyDue()) return null;
        var made = await s.Backups.CreateAsync("daily");
        s.Backups.Rotate(made: made);
        Assert.True(File.Exists(made), $"the backup just made is gone: {Path.GetFileName(made)}");
        return Path.GetFileName(made);
    }

    [Theory]
    [InlineData(-400)]   // the clock goes back: every backup there is lies in the future
    [InlineData(400)]    // the clock was once ahead, and is right again
    public async Task A_wrong_clock_neither_loses_the_new_backups_nor_the_others(int jumpDays)
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(At("2026-03-04 12:00"));
        await using var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore());
        var right = clock.NowMs;
        if (jumpDays > 0) clock.NowMs += jumpDays * Day;   // the bad spell comes first
        for (var i = 0; i < 40; i++, clock.NowMs += Day + 1000) Assert.NotNull(await Daily(s));
        var before = Names(s);
        Assert.InRange(before.Count, 8, 11);

        clock.NowMs = jumpDays > 0 ? right : right + jumpDays * Day;
        var made = new List<string>();
        for (var i = 0; i < 9; i++, clock.NowMs += Day + 1000)
        {
            made.Add(Assert.IsType<string>(await Daily(s)));
            Assert.Null(await Daily(s));   // and not again at the next start
        }

        var after = Names(s);
        Assert.Subset(after.ToHashSet(), before.ToHashSet());        // those stamped later than now are left alone
        Assert.Subset(after.ToHashSet(), made.TakeLast(7).ToHashSet());   // the new ones take their own places
        for (var i = 0; i < 60; i++, clock.NowMs += Day + 1000) await Daily(s);
        Assert.InRange(Names(s).Count, before.Count + 7, 22);
    }

    [Fact]
    public async Task A_clock_that_starts_over_at_every_boot_does_not_grow_the_folder_or_back_up_each_time()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(At("2026-03-04 12:00"));
        await using var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore());
        Assert.NotNull(await Daily(s));
        var good = Names(s)[0];
        var reset = At("2002-01-01 00:00");

        clock.NowMs = reset + 600_000;
        Assert.NotNull(await Daily(s));
        clock.NowMs = reset + 60_000;   // the next boot, earlier after the reset than the last backup was
        Assert.Null(await Daily(s));

        // Every boot earlier than the one before, so every backup there is lies ahead of the next.
        for (var i = 1; i <= 40; i++)
        {
            clock.NowMs = reset - i * 2 * Day;
            Assert.NotNull(await Daily(s));
        }

        Assert.InRange(Names(s).Count, 1, 23);
        Assert.Contains(good, Names(s));
    }

    [Fact]
    public async Task The_backup_just_made_survives_its_rotation_however_it_ranks()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(At("2026-03-04 12:00"));
        await using var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore());
        var made = await s.Backups.CreateAsync("x");
        clock.NowMs += 1000;
        await s.Backups.CreateAsync("y");

        s.Backups.Rotate(1, 0, made);

        Assert.True(File.Exists(made));
    }

    [Fact]
    public void Iso_week_spans_new_year()
    {
        // 2026-12-28 (Monday) to 2027-01-03 (Sunday) is week 53 of 2026.
        string[] backups =
        [
            "library-20261227-120000.db", "library-20261228-120000.db", "library-20261231-120000.db",
            "library-20270101-120000.db", "library-20270103-120000.db", "library-20270104-120000.db",
        ];

        var deleted = BackupService.ToDelete(backups, keep: 0, weeks: 10);

        Assert.Equal(["library-20270101-120000.db", "library-20261231-120000.db", "library-20261228-120000.db"], deleted);
    }

    [Theory]
    [InlineData("library-20261399-000000.db")]                       // no date
    [InlineData("library-20260101-000000-99999999999.db")]           // a suffix too long for int
    [InlineData("library-20260101-000000-\u0661.db")]                // a digit, but not an ASCII one
    [InlineData("library-\u0662\u0660\u0662\u0666\u0660\u0661\u0660\u0661-000000.db")]
    [InlineData("library-20260101-000000.db\n")]                     // possible on Linux; "$" in a pattern would let it through
    public async Task Foreign_names_are_left_alone(string name)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() && name.EndsWith('\n'), "Windows has no such file name");
        using var tmp = new TempDir();
        var clock = new FakeClock(At("2026-03-04 12:00"));
        await using var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore());
        Touch(s, clock.NowMs);
        string[] foreign = [Path.Combine(s.Layout.BackupFolder, name), Path.Combine(s.Layout.BackupFolder, name + ".partial")];
        foreach (var path in foreign) File.WriteAllText(path, "mine");

        Assert.Equal("library-20260304-120000.db", Path.GetFileName(BackupService.NewestIn(s.Files, s.Layout.BackupFolder)));
        s.Backups.Rotate(0, 0);
        Assert.All(foreign, path => Assert.True(File.Exists(path), path));
        Assert.Equal(foreign.Length, Directory.GetFiles(s.Layout.BackupFolder).Length);   // ours is gone
        Assert.True(s.Backups.IsDailyDue());

        await s.Backups.CreateAsync("x");   // sweeps what crashed backups left
        Assert.All(foreign, path => Assert.True(File.Exists(path), path));
    }

    [Fact]
    public void List_is_newest_first_with_kinds()
    {
        using var tmp = new TempDir();
        var layout = LibraryPaths.DefaultLayout(tmp.Path);
        Directory.CreateDirectory(layout.BackupFolder);
        void Write(string folder, string name, int bytes) => File.WriteAllBytes(Path.Combine(folder, name), new byte[bytes]);
        Write(layout.BackupFolder, "library-20260301-120000.db", 10);
        Write(layout.BackupFolder, "library-20260303-120000.db", 30);
        Write(layout.BackupFolder, "library-20260303-120000-1.db", 31);
        Write(tmp.Path, "library-replaced-20260302-120000.db", 20);
        Write(tmp.Path, "library-damaged-20260304-120000-2.db", 40);
        // Not listed: the database, journals, other names and dates that are none.
        foreach (var other in new[] { "library.db", "library-replaced-20260302-120000.db-wal", "library-replaced-99999999-999999.db", "library-20260305-120000.db" })
            Write(tmp.Path, other, 1);
        Write(layout.BackupFolder, "library-replaced-20260306-120000.db", 1);

        var list = BackupService.List(new FileStore(), layout);

        Assert.Equal(
            [
                ("library-damaged-20260304-120000-2.db", At("2026-03-04 12:00"), 40L, BackupKind.Replaced),
                ("library-20260303-120000-1.db", At("2026-03-03 12:00"), 31L, BackupKind.Backup),
                ("library-20260303-120000.db", At("2026-03-03 12:00"), 30L, BackupKind.Backup),
                ("library-replaced-20260302-120000.db", At("2026-03-02 12:00"), 20L, BackupKind.Replaced),
                ("library-20260301-120000.db", At("2026-03-01 12:00"), 10L, BackupKind.Backup),
            ],
            list.Select(b => (Path.GetFileName(b.Path), b.TimeMs, b.Bytes, b.Kind)));
    }

    [Fact]
    public async Task A_file_in_use_does_not_stop_the_rest()
    {
        using var tmp = new TempDir();
        var faults = new Dictionary<string, Exception>
        {
            ["library-20260303-120000.db"] = new IOException("in use"),
            ["library-20260302-120000.db"] = new UnauthorizedAccessException("read-only"),
        };
        var store = new DeleteHookStore(path =>
        {
            if (faults.TryGetValue(Path.GetFileName(path), out var e)) throw e;
        });
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(At("2026-03-04 12:00")), store);
        for (var day = 1; day <= 4; day++) Touch(s, At($"2026-03-{day:00} 12:00"));

        s.Backups.Rotate(1, 0);

        Assert.Equal(["library-20260302-120000.db", "library-20260303-120000.db", "library-20260304-120000.db"], Left(s));

        faults.Clear();
        s.Backups.Rotate(1, 0);

        Assert.Equal(["library-20260304-120000.db"], Left(s));
    }

    private static long At(string utc) =>
        DateTimeOffset.ParseExact(utc, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUnixTimeMilliseconds();

    private static void Touch(LibrarySession s, long timeMs)
    {
        Directory.CreateDirectory(s.Layout.BackupFolder);
        var stamp = DateTimeOffset.FromUnixTimeMilliseconds(timeMs).UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        File.WriteAllText(Path.Combine(s.Layout.BackupFolder, $"library-{stamp}.db"), "");
    }

    private static string[] Left(LibrarySession s) =>
        [.. Directory.GetFiles(s.Layout.BackupFolder).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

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
        s.Backups.Rotate(0, 0);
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
