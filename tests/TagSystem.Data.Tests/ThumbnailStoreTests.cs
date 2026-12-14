using TagSystem.Core.Thumbs;
using TagSystem.Data.Sql;
using TagSystem.Data.Thumbs;
using TagSystem.Media.Files;

namespace TagSystem.Data.Tests;

public class ThumbnailStoreTests
{
    private static Task<ThumbnailStore> Open(TempDir tmp, FakeClock clock, TimeSpan? touchInterval = null) =>
        ThumbnailStore.OpenAsync(tmp.File("thumbs.db"), clock, new FileStore(), touchInterval ?? TimeSpan.FromSeconds(5));

    private static EncodedThumb Thumb(int bytes, byte fill = 1) => new(Enumerable.Repeat(fill, bytes).ToArray(), 10, 20);

    private static long LastAccess(ThumbnailStore store, long fileId, string kind)
    {
        using var c = store.Db.OpenReader();
        return (long)c.Cmd("SELECT last_access FROM thumbs WHERE file_id=$f AND kind=$k").P("$f", fileId).P("$k", kind).RunScalar()!;
    }

    [Fact]
    public async Task Creates_schema()
    {
        using var tmp = new TempDir();
        await using var store = await Open(tmp, new FakeClock(5));
        using var c = store.Db.OpenReader();
        var sql = (string)c.Cmd("SELECT sql FROM sqlite_master WHERE type='table' AND name='thumbs'").RunScalar()!;
        Assert.Contains("STRICT", sql, StringComparison.Ordinal);
        Assert.Contains("PRIMARY KEY (file_id, kind)", sql, StringComparison.Ordinal);
        Assert.Equal("ix_thumbs_lru", (string)c.Cmd("SELECT name FROM sqlite_master WHERE type='index' AND tbl_name='thumbs' AND sql LIKE '%(kind, last_access)%'").RunScalar()!);
        Assert.Equal(1, store.Db.UserVersion);
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() =>
            c.Cmd("INSERT INTO thumbs(file_id, kind, data, width, height, source_key, last_access) VALUES (1, 'big', x'00', 1, 1, 'k', 0)").RunNonQuery());
    }

    [Fact]
    public async Task Put_get_round_trip()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(100);
        await using var store = await Open(tmp, clock);
        Assert.Null(store.Get(1, ThumbKind.T256));

        await store.PutAsync(1, ThumbKind.T256, new EncodedThumb([1, 2, 3], 256, 128), "key-a");
        await store.PutAsync(1, ThumbKind.T768, new EncodedThumb([4, 5], 768, 384), "key-b");
        var small = store.Get(1, ThumbKind.T256)!;
        Assert.Equal((1L, ThumbKind.T256, 256, 128, "key-a"), (small.FileId, small.Kind, small.Width, small.Height, small.SourceKey));
        Assert.Equal([1, 2, 3], small.Data);
        Assert.Equal([4, 5], store.Get(1, ThumbKind.T768)!.Data);
        Assert.Null(store.Get(1, ThumbKind.Loop));
        Assert.Equal(100L, LastAccess(store, 1, "t768"));

        // A put replaces the row.
        await store.PutAsync(1, ThumbKind.T256, new EncodedThumb([9], 1, 1), "key-c");
        var replaced = store.Get(1, ThumbKind.T256)!;
        Assert.Equal("key-c", replaced.SourceKey);
        Assert.Equal([9], replaced.Data);

        await store.DeleteFilesAsync([1]);
        Assert.Null(store.Get(1, ThumbKind.T256));
        Assert.Null(store.Get(1, ThumbKind.T768));
    }

    [Fact]
    public async Task Touch_is_batched()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(100);
        var store = await Open(tmp, clock);
        try
        {
            await store.PutAsync(1, ThumbKind.T768, Thumb(10), "k");
            await store.PutAsync(2, ThumbKind.Loop, Thumb(10), "k");
            for (var i = 0; i < 50; i++)
            {
                clock.NowMs = 200 + i;
                store.Touch(1, ThumbKind.T768);
                store.Touch(2, ThumbKind.Loop);
            }

            // Within the 5 s window nothing is written yet.
            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.Equal(0, store.TouchFlushes);
            Assert.Equal(100L, LastAccess(store, 1, "t768"));
        }
        finally
        {
            await store.DisposeAsync();
        }

        Assert.Equal(1, store.TouchFlushes);   // dispose wrote them in one transaction
        await using var again = await Open(tmp, clock);
        Assert.Equal(249L, LastAccess(again, 1, "t768"));
        Assert.Equal(249L, LastAccess(again, 2, "loop"));
    }

    [Fact]
    public async Task Touches_are_flushed_by_the_timer_at_most_once_per_interval()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(100);
        var interval = TimeSpan.FromMilliseconds(300);
        await using var store = await Open(tmp, clock, interval);
        await store.PutAsync(1, ThumbKind.T768, Thumb(10), "k");

        var started = DateTime.UtcNow;
        clock.NowMs = 500;
        store.Touch(1, ThumbKind.T768);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (store.TouchFlushes == 0 && DateTime.UtcNow < deadline) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Equal(1, store.TouchFlushes);
        Assert.True(DateTime.UtcNow - started >= interval - TimeSpan.FromMilliseconds(20));
        Assert.Equal(500L, LastAccess(store, 1, "t768"));

        // Touches right after a flush wait for the next window.
        clock.NowMs = 600;
        store.Touch(1, ThumbKind.T768);
        Assert.Equal(1, store.TouchFlushes);
        Assert.Equal(500L, LastAccess(store, 1, "t768"));
    }

    [Fact]
    public async Task Evicts_oldest_t768_and_loop_never_t256()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(0);
        await using var store = await Open(tmp, clock);
        // t256 rows are big and old, but never evicted.
        clock.NowMs = 1;
        await store.PutAsync(1, ThumbKind.T256, Thumb(1000), "k");
        clock.NowMs = 10;
        await store.PutAsync(1, ThumbKind.T768, Thumb(100), "k");   // oldest
        clock.NowMs = 20;
        await store.PutAsync(2, ThumbKind.Loop, Thumb(100), "k");
        clock.NowMs = 30;
        await store.PutAsync(3, ThumbKind.T768, Thumb(100), "k");
        clock.NowMs = 40;
        await store.PutAsync(4, ThumbKind.T768, Thumb(100), "k");
        Assert.Equal(400L, store.CachedBytes);

        // A pending touch counts: file 2's loop is now the newest.
        clock.NowMs = 50;
        store.Touch(2, ThumbKind.Loop);

        Assert.Equal(2, await store.EvictToCapAsync(250));
        Assert.Null(store.Get(1, ThumbKind.T768));
        Assert.Null(store.Get(3, ThumbKind.T768));
        Assert.NotNull(store.Get(2, ThumbKind.Loop));
        Assert.NotNull(store.Get(4, ThumbKind.T768));
        Assert.NotNull(store.Get(1, ThumbKind.T256));
        Assert.Equal(200L, store.CachedBytes);

        Assert.Equal(0, await store.EvictToCapAsync(200));
        Assert.Equal(2, await store.EvictToCapAsync(0));
        Assert.NotNull(store.Get(1, ThumbKind.T256));
        Assert.Equal(0L, store.CachedBytes);
    }

    [Fact]
    public async Task Size_reports_kinds_and_file()
    {
        using var tmp = new TempDir();
        await using (var store = await Open(tmp, new FakeClock(0)))
        {
            await store.PutAsync(1, ThumbKind.T256, Thumb(300), "k");
            await store.PutAsync(2, ThumbKind.T256, Thumb(200), "k");
            await store.PutAsync(1, ThumbKind.T768, Thumb(1000), "k");
            await store.PutAsync(1, ThumbKind.Loop, Thumb(50), "k");
            await store.PutAsync(1, ThumbKind.T768, Thumb(700), "k");   // replaced: counted once
            var size = store.Size();
            Assert.Equal(500L, size.SmallBytes);
            Assert.Equal(750L, size.CachedBytes);
            var onDisk = new FileInfo(tmp.File("thumbs.db")).Length + (File.Exists(tmp.File("thumbs.db-wal")) ? new FileInfo(tmp.File("thumbs.db-wal")).Length : 0);
            Assert.Equal(onDisk, size.FileBytes);
            Assert.True(size.FileBytes > 0);

            await store.DeleteFilesAsync([2]);
            Assert.Equal(300L, store.Size().SmallBytes);
        }

        // The totals survive a reopen without a scan of the table.
        await using var again = await Open(tmp, new FakeClock(0));
        Assert.Equal((300L, 750L), (again.Size().SmallBytes, again.Size().CachedBytes));
    }

    [Fact]
    public async Task Clear_empties()
    {
        using var tmp = new TempDir();
        await using var store = await Open(tmp, new FakeClock(0));
        await store.PutAsync(1, ThumbKind.T256, Thumb(30), "k");
        await store.PutAsync(1, ThumbKind.T768, Thumb(30), "k");
        await store.PutAsync(2, ThumbKind.Loop, Thumb(30), "k");
        store.Touch(1, ThumbKind.T768);

        await store.ClearAsync();

        Assert.Null(store.Get(1, ThumbKind.T256));
        Assert.Null(store.Get(1, ThumbKind.T768));
        Assert.Null(store.Get(2, ThumbKind.Loop));
        Assert.Equal((0L, 0L), (store.Size().SmallBytes, store.Size().CachedBytes));
        using var c = store.Db.OpenReader();
        Assert.Equal(0L, (long)c.Cmd("SELECT count(*) FROM thumbs").RunScalar()!);
    }

    private static long Pragma(ThumbnailStore store, string name)
    {
        using var c = store.Db.OpenReader();
        return (long)c.Cmd($"PRAGMA {name}").RunScalar()!;
    }

    [Fact]
    public async Task A_new_thumbs_db_uses_incremental_auto_vacuum()
    {
        using var tmp = new TempDir();
        await using var store = await Open(tmp, new FakeClock(0));
        Assert.Equal(2L, Pragma(store, "auto_vacuum"));   // 2 = incremental
    }

    [Fact]
    public async Task Clear_gives_the_space_back_to_the_disk()
    {
        using var tmp = new TempDir();
        await using var store = await Open(tmp, new FakeClock(0));
        for (var i = 0; i < 200; i++) await store.PutAsync(i, i % 2 == 0 ? ThumbKind.T256 : ThumbKind.T768, Thumb(100_000, (byte)i), "k");
        var before = store.Size().FileBytes;
        Assert.True(before > 20_000_000, $"{before} bytes on disk before the clear");

        await store.ClearAsync();

        var after = store.Size().FileBytes;
        Assert.True(after < 8_000_000, $"{after} bytes on disk after the clear (before: {before})");
    }

    [Fact]
    public async Task A_large_eviction_gives_the_space_back_and_a_small_one_keeps_it_for_reuse()
    {
        using var tmp = new TempDir();
        await using var store = await Open(tmp, new FakeClock(0));
        store.VacuumAfterBytes = 5_000_000;
        for (var i = 0; i < 200; i++)
        {
            // Interleaved with t256 rows, so the freed pages are spread through the file.
            await store.PutAsync(i, ThumbKind.T256, Thumb(10_000, (byte)i), "k");
            await store.PutAsync(i, ThumbKind.T768, Thumb(100_000, (byte)i), "k");
        }

        await store.EvictToCapAsync(store.CachedBytes - 1_000_000);   // about 1 MB: below the threshold
        Assert.True(Pragma(store, "freelist_count") > 0);

        var before = store.Size().FileBytes;
        await store.EvictToCapAsync(0);   // about 19 MB
        Assert.Equal(0L, Pragma(store, "freelist_count"));
        var after = store.Size().FileBytes;
        Assert.True(after < before - 10_000_000, $"{after} bytes on disk after the eviction (before: {before})");
        Assert.Equal(200, Enumerable.Range(0, 200).Count(i => store.Get(i, ThumbKind.T256) is not null));
    }

    [Fact]
    public async Task A_large_write_does_not_leave_a_large_wal_behind()
    {
        using var tmp = new TempDir();
        await using var store = await Open(tmp, new FakeClock(0));
        await store.PutAsync(1, ThumbKind.Loop, Thumb(20_000_000), "k");   // one 20 MB transaction, checkpointed at its commit
        await store.PutAsync(2, ThumbKind.T256, Thumb(100), "k");          // the next write starts the WAL over

        var wal = new FileInfo(tmp.File("thumbs.db-wal")).Length;
        Assert.True(wal <= ThumbnailStore.JournalSizeLimitBytes + 65_536, $"WAL {wal} bytes");
    }

    [Fact]
    public async Task Eviction_reads_the_lru_order_from_an_index()
    {
        using var tmp = new TempDir();
        await using var store = await Open(tmp, new FakeClock(0));
        using var c = store.Db.OpenReader();
        var plan = new List<string>();
        using (var cmd = c.Cmd("EXPLAIN QUERY PLAN " + ThumbnailStore.EvictionOrderSql))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) plan.Add(r.GetString(3));
        }

        Assert.DoesNotContain(plan, p => p.Contains("TEMP B-TREE", StringComparison.Ordinal));
        Assert.Contains(plan, p => p.Contains("USING INDEX ix_thumbs_lru", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, p => p.StartsWith("SCAN thumbs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Dispose_closes_the_db_even_when_writing_the_access_times_fails()
    {
        using var tmp = new TempDir();
        var store = await Open(tmp, new FakeClock(0));
        store.Touch(1, (ThumbKind)99);   // not a kind the database knows: the flush throws

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await store.DisposeAsync());

        Assert.Throws<ObjectDisposedException>(() => store.Db.OpenReader());
    }

    [Fact]
    public async Task Delete_kinds_removes_only_those_rows()
    {
        using var tmp = new TempDir();
        await using var store = await Open(tmp, new FakeClock(0));
        await store.PutAsync(1, ThumbKind.T256, Thumb(30), "k");
        await store.PutAsync(1, ThumbKind.T768, Thumb(30), "k");
        await store.PutAsync(1, ThumbKind.Loop, Thumb(30), "k");

        await store.DeleteAsync(1, [ThumbKind.T256, ThumbKind.T768]);

        Assert.Null(store.Get(1, ThumbKind.T256));
        Assert.Null(store.Get(1, ThumbKind.T768));
        Assert.NotNull(store.Get(1, ThumbKind.Loop));
        Assert.Equal(30L, store.CachedBytes);
    }
}
