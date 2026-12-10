using Microsoft.Data.Sqlite;

namespace TagSystem.Data.Sql;

/// <summary>One SQLite file: a single writer (via <see cref="Writer"/>) and pooled readers (spec §4).</summary>
public sealed class SqliteDatabase : IAsyncDisposable
{
    private readonly string _connectionString;

    public SqliteDatabase(string path)
    {
        Path = path;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
        Writer = new WriteQueue(() => Open(readOnly: false));
    }

    public string Path { get; }
    public WriteQueue Writer { get; }

    /// <summary>The schema version recorded in the file (<c>PRAGMA user_version</c>).</summary>
    public int UserVersion
    {
        get
        {
            using var c = OpenReader();
            return Convert.ToInt32((long)c.Cmd("PRAGMA user_version").ExecuteScalar()!);
        }
    }

    /// <summary>A read-only connection; the caller disposes it.</summary>
    public SqliteConnection OpenReader() => Open(readOnly: true);

    private SqliteConnection Open(bool readOnly)
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        c.Cmd("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000; PRAGMA temp_store=MEMORY;").ExecuteNonQuery();
        if (readOnly) c.Cmd("PRAGMA query_only=ON").ExecuteNonQuery();
        return c;
    }

    public ValueTask DisposeAsync() => Writer.DisposeAsync();
}
