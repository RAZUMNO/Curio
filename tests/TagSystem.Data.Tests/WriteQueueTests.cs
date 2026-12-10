using TagSystem.Data.Sql;

namespace TagSystem.Data.Tests;

public class WriteQueueTests
{
    [Fact]
    public async Task Work_items_never_overlap_and_failures_roll_back()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("w.db"));
        await db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TABLE t(x INTEGER)", tx).ExecuteNonQuery(), TestContext.Current.CancellationToken);
        var active = 0; var maxActive = 0;
        var tasks = Enumerable.Range(0, 20).Select(i => db.Writer.RunAsync((c, tx) =>
        {
            var now = Interlocked.Increment(ref active);
            maxActive = Math.Max(maxActive, now);
            c.Cmd("INSERT INTO t VALUES ($x)", tx).P("$x", i).ExecuteNonQuery();
            Thread.Sleep(2);
            Interlocked.Decrement(ref active);
            if (i == 5) throw new InvalidOperationException("boom");
            return i;
        })).ToList();
        await Assert.ThrowsAsync<InvalidOperationException>(() => tasks[5]);
        await Task.WhenAll(tasks.Where((_, i) => i != 5));
        Assert.Equal(1, maxActive);
        var count = await db.Writer.RunAsync((c, tx) => (long)c.Cmd("SELECT count(*) FROM t", tx).ExecuteScalar()!, TestContext.Current.CancellationToken);
        Assert.Equal(19L, count);
    }

    [Fact]
    public async Task Run_after_dispose_fails_and_cancelled_token_skips_work()
    {
        using var tmp = new TempDir();
        var db = new SqliteDatabase(tmp.File("d.db"));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var ran = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.Writer.RunAsync((_, _) => { ran = true; return 0; }, cts.Token));
        Assert.False(ran);
        await db.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => db.Writer.RunAsync((_, _) => 0, TestContext.Current.CancellationToken));
    }
}
