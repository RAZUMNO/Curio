using Microsoft.Data.Sqlite;
using Curio.Data.Import;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

public class CommitBatcherTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static long Count(SqliteDatabase db, string table)
    {
        using var c = db.OpenReader();
        return (long)c.Cmd($"SELECT count(*) FROM {table}").RunScalar()!;
    }

    [Fact]
    public async Task A_failing_item_rolls_back_alone()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("b.db"));
        await db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TABLE t(x INTEGER UNIQUE); CREATE TABLE log(i INTEGER)", tx).RunNonQuery(), Ct);
        // The batch closes on its 10th item, so all ten share one transaction however slowly they arrive.
        await using var batcher = new CommitBatcher(db.Writer, maxItems: 10, maxDelayMs: 600_000);
        var tasks = Enumerable.Range(0, 10).Select(i => batcher.CommitAsync((c, tx) =>
        {
            c.Cmd("INSERT INTO log VALUES($i)", tx).P("$i", i).RunNonQuery();                // succeeds for every item
            c.Cmd("INSERT INTO t VALUES($x)", tx).P("$x", i == 3 ? 2 : i).RunNonQuery();   // item 3 duplicates item 2
            return i * 10;
        })).ToList();

        var e = await Assert.ThrowsAsync<SqliteException>(() => tasks[3].WaitAsync(Timeout, Ct));
        Assert.Equal(19, e.SqliteErrorCode);
        var results = await Task.WhenAll(tasks.Where((_, i) => i != 3)).WaitAsync(Timeout, Ct);
        Assert.Equal([0, 10, 20, 40, 50, 60, 70, 80, 90], results);
        Assert.Equal(1, batcher.TransactionsForTests);
        Assert.Equal(9L, Count(db, "t"));                 // committed and visible to readers once the tasks complete
        Assert.Equal(9L, Count(db, "log"));               // item 3's first statement was rolled back with it
        using var r = db.OpenReader();
        Assert.Equal(0L, (long)r.Cmd("SELECT count(*) FROM log WHERE i=3").RunScalar()!);
    }

    [Fact]
    public async Task Pending_counts_commits_from_the_call_until_the_batch_finishes()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("b.db"));
        await db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TABLE t(x INTEGER)", tx).RunNonQuery(), Ct);
        await using var batcher = new CommitBatcher(db.Writer, maxItems: 2, maxDelayMs: 600_000);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var blocker = db.Writer.RunAsync((_, _) =>
        {
            started.TrySetResult();
            release.Wait(Timeout);
            return 0;
        }, Ct);
        await started.Task.WaitAsync(Timeout, Ct);
        Assert.Equal(0, batcher.Pending);

        var first = batcher.CommitAsync((c, tx) => c.Cmd("INSERT INTO t VALUES(1)", tx).RunNonQuery());
        Assert.Equal(1, batcher.Pending);                       // counted at once: the batch window is still open
        var second = batcher.CommitAsync((c, tx) => c.Cmd("INSERT INTO t VALUES(2)", tx).RunNonQuery());
        Assert.Equal(2, batcher.Pending);                       // now the batch is full and waits behind the blocker
        release.Set();
        await Task.WhenAll(first, second, blocker).WaitAsync(Timeout, Ct);
        Assert.Equal(0, batcher.Pending);

        await batcher.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => batcher.CommitAsync((_, _) => 0).WaitAsync(Timeout, Ct));
        Assert.Equal(0, batcher.Pending);                       // a refused commit is not pending
    }

    [Fact]
    public async Task A_failed_commit_faults_every_item_and_the_batcher_keeps_working()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("b.db"));
        await db.Writer.RunAsync((c, tx) => c.Cmd("""
            CREATE TABLE p(id INTEGER PRIMARY KEY);
            CREATE TABLE ch(x INTEGER, pid INTEGER REFERENCES p(id) DEFERRABLE INITIALLY DEFERRED);
            """, tx).RunNonQuery(), Ct);
        await using var batcher = new CommitBatcher(db.Writer, maxItems: 4, maxDelayMs: 600_000);
        // Item 1's deferred foreign key passes its savepoint and fails only at COMMIT, so the whole transaction fails.
        var tasks = Enumerable.Range(0, 4).Select(i => batcher.CommitAsync((c, tx) =>
            c.Cmd("INSERT INTO ch VALUES($x, $p)", tx).P("$x", i).P("$p", i == 1 ? 99 : null).RunNonQuery())).ToList();

        foreach (var t in tasks)
        {
            var e = await Assert.ThrowsAsync<SqliteException>(() => t.WaitAsync(Timeout, Ct));
            Assert.Equal(19, e.SqliteErrorCode);
        }

        Assert.Equal(0L, Count(db, "ch"));
        var after = Enumerable.Range(0, 4).Select(i => batcher.CommitAsync((c, tx) =>
            c.Cmd("INSERT INTO ch VALUES($x, NULL)", tx).P("$x", i).RunNonQuery())).ToList();
        await Task.WhenAll(after).WaitAsync(Timeout, Ct);
        Assert.Equal(4L, Count(db, "ch"));
        Assert.Equal(2, batcher.TransactionsForTests);
    }

    [Fact]
    public async Task A_lone_item_commits_when_the_delay_ends()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("b.db"));
        await using var batcher = new CommitBatcher(db.Writer, maxItems: 64, maxDelayMs: 20);
        var r = await batcher.CommitAsync((c, tx) => (long)c.Cmd("SELECT 42", tx).RunScalar()!).WaitAsync(Timeout, Ct);
        Assert.Equal(42L, r);
        Assert.Equal(1, batcher.TransactionsForTests);
    }

    [Fact]
    public async Task Commits_after_dispose_fail()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("b.db"));
        var batcher = new CommitBatcher(db.Writer, maxItems: 64, maxDelayMs: 20);
        await batcher.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => batcher.CommitAsync((c, tx) => 1).WaitAsync(Timeout, Ct));
    }
}
