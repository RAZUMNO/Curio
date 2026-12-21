using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using Curio.Data.Sql;

namespace Curio.Data.Import;

/// <summary>
/// Groups commits into one writer transaction (spec §5 step 7): a batch closes at <c>maxItems</c> items or
/// <c>maxDelayMs</c> after its first item. Each item runs inside its own <c>SAVEPOINT</c>, so a failing item rolls back
/// alone and only its task faults. Results are published only after the transaction commits. When the transaction itself
/// fails (for example SQLITE_FULL, or a constraint checked at COMMIT), nothing of the batch is kept and every item faults:
/// an item whose own work failed with its own exception, the others with the transaction's.
/// </summary>
public sealed class CommitBatcher : IAsyncDisposable
{
    private readonly WriteQueue _writer;
    private readonly int _maxItems;
    private readonly int _maxDelayMs;
    private readonly Channel<IItem> _channel = Channel.CreateUnbounded<IItem>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _loop;
    private int _transactions;
    private int _pending;

    public CommitBatcher(WriteQueue writer, int maxItems = 64, int maxDelayMs = 200)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxItems, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(maxDelayMs);
        _writer = writer;
        _maxItems = maxItems;
        _maxDelayMs = maxDelayMs;
        _loop = Task.Run(LoopAsync);
    }

    /// <summary>Commits asked for and not yet finished (queued, in the open batch, or in its transaction).</summary>
    public int Pending => Volatile.Read(ref _pending);

    /// <summary>Writer transactions started so far.</summary>
    internal int TransactionsForTests => Volatile.Read(ref _transactions);

    /// <summary>
    /// Queues <paramref name="work"/> for the next batch. It runs on the writer thread inside the batch transaction and
    /// must not use the write queue itself. Faults with <see cref="ObjectDisposedException"/> after <see cref="DisposeAsync"/>.
    /// </summary>
    public Task<T> CommitAsync<T>(Func<SqliteConnection, SqliteTransaction, T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var item = new Item<T>(work);
        Interlocked.Increment(ref _pending);
        if (!_channel.Writer.TryWrite(item))
        {
            item.Fail(new ObjectDisposedException(nameof(CommitBatcher)));
            Interlocked.Decrement(ref _pending);
        }

        return item.Task;
    }

    /// <summary>Commits what is queued, then stops.</summary>
    public async ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();
        await _loop.ConfigureAwait(false);
    }

    private async Task LoopAsync()
    {
        var reader = _channel.Reader;
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            var batch = new List<IItem>();
            using (var window = new CancellationTokenSource(_maxDelayMs))
            {
                while (batch.Count < _maxItems)
                {
                    if (reader.TryRead(out var item))
                    {
                        batch.Add(item);
                        continue;
                    }

                    try
                    {
                        if (!await reader.WaitToReadAsync(window.Token).ConfigureAwait(false)) break;   // disposed: commit what we have
                    }
                    catch (OperationCanceledException)
                    {
                        break;   // the batch window closed
                    }
                }
            }

            if (batch.Count > 0) await RunBatchAsync(batch).ConfigureAwait(false);
        }
    }

    // Never throws: a failure faults the batch's items and the loop goes on with the next batch.
    private async Task RunBatchAsync(List<IItem> batch)
    {
        try
        {
            await _writer.RunAsync((c, tx) =>
            {
                Interlocked.Increment(ref _transactions);
                foreach (var item in batch) item.Run(c, tx);
                return 0;
            }).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            foreach (var item in batch) item.Fail(e);
            Interlocked.Add(ref _pending, -batch.Count);
            return;
        }

        foreach (var item in batch) item.Publish();
        Interlocked.Add(ref _pending, -batch.Count);
    }

    private interface IItem
    {
        /// <summary>Runs the work in its savepoint. Throws only when the transaction cannot go on (the batch fails).</summary>
        void Run(SqliteConnection c, SqliteTransaction tx);

        /// <summary>After the commit: the result, or the item's own failure.</summary>
        void Publish();

        /// <summary>The transaction failed: the item's own failure if it had one, else <paramref name="e"/>.</summary>
        void Fail(Exception e);
    }

    private sealed class Item<T>(Func<SqliteConnection, SqliteTransaction, T> work) : IItem
    {
        private readonly TaskCompletionSource<T> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private T? _result;
        private Exception? _error;

        public Task<T> Task => _tcs.Task;

        public void Run(SqliteConnection c, SqliteTransaction tx)
        {
            Exec(c, tx, "SAVEPOINT item");
            try
            {
                _result = work(c, tx);
            }
            catch (Exception e)
            {
                _error = e;
                try
                {
                    Exec(c, tx, "ROLLBACK TO item; RELEASE item;");
                }
                catch (SqliteException)
                {
                    // SQLite rolled the whole transaction back (it may on SQLITE_FULL or IOERR): the batch cannot commit.
                    // The item's own error is the useful one (DiskFull.Is checks it), so it fails the batch.
                    ExceptionDispatchInfo.Throw(e);
                }

                return;
            }

            Exec(c, tx, "RELEASE item");
        }

        public void Publish()
        {
            if (_error is not null) _tcs.TrySetException(_error);
            else _tcs.TrySetResult(_result!);
        }

        public void Fail(Exception e) => _tcs.TrySetException(_error ?? e);

        private static void Exec(SqliteConnection c, SqliteTransaction tx, string sql)
        {
            using var cmd = c.Cmd(sql, tx);
            cmd.ExecuteNonQuery();
        }
    }
}
