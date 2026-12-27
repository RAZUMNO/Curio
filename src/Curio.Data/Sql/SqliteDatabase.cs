using System.Data;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Sql;

/// <summary>
/// One SQLite file: a single writer (via <see cref="Writer"/>) and pooled readers (spec §4). Disposing it lets go of the
/// file: it refuses new readers and writes, finishes the queued writes, waits for the readers it handed out to be closed
/// and closes the pooled ones.
/// </summary>
public sealed class SqliteDatabase : IAsyncDisposable
{
    private readonly string _readerConnectionString;
    private readonly string _writerConnectionString;
    private readonly TimeSpan _readerCloseTimeout;
    private readonly object _readersLock = new();
    private readonly TaskCompletionSource _readersClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _openReaders;
    private bool _disposed;

    public SqliteDatabase(string path)
        : this(path, TimeSpan.FromSeconds(10))
    {
    }

    /// <param name="busyWaitSeconds">How long a busy database is waited for; null for the usual (tests shorten it).</param>
    internal SqliteDatabase(string path, int? busyWaitSeconds)
        : this(path, TimeSpan.FromSeconds(10), busyWaitSeconds)
    {
    }

    /// <param name="readerCloseTimeout">How long <see cref="DisposeAsync"/> waits for readers still open (tests shorten it).</param>
    internal SqliteDatabase(string path, TimeSpan readerCloseTimeout, int? busyWaitSeconds = null)
    {
        Path = path;
        _readerCloseTimeout = readerCloseTimeout;
        var cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true };
        if (busyWaitSeconds is { } wait) cs.DefaultTimeout = wait;
        _readerConnectionString = cs.ToString();
        // The writer owns a dedicated, never-pooled connection so reader state cannot leak into it
        // and closing it releases the file handle.
        cs.Pooling = false;
        _writerConnectionString = cs.ToString();
        Writer = new WriteQueue(() => Open(_writerConnectionString));
    }

    public string Path { get; }
    public WriteQueue Writer { get; }

    /// <summary>The schema version recorded in the file (<c>PRAGMA user_version</c>).</summary>
    public int UserVersion
    {
        get
        {
            using var c = OpenReader();
            using var cmd = c.Cmd("PRAGMA user_version");
            return Convert.ToInt32((long)cmd.ExecuteScalar()!);
        }
    }

    /// <summary>
    /// A pooled connection for reads (it is not enforced read-only: migrations run on one); the caller disposes it.
    /// <see cref="DisposeAsync"/> waits until it is closed (the first close counts: do not open it again).
    /// </summary>
    /// <exception cref="ObjectDisposedException">The database was disposed: a reader opened now would hold the file.</exception>
    public SqliteConnection OpenReader()
    {
        lock (_readersLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _openReaders++;
        }

        SqliteConnection c;
        try
        {
            c = Open(_readerConnectionString);
        }
        catch
        {
            ReaderClosed();
            throw;
        }

        c.StateChange += OnReaderStateChange;
        return c;
    }

    private void OnReaderStateChange(object? sender, StateChangeEventArgs e)
    {
        if (e.CurrentState != ConnectionState.Closed) return;
        ((SqliteConnection)sender!).StateChange -= OnReaderStateChange;
        ReaderClosed();
    }

    private void ReaderClosed()
    {
        lock (_readersLock)
        {
            if (--_openReaders == 0 && _disposed) _readersClosed.TrySetResult();
        }
    }

    private static SqliteConnection Open(string connectionString)
    {
        var c = new SqliteConnection(connectionString);
        try
        {
            c.Open();
            string mode;
            using (var cmd = c.Cmd("PRAGMA journal_mode=WAL")) mode = (string)cmd.ExecuteScalar()!;
            using (var cmd = c.Cmd("PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000; PRAGMA temp_store=MEMORY;")) cmd.ExecuteNonQuery();
            long fk;
            using (var cmd = c.Cmd("PRAGMA foreign_keys")) fk = Convert.ToInt64(cmd.ExecuteScalar());
            if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase) || fk != 1)
                throw new InvalidOperationException($"SQLite refused required pragmas (journal_mode={mode}, foreign_keys={fk}).");
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Refuses new readers and writes, finishes the queued writes, waits for the readers handed out to be closed, then
    /// closes the pooled readers. The owner stops its work first (jobs, imports, checks, the near-match index's load).
    /// </summary>
    /// <exception cref="InvalidOperationException">A reader was still open after the wait (10 s); it holds the file until it is closed.</exception>
    public async ValueTask DisposeAsync()
    {
        lock (_readersLock)
        {
            _disposed = true;
            if (_openReaders == 0) _readersClosed.TrySetResult();
        }

        await Writer.DisposeAsync().ConfigureAwait(false);
        var stillOpen = 0;
        try
        {
            await _readersClosed.Task.WaitAsync(_readerCloseTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            lock (_readersLock) stillOpen = _openReaders;
        }

        using (var probe = new SqliteConnection(_readerConnectionString))
            SqliteConnection.ClearPool(probe);   // a reader still open is closed, not pooled, when it is given back
        if (stillOpen > 0)
            throw new InvalidOperationException($"{stillOpen} reader(s) of {Path} still open {_readerCloseTimeout.TotalSeconds:0.###} s after dispose began; each holds the file until it is closed.");
    }
}
