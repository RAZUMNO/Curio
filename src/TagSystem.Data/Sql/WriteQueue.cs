using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace TagSystem.Data.Sql;

/// <summary>The single DB writer (frame §3): work items run one at a time, each in its own transaction.</summary>
public sealed class WriteQueue : IAsyncDisposable
{
    [ThreadStatic] private static bool _insideWork;

    private readonly Channel<Func<SqliteConnection?, Exception?, Task>> _channel = Channel.CreateUnbounded<Func<SqliteConnection?, Exception?, Task>>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _loop;

    internal WriteQueue(Func<SqliteConnection> open)
    {
        _loop = Task.Run(async () =>
        {
            SqliteConnection? conn = null;
            try
            {
                await foreach (var item in _channel.Reader.ReadAllAsync())
                {
                    Exception? openError = null;
                    if (conn is null)
                    {
                        // An open failure fails only the item that triggered it; the next item retries.
                        try { conn = open(); }
                        catch (Exception e) { openError = e; }
                    }

                    await item(conn, openError);
                }
            }
            finally
            {
                conn?.Dispose();
            }
        });
    }

    public Task<T> RunAsync<T>(Func<SqliteConnection, SqliteTransaction, T> work, CancellationToken ct = default)
    {
        ThrowIfReentrant();
        if (ct.IsCancellationRequested) return Task.FromCanceled<T>(ct);

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = 0;   // 0 queued, 1 started, 2 cancelled
        var registration = ct.CanBeCanceled
            ? ct.Register(() =>
            {
                if (Interlocked.CompareExchange(ref state, 2, 0) == 0) tcs.TrySetCanceled(ct);
            })
            : default;

        var queued = _channel.Writer.TryWrite((conn, openError) =>
        {
            try
            {
                if (Interlocked.CompareExchange(ref state, 1, 0) != 0) return Task.CompletedTask;   // cancelled while queued
                if (openError is not null) { tcs.TrySetException(openError); return Task.CompletedTask; }

                _insideWork = true;
                try
                {
                    using var tx = conn!.BeginTransaction();   // disposing an uncommitted transaction rolls it back
                    var result = work(conn, tx);
                    tx.Commit();
                    tcs.TrySetResult(result);
                }
                finally
                {
                    _insideWork = false;
                }
            }
            catch (Exception e)
            {
                tcs.TrySetException(e);
            }
            finally
            {
                registration.Dispose();
            }

            return Task.CompletedTask;
        });
        if (!queued)
        {
            registration.Dispose();
            tcs.TrySetException(new ObjectDisposedException(nameof(WriteQueue)));
        }

        return tcs.Task;
    }

    public async ValueTask DisposeAsync()
    {
        ThrowIfReentrant();
        _channel.Writer.TryComplete();
        await _loop;
    }

    private static void ThrowIfReentrant()
    {
        if (_insideWork)
            throw new InvalidOperationException("The write queue cannot be used from inside one of its own work items.");
    }
}
