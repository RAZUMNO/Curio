using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using TagSystem.Core.Files;
using TagSystem.Core.Thumbs;
using TagSystem.Core.Time;
using TagSystem.Data.Migrations;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Thumbs;

/// <summary>One stored thumbnail (spec §4 <c>thumbs</c>).</summary>
public sealed record ThumbRow(long FileId, ThumbKind Kind, byte[] Data, int Width, int Height, string SourceKey);

/// <summary>
/// What the thumbnail cache takes: <paramref name="SmallBytes"/> of <c>t256</c> (never evicted), <paramref name="CachedBytes"/>
/// of <c>t768</c> and <c>loop</c> (under the cache cap), and <paramref name="FileBytes"/> of <c>thumbs.db</c> and its WAL on disk.
/// </summary>
public sealed record ThumbCacheSize(long SmallBytes, long CachedBytes, long FileBytes);

/// <summary>
/// <c>thumbs.db</c> (spec §4, §7.1): disposable, with its own migrations, never backed up. Reads use pooled readers, writes its
/// own writer queue. <c>t768</c> and <c>loop</c> rows share one LRU cap (<see cref="EvictToCapAsync"/>); their access
/// times are collected by <see cref="Touch"/> and written in one transaction at most once per flush interval (5 s), and
/// on dispose. Byte totals per kind are kept by triggers in the database, so no call scans the thumbnails. The file uses
/// incremental auto-vacuum: a clear, and an eviction that frees a lot, give the space back to the disk.
/// </summary>
public sealed class ThumbnailStore : IAsyncDisposable
{
    internal const string MigrationPrefix = "TagSystem.Data.Migrations.Thumbs.";
    internal static readonly TimeSpan DefaultTouchInterval = TimeSpan.FromSeconds(5);

    /// <summary>The WAL is cut back to this size after a checkpoint, so one large write does not leave a large WAL behind.</summary>
    internal const long JournalSizeLimitBytes = 4L << 20;

    /// <summary>
    /// Eviction order: the oldest access first. One arm per kind, each read in order from <c>ix_thumbs_lru(kind,
    /// last_access)</c> and merged, so no sort of every cached row.
    /// </summary>
    internal const string EvictionOrderSql = """
        SELECT file_id, kind, length(data), last_access FROM thumbs WHERE kind = 't768'
        UNION ALL
        SELECT file_id, kind, length(data), last_access FROM thumbs WHERE kind = 'loop'
        ORDER BY last_access
        """;

    private readonly IClock _clock;
    private readonly IFileStore _files;
    private readonly TimeSpan _touchInterval;
    private readonly ConcurrentDictionary<(long FileId, ThumbKind Kind), long> _touches = new();
    private readonly object _touchLock = new();
    private readonly Timer _timer;
    private bool _flushScheduled;
    private bool _disposed;
    private Task _flushing = Task.CompletedTask;
    private long _smallBytes;
    private long _cachedBytes;
    private int _touchFlushes;

    private ThumbnailStore(SqliteDatabase db, IClock clock, IFileStore files, TimeSpan touchInterval, (long Small, long Cached) totals)
    {
        Db = db;
        _clock = clock;
        _files = files;
        _touchInterval = touchInterval;
        _smallBytes = totals.Small;
        _cachedBytes = totals.Cached;
        _timer = new Timer(_ => OnTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    internal SqliteDatabase Db { get; }

    /// <summary>An eviction that frees at least this much gives the space back to the disk (tests lower it).</summary>
    internal long VacuumAfterBytes { get; set; } = 64L << 20;

    /// <summary><c>t768</c> + <c>loop</c> bytes, as of the last write.</summary>
    public long CachedBytes => Interlocked.Read(ref _cachedBytes);

    /// <summary>Writes that applied collected access times (tests).</summary>
    internal int TouchFlushes => Volatile.Read(ref _touchFlushes);

    /// <summary>Opens (creating it when missing) and migrates <c>thumbs.db</c>.</summary>
    /// <exception cref="SqliteException">The file is not a usable SQLite database.</exception>
    /// <exception cref="DatabaseTooNewException">A newer app made it.</exception>
    public static Task<ThumbnailStore> OpenAsync(string path, IClock clock, IFileStore files) =>
        OpenAsync(path, clock, files, DefaultTouchInterval);

    internal static async Task<ThumbnailStore> OpenAsync(string path, IClock clock, IFileStore files, TimeSpan touchInterval)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(files);
        var db = new SqliteDatabase(path);
        try
        {
            (long, long) totals;
            using (var c = db.OpenReader())
            {
                UseIncrementalVacuumWhenNew(c);
                Migrator.Migrate(c, MigrationPrefix, null);
                totals = ReadTotals(c, null);
            }

            // The writer's own connection setting: it is the one that restarts the WAL after a checkpoint.
            await db.Writer.RunAsync((c, tx) =>
            {
                using var cmd = c.Cmd($"PRAGMA journal_size_limit = {JournalSizeLimitBytes}", tx);
                return cmd.ExecuteNonQuery();
            }).ConfigureAwait(false);
            return new ThumbnailStore(db, clock, files, touchInterval, totals);
        }
        catch
        {
            await db.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Auto-vacuum can only be chosen before the first table exists; a new file gets it, then is rewritten (empty) to apply it.</summary>
    private static void UseIncrementalVacuumWhenNew(SqliteConnection c)
    {
        using (var cmd = c.Cmd("SELECT count(*) FROM sqlite_master"))
        {
            if ((long)cmd.ExecuteScalar()! > 0) return;
        }

        using (var cmd = c.Cmd("PRAGMA auto_vacuum = INCREMENTAL")) cmd.ExecuteNonQuery();
        using (var cmd = c.Cmd("VACUUM")) cmd.ExecuteNonQuery();
    }

    internal static string ToDb(ThumbKind kind) => kind switch
    {
        ThumbKind.T256 => "t256",
        ThumbKind.T768 => "t768",
        ThumbKind.Loop => "loop",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown thumbnail kind."),
    };

    public ThumbRow? Get(long fileId, ThumbKind kind)
    {
        using var c = Db.OpenReader();
        using var cmd = c.Cmd("SELECT data, width, height, source_key FROM thumbs WHERE file_id=$f AND kind=$k")
            .P("$f", fileId).P("$k", ToDb(kind));
        using var r = cmd.ExecuteReader();
        return r.Read() ? new ThumbRow(fileId, kind, (byte[])r.GetValue(0), r.GetInt32(1), r.GetInt32(2), r.GetString(3)) : null;
    }

    /// <summary>Stores (or replaces) a thumbnail; its access time is now.</summary>
    public Task PutAsync(long fileId, ThumbKind kind, EncodedThumb thumb, string sourceKey)
    {
        ArgumentNullException.ThrowIfNull(thumb);
        ArgumentNullException.ThrowIfNull(sourceKey);
        var now = _clock.NowMs;
        return Db.Writer.RunAsync((c, tx) =>
        {
            using (var cmd = c.Cmd("""
                       INSERT INTO thumbs(file_id, kind, data, width, height, source_key, last_access)
                       VALUES($f, $k, $d, $w, $h, $s, $t)
                       ON CONFLICT(file_id, kind) DO UPDATE SET data=excluded.data, width=excluded.width, height=excluded.height,
                         source_key=excluded.source_key, last_access=excluded.last_access
                       """, tx)
                       .P("$f", fileId).P("$k", ToDb(kind)).P("$d", thumb.Data).P("$w", thumb.Width).P("$h", thumb.Height)
                       .P("$s", sourceKey).P("$t", now))
            {
                cmd.ExecuteNonQuery();
            }

            SetTotals(ReadTotals(c, tx));
            return 0;
        });
    }

    /// <summary>Removes every thumbnail of these files (purged).</summary>
    public Task DeleteFilesAsync(IReadOnlyCollection<long> fileIds)
    {
        ArgumentNullException.ThrowIfNull(fileIds);
        return Db.Writer.RunAsync((c, tx) =>
        {
            using (var cmd = c.Cmd("DELETE FROM thumbs WHERE file_id=$f", tx))
            {
                var p = cmd.Parameters.Add("$f", SqliteType.Integer);
                foreach (var id in fileIds)
                {
                    p.Value = id;
                    cmd.ExecuteNonQuery();
                }
            }

            SetTotals(ReadTotals(c, tx));
            return 0;
        });
    }

    /// <summary>Removes the given kinds of one file's thumbnails (a new thumbnail time makes them stale).</summary>
    public Task DeleteAsync(long fileId, IReadOnlyCollection<ThumbKind> kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return Db.Writer.RunAsync((c, tx) =>
        {
            using (var cmd = c.Cmd("DELETE FROM thumbs WHERE file_id=$f AND kind=$k", tx))
            {
                cmd.Parameters.AddWithValue("$f", fileId);
                var k = cmd.Parameters.Add("$k", SqliteType.Text);
                foreach (var kind in kinds)
                {
                    k.Value = ToDb(kind);
                    cmd.ExecuteNonQuery();
                }
            }

            SetTotals(ReadTotals(c, tx));
            return 0;
        });
    }

    /// <summary>
    /// Records that a thumbnail was shown now. Collected in memory and written in one transaction at most once per flush
    /// interval, by an eviction, and on dispose; a thumbnail that is not stored is ignored then.
    /// </summary>
    public void Touch(long fileId, ThumbKind kind)
    {
        var now = _clock.NowMs;
        _touches.AddOrUpdate((fileId, kind), now, (_, old) => Math.Max(old, now));
        lock (_touchLock)
        {
            if (_flushScheduled || _disposed) return;
            _flushScheduled = true;
            _timer.Change(_touchInterval, Timeout.InfiniteTimeSpan);
        }
    }

    public ThumbCacheSize Size()
    {
        var fileBytes = (_files.Stat(Db.Path)?.Size ?? 0) + (_files.Stat(Db.Path + "-wal")?.Size ?? 0);
        return new ThumbCacheSize(Interlocked.Read(ref _smallBytes), CachedBytes, fileBytes);
    }

    /// <summary>
    /// Deletes <c>t768</c> and <c>loop</c> rows, least recently used first (collected access times count), until they take
    /// at most <paramref name="capBytes"/>; <c>t256</c> is never evicted. When that frees <see cref="VacuumAfterBytes"/> or
    /// more, the space goes back to the disk; less is kept for the next thumbnails. Returns the number of rows deleted.
    /// </summary>
    public async Task<int> EvictToCapAsync(long capBytes)
    {
        var (count, vacuumed) = await Db.Writer.RunAsync((c, tx) => Evict(c, tx, capBytes)).ConfigureAwait(false);
        if (vacuumed) Checkpoint();
        return count;
    }

    // Writer thread.
    private (int Count, bool Vacuumed) Evict(SqliteConnection c, SqliteTransaction tx, long capBytes)
    {
        ApplyTouches(c, tx);
        SetTotals(ReadTotals(c, tx));
        var excess = CachedBytes - capBytes;
        if (excess <= 0) return (0, false);
        var victims = new List<(long FileId, string Kind)>();
        long freed = 0;
        using (var cmd = c.Cmd(EvictionOrderSql, tx))
        using (var r = cmd.ExecuteReader())
        {
            while (freed < excess && r.Read())
            {
                victims.Add((r.GetInt64(0), r.GetString(1)));
                freed += r.GetInt64(2);
            }
        }

        using (var cmd = c.Cmd("DELETE FROM thumbs WHERE file_id=$f AND kind=$k", tx))
        {
            var f = cmd.Parameters.Add("$f", SqliteType.Integer);
            var k = cmd.Parameters.Add("$k", SqliteType.Text);
            foreach (var (fileId, kind) in victims)
            {
                f.Value = fileId;
                k.Value = kind;
                cmd.ExecuteNonQuery();
            }
        }

        var vacuum = freed >= VacuumAfterBytes;
        if (vacuum) IncrementalVacuum(c, tx);
        SetTotals(ReadTotals(c, tx));
        return (victims.Count, vacuum);
    }

    /// <summary>Deletes every thumbnail (Rebuild thumbnails) and gives the space back to the disk.</summary>
    public async Task ClearAsync()
    {
        await Db.Writer.RunAsync((c, tx) =>
        {
            _touches.Clear();
            using (var cmd = c.Cmd("DELETE FROM thumbs", tx)) cmd.ExecuteNonQuery();
            IncrementalVacuum(c, tx);
            SetTotals(ReadTotals(c, tx));
            return 0;
        }).ConfigureAwait(false);
        Checkpoint();
    }

    // Writer thread: frees the pages the deletes left (the file shrinks when the WAL is next checkpointed).
    private static void IncrementalVacuum(SqliteConnection c, SqliteTransaction tx)
    {
        using var cmd = c.Cmd("PRAGMA incremental_vacuum", tx);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Copies the WAL into the file, which cuts the file to its new size, and empties the WAL (the vacuum's page moves went
    /// there). Only after a clear or a large eviction: it waits for readers on an older snapshot (up to the busy timeout,
    /// holding off other writes meanwhile), and when they outlast it the rest is left to SQLite's own checkpoints.
    /// Best effort.
    /// </summary>
    private void Checkpoint()
    {
        try
        {
            using var c = Db.OpenReader();
            using var cmd = c.Cmd("PRAGMA wal_checkpoint(TRUNCATE)");
            cmd.ExecuteNonQuery();
        }
        catch (Exception e) when (e is SqliteException or ObjectDisposedException)
        {
            Trace.TraceWarning($"Thumbnails: could not checkpoint '{Db.Path}' after freeing space: {e.Message}");
        }
    }

    /// <summary>Writes the collected access times, then closes <c>thumbs.db</c>. A second call does nothing.</summary>
    public async ValueTask DisposeAsync()
    {
        Task flushing;
        lock (_touchLock)
        {
            if (_disposed) return;
            _disposed = true;
            flushing = _flushing;
        }

        try
        {
            await _timer.DisposeAsync().ConfigureAwait(false);
            await flushing.ConfigureAwait(false);
            await FlushTouchesAsync().ConfigureAwait(false);
        }
        finally
        {
            await Db.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void OnTimer()
    {
        lock (_touchLock)
        {
            _flushScheduled = false;
            if (_disposed) return;
            var previous = _flushing;
            _flushing = Task.WhenAll(previous, FlushTouchesAsync());
        }
    }

    /// <summary>Best effort: access times only order the eviction.</summary>
    private async Task FlushTouchesAsync()
    {
        if (_touches.IsEmpty) return;
        try
        {
            await Db.Writer.RunAsync((c, tx) =>
            {
                ApplyTouches(c, tx);
                return 0;
            }).ConfigureAwait(false);
        }
        catch (Exception e) when (e is SqliteException or ObjectDisposedException or IOException)
        {
            Trace.TraceWarning($"Thumbnails: could not write access times to '{Db.Path}': {e.Message}");
        }
    }

    // Writer thread.
    private void ApplyTouches(SqliteConnection c, SqliteTransaction tx)
    {
        if (_touches.IsEmpty) return;
        using var cmd = c.Cmd("UPDATE thumbs SET last_access = max(last_access, $t) WHERE file_id=$f AND kind=$k", tx);
        var t = cmd.Parameters.Add("$t", SqliteType.Integer);
        var f = cmd.Parameters.Add("$f", SqliteType.Integer);
        var k = cmd.Parameters.Add("$k", SqliteType.Text);
        foreach (var key in _touches.Keys)
        {
            if (!_touches.TryRemove(key, out var at)) continue;
            t.Value = at;
            f.Value = key.FileId;
            k.Value = ToDb(key.Kind);
            cmd.ExecuteNonQuery();
        }

        Interlocked.Increment(ref _touchFlushes);
    }

    private static (long Small, long Cached) ReadTotals(SqliteConnection c, SqliteTransaction? tx)
    {
        long small = 0, cached = 0;
        using (var cmd = c.Cmd("SELECT kind, bytes FROM thumb_totals", tx))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (r.GetString(0) == "t256") small = r.GetInt64(1);
                else cached += r.GetInt64(1);
            }
        }

        return (small, cached);
    }

    private void SetTotals((long Small, long Cached) totals)
    {
        Interlocked.Exchange(ref _smallBytes, totals.Small);
        Interlocked.Exchange(ref _cachedBytes, totals.Cached);
    }
}
