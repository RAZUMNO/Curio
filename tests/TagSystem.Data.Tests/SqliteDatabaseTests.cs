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
        Assert.Equal("wal", (string)c.Cmd("PRAGMA journal_mode").ExecuteScalar()!);
        Assert.Equal(1L, (long)c.Cmd("PRAGMA foreign_keys").ExecuteScalar()!);
        Assert.Equal(1L, (long)c.Cmd("PRAGMA synchronous").ExecuteScalar()!);
        Assert.Equal(5000L, (long)c.Cmd("PRAGMA busy_timeout").ExecuteScalar()!);
        Assert.Equal(2L, (long)c.Cmd("PRAGMA temp_store").ExecuteScalar()!);
    }

    [Fact]
    public async Task Writer_connection_has_the_same_pragmas()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("library.db"));
        var pragmas = await db.Writer.RunAsync((c, tx) => new[]
        {
            (string)c.Cmd("PRAGMA journal_mode", tx).ExecuteScalar()!,
            c.Cmd("PRAGMA foreign_keys", tx).ExecuteScalar()!.ToString()!,
            c.Cmd("PRAGMA synchronous", tx).ExecuteScalar()!.ToString()!,
            c.Cmd("PRAGMA busy_timeout", tx).ExecuteScalar()!.ToString()!,
            c.Cmd("PRAGMA temp_store", tx).ExecuteScalar()!.ToString()!,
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
        await db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TABLE t(x INTEGER)", tx).ExecuteNonQuery(), TestContext.Current.CancellationToken)
            .WaitAsync(Bound, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Migrating_on_a_reader_connection_then_writing_succeeds()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("library.db"));
        using (var c = db.OpenReader())
            Assert.Equal(1, Migrator.Migrate(c, Prefix, null));
        await db.Writer.RunAsync((c, tx) => c.Cmd("INSERT INTO settings(key, value) VALUES ('k', 'v')", tx).ExecuteNonQuery(), TestContext.Current.CancellationToken)
            .WaitAsync(Bound, TestContext.Current.CancellationToken);
        Assert.Equal(1, db.UserVersion);
    }

    [Fact]
    public async Task Dispose_releases_the_database_files()
    {
        using var tmp = new TempDir();
        var path = tmp.File("library.db");
        var db = new SqliteDatabase(path);
        await db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TABLE t(x INTEGER)", tx).ExecuteNonQuery(), TestContext.Current.CancellationToken)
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
