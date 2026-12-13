using Microsoft.Data.Sqlite;
using TagSystem.Data.Migrations;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Tests;

public class SqliteDatabaseTests
{
    private const string Prefix = "TagSystem.Data.Migrations.Library.";
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Reader_connections_use_wal_and_foreign_keys()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("library.db"));
        using var c = db.OpenReader();
        Assert.Equal("wal", (string)c.Cmd("PRAGMA journal_mode").RunScalar()!);
        Assert.Equal(1L, (long)c.Cmd("PRAGMA foreign_keys").RunScalar()!);
        Assert.Equal(1L, (long)c.Cmd("PRAGMA synchronous").RunScalar()!);
        Assert.Equal(5000L, (long)c.Cmd("PRAGMA busy_timeout").RunScalar()!);
        Assert.Equal(2L, (long)c.Cmd("PRAGMA temp_store").RunScalar()!);
    }

    [Fact]
    public async Task Writer_connection_has_the_same_pragmas()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("library.db"));
        var pragmas = await db.Writer.RunAsync((c, tx) => new[]
        {
            (string)c.Cmd("PRAGMA journal_mode", tx).RunScalar()!,
            c.Cmd("PRAGMA foreign_keys", tx).RunScalar()!.ToString()!,
            c.Cmd("PRAGMA synchronous", tx).RunScalar()!.ToString()!,
            c.Cmd("PRAGMA busy_timeout", tx).RunScalar()!.ToString()!,
            c.Cmd("PRAGMA temp_store", tx).RunScalar()!.ToString()!,
        }, TestContext.Current.CancellationToken).WaitAsync(Bound, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "wal", "1", "1", "5000", "2" }, pragmas);
    }

    [Fact]
    public async Task Writer_still_writes_after_a_reader_was_opened_and_disposed()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("library.db"));
        Assert.Equal(0, db.UserVersion);
        using (db.OpenReader()) { }
        await db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TABLE t(x INTEGER)", tx).RunNonQuery(), TestContext.Current.CancellationToken)
            .WaitAsync(Bound, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Migrating_on_a_reader_connection_then_writing_succeeds()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("library.db"));
        using (var c = db.OpenReader())
            Assert.Equal(1, Migrator.Migrate(c, Prefix, null));
        await db.Writer.RunAsync((c, tx) => c.Cmd("INSERT INTO settings(key, value) VALUES ('k', 'v')", tx).RunNonQuery(), TestContext.Current.CancellationToken)
            .WaitAsync(Bound, TestContext.Current.CancellationToken);
        Assert.Equal(1, db.UserVersion);
    }

    [Fact]
    public async Task Dispose_releases_the_database_files()
    {
        using var tmp = new TempDir();
        var path = tmp.File("library.db");
        var db = new SqliteDatabase(path);
        await db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TABLE t(x INTEGER)", tx).RunNonQuery(), TestContext.Current.CancellationToken)
            .WaitAsync(Bound, TestContext.Current.CancellationToken);
        _ = db.UserVersion;
        await db.DisposeAsync().AsTask().WaitAsync(Bound, TestContext.Current.CancellationToken);

        if (Directory.Exists("/proc/self/fd"))
        {
            var open = Directory.GetFiles("/proc/self/fd")
                .Select(f => new FileInfo(f).LinkTarget)
                .Where(t => t is not null && t.StartsWith(path, StringComparison.Ordinal))
                .ToList();
            Assert.Empty(open);
        }
        Assert.False(File.Exists(path + "-wal"));
        File.Move(path, tmp.File("moved.db"));
    }

    /// <summary>
    /// Windows CI (ts-ahp.5): a command that is not disposed leaves its statement to the finalizer, and a connection
    /// closed before that runs stays open and keeps library.db locked. Opening the writer (its pragmas) leaves no such command.
    /// </summary>
    [Fact]
    public async Task Dispose_releases_the_database_files_even_while_the_finalizer_thread_lags()
    {
        using var tmp = new TempDir();
        var db = new SqliteDatabase(tmp.File("library.db"));
        await TempDir.AssertClosesWithFinalizersHeldAsync(tmp.Path,
            use: async () =>
            {
                await db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TABLE t(x INTEGER)", tx).RunNonQuery(), TestContext.Current.CancellationToken)
                    .WaitAsync(Bound, TestContext.Current.CancellationToken);
                Assert.Equal(0, db.UserVersion);
            },
            close: () => db.DisposeAsync().AsTask());
    }

    [Fact]
    public async Task Unopenable_database_fails_items_without_hanging_and_dispose_completes()
    {
        using var tmp = new TempDir();
        var path = tmp.File("bad.db");
        await File.WriteAllTextAsync(path, "this is definitely not a sqlite database file, just some text padding it out to more than a page of junk. " + new string('x', 5000), TestContext.Current.CancellationToken);
        var db = new SqliteDatabase(path);
        await Assert.ThrowsAsync<SqliteException>(() => db.Writer.RunAsync((_, _) => 1, TestContext.Current.CancellationToken).WaitAsync(Bound, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<SqliteException>(() => db.Writer.RunAsync((_, _) => 2, TestContext.Current.CancellationToken).WaitAsync(Bound, TestContext.Current.CancellationToken));
        await db.DisposeAsync().AsTask().WaitAsync(Bound, TestContext.Current.CancellationToken);
    }
}
