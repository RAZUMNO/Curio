using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace TagSystem.Data.Sql;

/// <summary>The single DB writer (frame §3): work items run one at a time, each in its own transaction.</summary>
public sealed class WriteQueue : IAsyncDisposable
{
    private readonly Channel<Func<SqliteConnection, Task>> _channel = Channel.CreateUnbounded<Func<SqliteConnection, Task>>(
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
                    conn ??= open();
                    await item(conn);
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
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_channel.Writer.TryWrite(conn =>
            {
                if (ct.IsCancellationRequested) { tcs.TrySetCanceled(ct); return Task.CompletedTask; }
                try
                {
                    using var tx = conn.BeginTransaction();
                    try
                    {
                        var result = work(conn, tx);
                        tx.Commit();
                        tcs.TrySetResult(result);
                    }
                    catch
                    {
                        tx.Rollback();
                        throw;
                    }
                }
                catch (Exception e)
                {
                    tcs.TrySetException(e);
                }

                return Task.CompletedTask;
            }))
        {
            tcs.TrySetException(new ObjectDisposedException(nameof(WriteQueue)));
        }

        return tcs.Task;
    }

    public async ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();
        await _loop;
    }
}
