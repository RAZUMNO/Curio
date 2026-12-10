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

    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Cancelling_a_queued_item_completes_it_promptly_and_never_runs_its_work()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("c.db"));
        using var gate = new ManualResetEventSlim();
        var blocker = db.Writer.RunAsync((_, _) => { gate.Wait(Bound); return 0; }, TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource();
        var ran = false;
        var queued = db.Writer.RunAsync((_, _) => { ran = true; return 0; }, cts.Token);
        await cts.CancelAsync();
        // Completes as cancelled while the blocker still holds the writer.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.WaitAsync(Bound, TestContext.Current.CancellationToken));
        Assert.False(blocker.IsCompleted);
        gate.Set();
        await blocker.WaitAsync(Bound, TestContext.Current.CancellationToken);
        await db.Writer.RunAsync((_, _) => 0, TestContext.Current.CancellationToken).WaitAsync(Bound, TestContext.Current.CancellationToken);
        Assert.False(ran);
    }

    [Fact]
    public async Task Cancelling_after_the_work_started_does_not_cancel_the_result()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("c2.db"));
        using var cts = new CancellationTokenSource();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var t = db.Writer.RunAsync((_, _) => { started.Set(); release.Wait(Bound); return 7; }, cts.Token);
        Assert.True(started.Wait(Bound, TestContext.Current.CancellationToken));
        await cts.CancelAsync();
        release.Set();
        Assert.Equal(7, await t.WaitAsync(Bound, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Original_exception_survives_when_work_commits_then_throws()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("e.db"));
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Writer.RunAsync<int>((_, tx) =>
        {
            tx.Commit();
            throw new InvalidOperationException("original");
        }, TestContext.Current.CancellationToken).WaitAsync(Bound, TestContext.Current.CancellationToken));
        Assert.Equal("original", e.Message);
    }

    [Fact]
    public async Task Re_entrant_use_from_inside_work_throws_instead_of_deadlocking()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("r.db"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Writer.RunAsync<int>((_, _) =>
            db.Writer.RunAsync((_, _) => 1).GetAwaiter().GetResult(), TestContext.Current.CancellationToken).WaitAsync(Bound, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Writer.RunAsync<int>((_, _) =>
        {
            db.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return 0;
        }, TestContext.Current.CancellationToken).WaitAsync(Bound, TestContext.Current.CancellationToken));
        // The writer is still usable.
        Assert.Equal(3, await db.Writer.RunAsync((_, _) => 3, TestContext.Current.CancellationToken).WaitAsync(Bound, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Dispose_with_items_still_queued_completes_and_settles_every_item()
    {
        using var tmp = new TempDir();
        var db = new SqliteDatabase(tmp.File("q.db"));
        var tasks = Enumerable.Range(0, 50).Select(i => db.Writer.RunAsync((_, _) => { Thread.Sleep(1); return i; })).ToList();
        await db.DisposeAsync().AsTask().WaitAsync(Bound, TestContext.Current.CancellationToken);
        await Task.WhenAll(tasks).WaitAsync(Bound, TestContext.Current.CancellationToken);
        Assert.All(tasks, t => Assert.True(t.IsCompleted));
    }
}
