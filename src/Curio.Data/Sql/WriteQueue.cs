using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Curio.Data.Sql;

/// <summary>The single DB writer (frame §3): work items run one at a time, each in its own transaction.</summary>
public sealed class WriteQueue : IAsyncDisposable
{
    [ThreadStatic] private static bool _insideWork;

    private readonly Channel<Func<SqliteConnection?, Exception?, Task>> _channel = Channel.CreateUnbounded<Func<SqliteConnection?, Exception?, Task>>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _loop;
    private bool _counted;   // the work item that runs wrote a counted row; used on the writer's thread only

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
                        try
                        {
                            conn = open();
                            raw.sqlite3_update_hook(conn.Handle, OnRow, null);
                        }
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

    /// <summary>
    /// A transaction that changed rows of <c>files</c> or <c>file_names</c>, or made or deleted a tag, is committed. Every
    /// writer of the library goes through here, so this hears them all; rows of <c>WITHOUT ROWID</c> tables (the files of a
    /// folder, a file's tags) are not seen. Raised on the writer's thread, before the caller's task ends: keep it short.
    /// </summary>
    public event Action? CountedRowsWritten;

    private void OnRow(object user, int type, utf8z database, utf8z table, long row)
    {
        if (_counted) return;
        // By bytes: a string for every row of a large write would be garbage.
        _counted = Is(table, "files\0"u8) || Is(table, "file_names\0"u8)
            || (type != raw.SQLITE_UPDATE && Is(table, "tags\0"u8));   // match counts and last use are updates
    }

    /// <param name="expected">Ends in the zero byte; the loop stops at the first difference, so never past the name's end.</param>
    private static bool Is(utf8z name, ReadOnlySpan<byte> expected)
    {
        ref readonly var first = ref name.GetPinnableReference();
        for (var i = 0; i < expected.Length; i++)
        {
            if (Unsafe.Add(ref Unsafe.AsRef(in first), i) != expected[i]) return false;
        }

        return true;
    }

    // The commit stands: a listener's fault must not fail the write.
    private void TellCountedRows()
    {
        try
        {
            CountedRowsWritten?.Invoke();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceError($"A listener of the written rows failed: {e}");
        }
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
                _counted = false;
                try
                {
                    using var tx = conn!.BeginTransaction();   // disposing an uncommitted transaction rolls it back
                    var result = work(conn, tx);
                    tx.Commit();
                    if (_counted) TellCountedRows();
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
