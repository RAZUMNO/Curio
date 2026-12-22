using Curio.Core.Search;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Curio.Data.Search;

/// <summary><c>in_set(slot, id)</c> on one connection for one statement. Dispose the statement first, then this, then the connection.</summary>
internal sealed class InSet : IDisposable
{
    /// <summary>The error of a call after the sets are gone.</summary>
    internal const string NoSets = "in_set: no sets on this connection";

    private static readonly delegate_function_scalar Refuse = static (ctx, _, _) => raw.sqlite3_result_error(ctx, NoSets);
    private readonly sqlite3 _db;
    private readonly delegate_function_scalar _call;   // SQLitePCLRaw roots it too; kept so that its lifetime does not depend on that

    public InSet(SqliteConnection connection, IReadOnlyList<FileSet> sets, long maxCalls = long.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _db = connection.Handle ?? throw new InvalidOperationException("The connection is closed.");
        FileSet[] slots = [.. sets];
        if (Array.IndexOf(slots, null) >= 0) throw new ArgumentException("A set is missing.", nameof(sets));   // the callback must not throw
        var left = maxCalls;
        _call = (ctx, _, args) =>
        {
            if (left-- <= 0)
            {
                GaveUp = true;
                raw.sqlite3_result_error(ctx, "in_set: gave up");
                return;
            }

            var slot = raw.sqlite3_value_int64(args[0]);
            if ((ulong)slot >= (ulong)slots.Length) raw.sqlite3_result_error(ctx, "in_set: no such set");   // an exception must not cross into SQLite
            else raw.sqlite3_result_int(ctx, slots[slot].Contains(raw.sqlite3_value_int64(args[1])) ? 1 : 0);
        };
        Check(raw.sqlite3_create_function(_db, "in_set", 2, raw.SQLITE_UTF8 | raw.SQLITE_DETERMINISTIC, null, _call));
    }

    /// <summary>The statement was stopped after <c>maxCalls</c> rows; its error says nothing else.</summary>
    public bool GaveUp { get; private set; }

    /// <summary>A pooled connection keeps the function after it is closed: the next user must not meet the old sets.</summary>
    public void Dispose()
    {
        Check(raw.sqlite3_create_function(_db, "in_set", 2, raw.SQLITE_UTF8, null, Refuse));
        GC.KeepAlive(_call);
    }

    private static void Check(int rc)
    {
        if (rc != raw.SQLITE_OK) throw new InvalidOperationException($"in_set could not be registered (SQLite error {rc}).");
    }
}
