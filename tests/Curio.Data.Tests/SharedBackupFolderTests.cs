using Curio.Core.Library;
using Curio.Data.Library;
using Curio.Media.Files;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tests;

/// <summary>Two libraries with one backup folder: neither restores, lists as its own, counts or deletes the other's backups.</summary>
public sealed class SharedBackupFolderTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeClock _clock = new(1_700_000_000_000);

    public void Dispose() => _tmp.Dispose();

    private string Root => Path.Combine(_tmp.Path, "mine");
    private string Database => Path.Combine(Root, "library.db");
    private string Shared => Path.Combine(_tmp.Path, "drive");

    private async Task<LibrarySession> Library(string name)
    {
        var root = Path.Combine(_tmp.Path, name);
        if (File.Exists(Path.Combine(root, "library.db"))) return await LibrarySession.OpenAsync(root, _clock, new FileStore());
        var s = await LibrarySession.CreateAsync(root, _clock, new FileStore());
        await s.SaveSettingsAsync(s.Settings with { BackupFolder = Shared });
        return s;
    }

    private async Task<string> Backup(string library)
    {
        _clock.NowMs += 60_000;
        await using var s = await Library(library);
        return s.Backups.Create("daily");
    }

    private static void Run(string database, string sql)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private const string DropId = "DELETE FROM settings WHERE key = 'library_id'";

    private Task<string> RestoreNewest() => LibraryRestore.RestoreNewestAsync(Root, new FileStore(), _clock);

    private async Task AssertTheUserChooses()
    {
        var database = File.ReadAllBytes(Database);

        var e = await Assert.ThrowsAsync<FileNotFoundException>(RestoreNewest);

        Assert.Equal(LibraryRestore.Choose, e.Message);
        Assert.Equal(database, File.ReadAllBytes(Database));
        Assert.Empty(Directory.GetFiles(Root, "library-damaged-*"));
        Assert.Empty(Directory.GetFiles(Root, "*.restore-*"));
    }

    [Fact]
    public async Task Another_librarys_backup_is_neither_listed_nor_taken()
    {
        var mine = await Backup("mine");
        var theirs = await Backup("theirs");

        var closed = LibraryRestore.List(Root, new FileStore());
        await using (var s = await Library("mine"))
        {
            Assert.Equal([mine], BackupService.List(new FileStore(), s.Layout).Select(b => b.Path));
        }

        Assert.Equal([mine], closed.Select(b => b.Path));
        await Assert.ThrowsAsync<FileNotFoundException>(() => LibraryRestore.RestoreAsync(Root, theirs, new FileStore(), _clock));
        Assert.Equal(Path.GetFileName(mine), await RestoreNewest());
    }

    [Fact]
    public async Task With_only_another_librarys_backups_there_is_none()
    {
        await Backup("theirs");
        await using (await Library("mine")) { }

        var e = await Assert.ThrowsAsync<FileNotFoundException>(RestoreNewest);

        Assert.Equal(LibraryRestore.NoBackup, e.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Backups_without_an_id_stay_listed_and_are_not_taken_by_themselves(bool unreadable)
    {
        var mine = await Backup("mine");
        if (unreadable) File.WriteAllText(mine, "no database");
        else Run(mine, DropId);

        Assert.Equal([mine], LibraryRestore.List(Root, new FileStore()).Select(b => b.Path));
        await AssertTheUserChooses();
    }

    [Fact]
    public async Task A_library_without_an_id_does_not_take_from_a_shared_folder()
    {
        var mine = await Backup("mine");
        Run(Database, DropId);

        Assert.Equal([mine], LibraryRestore.List(Root, new FileStore()).Select(b => b.Path));
        await AssertTheUserChooses();
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("empty")]
    public async Task With_settings_that_cannot_be_read_the_user_chooses(string damage)
    {
        await using (var s = await LibrarySession.CreateAsync(Root, _clock, new FileStore())) s.Backups.Create("daily");
        foreach (var suffix in new[] { "-wal", "-shm" }) File.Delete(Database + suffix);
        File.WriteAllText(Database, damage == "empty" ? "" : new string('x', 8192));

        await AssertTheUserChooses();
    }

    [Fact]
    public async Task The_rotation_counts_and_deletes_only_this_librarys_backups()
    {
        var old = await Backup("mine");
        var theirs = new[] { await Backup("theirs"), await Backup("theirs") };
        var mine = await Backup("mine");
        var last = await Backup("theirs");

        await using (var s = await Library("mine")) s.Backups.Rotate(keep: 1, weeks: 0);

        Assert.False(File.Exists(old));
        Assert.All([.. theirs, mine, last], path => Assert.True(File.Exists(path), path));
    }

    [Fact]
    public async Task Without_an_id_the_rotation_deletes_nothing_in_a_shared_folder()
    {
        var all = new[] { await Backup("theirs"), await Backup("mine"), await Backup("mine") };
        Run(all[1], DropId);

        await using (var s = await Library("mine"))
        {
            Run(Database, DropId);   // opening gave it one again
            s.Backups.Rotate(keep: 0, weeks: 0);
        }

        Assert.All(all, path => Assert.True(File.Exists(path), path));
    }

    [Fact]
    public async Task Another_librarys_backup_does_not_stop_the_daily_one()
    {
        await using (await Library("mine")) { }
        await Backup("theirs");

        await using var s = await Library("mine");
        Assert.True(s.Backups.IsDailyDue());
        s.Backups.Create("daily");
        Assert.False(s.Backups.IsDailyDue());
    }
}
