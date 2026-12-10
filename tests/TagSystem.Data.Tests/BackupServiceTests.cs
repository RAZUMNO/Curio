using TagSystem.Data.Library;
using TagSystem.Media.Files;

namespace TagSystem.Data.Tests;

public class BackupServiceTests
{
    [Fact]
    public async Task Backups_are_complete_files_rotated_to_seven()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore());
        Assert.True(s.Backups.IsDailyDue());
        for (var i = 0; i < 9; i++)
        {
            await s.Backups.CreateAsync("test");
            clock.NowMs += 1000;
        }

        s.Backups.Rotate(7);
        var files = Directory.GetFiles(s.Layout.BackupFolder);
        Assert.Equal(7, files.Length);
        Assert.All(files, f => Assert.Matches(@"library-\d{8}-\d{6}\.db$", f));
        Assert.False(s.Backups.IsDailyDue());
        clock.NowMs += 25L * 3600 * 1000;
        Assert.True(s.Backups.IsDailyDue());
        Assert.Empty(Directory.GetFiles(s.Layout.BackupTempDir));
    }

    [Fact]
    public async Task Two_backups_in_the_same_second_replace_each_other()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(1_700_000_000_000), new FileStore());
        var a = await s.Backups.CreateAsync("a");
        var b = await s.Backups.CreateAsync("b");
        Assert.Equal(a, b);
        Assert.Single(Directory.GetFiles(s.Layout.BackupFolder));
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
        Assert.True(s.Backups.IsDailyDue());
    }
}
