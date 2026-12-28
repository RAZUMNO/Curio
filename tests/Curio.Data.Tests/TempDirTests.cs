using Microsoft.Data.Sqlite;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

/// <summary>The teardown checks of <see cref="TempDir"/> see what Windows would refuse to delete (Linux only).</summary>
public class TempDirTests
{
    private static void LinuxOnly() => Assert.SkipUnless(OperatingSystem.IsLinux(), "Open files are listed through /proc/self/fd.");

    [Fact]
    public void A_file_left_open_fails_the_teardown()
    {
        LinuxOnly();
        var tmp = new TempDir();
        var held = File.Create(tmp.File("held.bin"));
        try
        {
            var e = Assert.ThrowsAny<Exception>(tmp.Dispose);
            Assert.Contains("held.bin", e.Message);
            Assert.False(Directory.Exists(tmp.Path));   // deleted all the same: no leftovers on Linux
        }
        finally
        {
            held.Dispose();
        }
    }

    [Fact]
    public void A_closed_file_passes()
    {
        LinuxOnly();
        var tmp = new TempDir();
        File.WriteAllText(tmp.File("closed.txt"), "x");
        tmp.Dispose();
        Assert.False(Directory.Exists(tmp.Path));
    }

    // As git leaves its object files. Only Windows minds: there this failed every test that used git.
    [Fact]
    public void A_read_only_file_is_deleted_with_the_folder()
    {
        var tmp = new TempDir();
        var file = Directory.CreateDirectory(tmp.File(".git")).FullName + "/object";
        File.WriteAllText(file, "x");
        new FileInfo(file).IsReadOnly = true;
        tmp.Dispose();
        Assert.False(Directory.Exists(tmp.Path));
    }

    /// <summary>The Windows CI failure, on purpose: a closed connection whose command was left to the garbage collector.</summary>
    [Fact]
    public async Task A_command_left_to_the_garbage_collector_keeps_its_closed_connection_open()
    {
        LinuxOnly();
        using var tmp = new TempDir();
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = tmp.File("x.db"), Pooling = false }.ToString());
        c.Open();

        var e = await Assert.ThrowsAnyAsync<Exception>(() => TempDir.AssertClosesWithFinalizersHeldAsync(tmp.Path,
            use: () =>
            {
                var cmd = c.Cmd("SELECT 1");   // never disposed: leaked on purpose (CommandDisposalTests skips this line)
                cmd.ExecuteScalar();
                return Task.CompletedTask;
            },
            close: () =>
            {
                c.Dispose();
                return Task.CompletedTask;
            }));

        Assert.Contains("x.db", e.Message);
    }

    [Fact]
    public async Task A_disposed_command_lets_its_connection_close()
    {
        LinuxOnly();
        using var tmp = new TempDir();
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = tmp.File("x.db"), Pooling = false }.ToString());
        c.Open();

        await TempDir.AssertClosesWithFinalizersHeldAsync(tmp.Path,
            use: () =>
            {
                c.Cmd("SELECT 1").RunScalar();
                return Task.CompletedTask;
            },
            close: () =>
            {
                c.Dispose();
                return Task.CompletedTask;
            });
    }
}
