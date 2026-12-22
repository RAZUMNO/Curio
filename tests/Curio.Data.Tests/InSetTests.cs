using Microsoft.Data.Sqlite;
using Curio.Core.Search;
using Curio.Data.Search;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

public class InSetTests
{
    private const string Count = "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < $n) SELECT count(*) FROM n WHERE in_set($slot, i)";

    [Fact]
    public void Matches_the_sets()
    {
        using var c = Open(":memory:");
        using var sets = new InSet(c, [FileSet.FromSorted([2, 3, 5]), FileSet.FromSorted([7]), FileSet.Empty]);

        Assert.Equal("1,0,1,1,0,0", string.Join(',', new[] { (0, 2L), (0, 4L), (0, 5L), (1, 7L), (1, 2L), (2, 2L) }.Select(x => Scalar(c, x.Item1, x.Item2))));
        Assert.Equal(0L, Scalar(c, 0, -1));
        Assert.Equal(0L, Scalar(c, 0, (1L << 32) + 2));   // never cut short to 2
        Assert.Equal(3L, CountUpTo(c, 0, 10));
        Assert.False(sets.GaveUp);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(1L)]
    [InlineData(1L << 32)]
    public void Unknown_slot_is_an_error(long slot)
    {
        using var c = Open(":memory:");
        using var sets = new InSet(c, [FileSet.FromSorted([1])]);

        var e = Assert.Throws<SqliteException>(() => Scalar(c, slot, 1));

        Assert.Contains("in_set: no such set", e.Message, StringComparison.Ordinal);
        Assert.Equal(1L, Scalar(c, 0, 1));   // the connection is still good
    }

    [Fact]
    public void A_missing_set_is_refused_before_any_statement()
    {
        using var c = Open(":memory:");
        Assert.Throws<ArgumentException>(() => new InSet(c, [FileSet.Empty, null!]));
    }

    [Fact]
    public void Disposed_sets_are_refused()
    {
        using var c = Open(":memory:");
        new InSet(c, [FileSet.FromSorted([1])]).Dispose();

        var e = Assert.Throws<SqliteException>(() => Scalar(c, 0, 1));
        Assert.Contains("in_set: no sets on this connection", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pooled_connection_forgets_the_sets()
    {
        using var tmp = new TempDir();
        var cs = new SqliteConnectionStringBuilder { DataSource = tmp.File("pool.db"), Pooling = true }.ToString();
        using var first = new SqliteConnection(cs);
        first.Open();
        var handle = first.Handle!;
        using (new InSet(first, [FileSet.FromSorted([1])]))
            Assert.Equal(1L, Scalar(first, 0, 1));
        first.Close();

        var held = new List<SqliteConnection>();
        try
        {
            SqliteConnection again;
            do
            {
                Assert.True(held.Count < 20, "the pool never gave the same connection back");
                again = new SqliteConnection(cs);
                again.Open();
                held.Add(again);
            }
            while (!ReferenceEquals(again.Handle, handle));

            var e = Assert.Throws<SqliteException>(() => Scalar(again, 0, 1));
            Assert.Contains("in_set: no sets on this connection", e.Message, StringComparison.Ordinal);
        }
        finally
        {
            foreach (var c in held) c.Dispose();
            using var any = new SqliteConnection(cs);
            SqliteConnection.ClearPool(any);
        }
    }

    [Fact]
    public async Task Two_connections_keep_their_own_sets()
    {
        using var a = Open(":memory:");
        using var b = Open(":memory:");
        using var even = new InSet(a, [FileSet.FromSorted([.. Enumerable.Range(1, 500).Select(i => i * 2L)])]);
        using var tens = new InSet(b, [FileSet.FromSorted([.. Enumerable.Range(1, 100).Select(i => i * 10L)])]);

        var counts = await Task.WhenAll(
            Task.Run(() => Enumerable.Range(0, 50).Select(_ => CountUpTo(a, 0, 1000)).Distinct().ToArray(), TestContext.Current.CancellationToken),
            Task.Run(() => Enumerable.Range(0, 50).Select(_ => CountUpTo(b, 0, 1000)).Distinct().ToArray(), TestContext.Current.CancellationToken));

        Assert.Equal([500L], counts[0]);
        Assert.Equal([100L], counts[1]);
    }

    [Fact]
    public void Gives_up_after_the_limit()
    {
        using var c = Open(":memory:");
        var set = FileSet.FromSorted([1, 2]);
        using (var enough = new InSet(c, [set], maxCalls: 10))
        {
            Assert.Equal(2L, CountUpTo(c, 0, 10));
            Assert.False(enough.GaveUp);
        }

        using var tooFew = new InSet(c, [set], maxCalls: 9);
        var e = Assert.Throws<SqliteException>(() => CountUpTo(c, 0, 10));
        Assert.Contains("in_set: gave up", e.Message, StringComparison.Ordinal);
        Assert.True(tooFew.GaveUp);
    }

    [Fact]
    public async Task Survives_garbage_collection()
    {
        using var c = Open(":memory:");
        using var sets = new InSet(c, [FileSet.FromSorted([.. Enumerable.Range(1, 100_000).Select(i => i * 3L)])]);
        using var stop = new CancellationTokenSource();
        var collections = 0;
        var collector = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Interlocked.Increment(ref collections);
            }
        }, TestContext.Current.CancellationToken);

        try
        {
            // At least one statement runs while collections happen.
            do Assert.Equal(100_000L, CountUpTo(c, 0, 300_000));
            while (Volatile.Read(ref collections) < 3);
        }
        finally
        {
            await stop.CancelAsync();
            await collector;
        }
    }

    [Fact]
    public void Tag_search_self_test_prints_its_line() => Assert.Equal("tag search ok: 334 of 1000", TagSearchSelfTest.Run());

    [Fact]
    public void Tag_search_self_test_fails_on_a_wrong_count()
    {
        var e = Assert.Throws<InvalidOperationException>(() => TagSearchSelfTest.Run((c, _) => new InSet(c, [FileSet.FromSorted([1L, 4L])])));
        Assert.Equal("in_set matched 2 rows, not 334.", e.Message);
    }

    [Fact]
    public void Tag_search_self_test_accepts_only_the_refusal()
    {
        var e = Assert.Throws<SqliteException>(() => TagSearchSelfTest.Run((c, sets) => new ThenDrop(c, new InSet(c, sets))));
        Assert.Contains("no such table", e.Message, StringComparison.Ordinal);
    }

    // Makes the statement after the sets are gone fail for another reason.
    private sealed class ThenDrop(SqliteConnection c, IDisposable inner) : IDisposable
    {
        public void Dispose()
        {
            inner.Dispose();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DROP TABLE t";
            cmd.ExecuteNonQuery();
        }
    }

    private static SqliteConnection Open(string path)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        c.Open();
        return c;
    }

    private static long Scalar(SqliteConnection c, long slot, long id)
    {
        using var cmd = c.Cmd("SELECT in_set($slot, $id)").P("$slot", slot).P("$id", id);
        return (long)cmd.ExecuteScalar()!;
    }

    private static long CountUpTo(SqliteConnection c, long slot, long n)
    {
        using var cmd = c.Cmd(Count).P("$n", n).P("$slot", slot);
        return (long)cmd.ExecuteScalar()!;
    }
}
