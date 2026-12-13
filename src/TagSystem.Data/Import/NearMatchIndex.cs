using TagSystem.Core.Hashing;
using TagSystem.Core.Time;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Import;

/// <summary>
/// Owns the near-match index only while imports need it (plan stress-test: no idle RAM). Each import holds a
/// <see cref="Lease"/>, which starts loading the index in the background. <see cref="IfLoaded"/> mirrors a change the DB
/// already has: applied at once when loaded, queued and replayed in order over the fresh snapshot while loading
/// (every <see cref="HammingIndex"/> mutation is idempotent, so a change the snapshot already holds is harmless), and
/// skipped when nothing is loaded, since the next load reads it from the DB. A failed load drops its queued changes for
/// the same reason, and the next <see cref="GetAsync"/> or lease retries. A dropped index is not disposed: a caller may
/// still be reading it; the garbage collector reclaims it.
/// <para>
/// Whoever creates it owns it (the import pipeline, the trash service and Import review share it) and disposes it after
/// those have stopped and before the library session: no import awaits a load that its lease started, so only the
/// dispose makes sure that load's reader is closed before the database is.
/// </para>
/// </summary>
public sealed class NearMatchIndex : IAsyncDisposable
{
    private readonly Func<HammingIndex> _load;
    private readonly IClock _clock;
    private readonly long _idleDropMs;
    private readonly object _lock = new();
    private readonly List<Action<HammingIndex>> _pending = [];
    private Task<HammingIndex>? _loading;   // non-null exactly while a load runs
    private HammingIndex? _loaded;
    private int _leases;
    private long _lastUseMs;
    private bool _disposed;

    public NearMatchIndex(SqliteDatabase db, IClock clock, long idleDropMs = 300_000)
        : this(() => LoadFrom(db), clock, idleDropMs)
    {
        ArgumentNullException.ThrowIfNull(db);
    }

    /// <summary>For tests: a replaceable loader (it runs on the thread pool).</summary>
    internal NearMatchIndex(Func<HammingIndex> load, IClock clock, long idleDropMs)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfNegative(idleDropMs);
        _load = load;
        _clock = clock;
        _idleDropMs = idleDropMs;
    }

    public bool IsLoaded
    {
        get { lock (_lock) return _loaded is not null; }
    }

    /// <summary>Held for one import: keeps the index from being dropped and starts loading it. Dispose to release.</summary>
    /// <exception cref="ObjectDisposedException">The index was disposed.</exception>
    public IDisposable Lease()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _leases++;
            _lastUseMs = _clock.NowMs;
            StartLoadLocked();
        }

        return new LeaseHandle(this);
    }

    /// <summary>The loaded index, loading it first if needed. Without a lease it may be dropped once idle.</summary>
    /// <remarks>Faults with <see cref="ObjectDisposedException"/> once the index was disposed.</remarks>
    public Task<HammingIndex> GetAsync()
    {
        lock (_lock)
        {
            if (_disposed) return Task.FromException<HammingIndex>(new ObjectDisposedException(nameof(NearMatchIndex)));
            _lastUseMs = _clock.NowMs;
            return StartLoadLocked();
        }
    }

    /// <summary>Applies a change the DB already holds (see the class remarks). Runs <paramref name="mutate"/> under this object's lock.</summary>
    public void IfLoaded(Action<HammingIndex> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        lock (_lock)
        {
            if (_loaded is not null) mutate(_loaded);
            else if (_loading is not null) _pending.Add(mutate);
        }
    }

    /// <summary>Drops the index when no lease is held and it was unused for the idle time; M1b calls this from a timer.</summary>
    public bool DropIfIdle()
    {
        lock (_lock)
        {
            if (_loaded is null || _leases > 0 || _clock.NowMs - _lastUseMs < _idleDropMs) return false;
            _loaded = null;
            return true;
        }
    }

    // Caller holds _lock.
    private Task<HammingIndex> StartLoadLocked()
    {
        if (_loaded is not null) return Task.FromResult(_loaded);
        if (_loading is null)
        {
            _loading = Task.Run(RunLoad);
            // A lease does not await the load; observe a failure so it is not reported as unobserved.
            _ = _loading.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        return _loading;
    }

    // A failure (loader or replay) forgets the load and its queued changes; the DB stays the truth for the retry.
    private HammingIndex RunLoad()
    {
        try
        {
            var index = _load();
            lock (_lock)
            {
                foreach (var mutate in _pending) mutate(index);
                _pending.Clear();
                _loaded = index;
                _loading = null;
                return index;
            }
        }
        catch
        {
            ForgetLoad();
            throw;
        }
    }

    private void ForgetLoad()
    {
        lock (_lock)
        {
            _pending.Clear();
            _loading = null;
        }
    }

    private static HammingIndex LoadFrom(SqliteDatabase db)
    {
        using var c = db.OpenReader();
        long n;
        using (var count = c.Cmd("SELECT (SELECT count(*) FROM known_hashes WHERE algo='sha256' AND phash IS NOT NULL) + (SELECT count(*) FROM import_review WHERE phash IS NOT NULL)"))
        {
            n = (long)count.ExecuteScalar()!;   // a capacity hint only
        }

        var index = new HammingIndex((int)Math.Min(n + 1024, Array.MaxLength));
        index.Load(KnownHashesRepository.LoadPHashes(c));
        return index;
    }

    private void Release()
    {
        lock (_lock)
        {
            _leases--;
            _lastUseMs = _clock.NowMs;
        }
    }

    /// <summary>Refuses new leases and loads, then waits for a load in flight (its failure was observed already).</summary>
    public async ValueTask DisposeAsync()
    {
        Task? loading;
        lock (_lock)
        {
            _disposed = true;
            loading = _loading;
        }

        if (loading is not null) await loading.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private sealed class LeaseHandle(NearMatchIndex owner) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) owner.Release();
        }
    }
}
