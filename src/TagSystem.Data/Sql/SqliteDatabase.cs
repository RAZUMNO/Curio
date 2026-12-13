using Microsoft.Data.Sqlite;

namespace TagSystem.Data.Sql;

/// <summary>One SQLite file: a single writer (via <see cref="Writer"/>) and pooled readers (spec §4).</summary>
public sealed class SqliteDatabase : IAsyncDisposable
{
    private readonly string _readerConnectionString;
    private readonly string _writerConnectionString;

    public SqliteDatabase(string path)
    {
        Path = path;
        _readerConnectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
        // The writer owns a dedicated, never-pooled connection so reader state cannot leak into it
        // and closing it releases the file handle.
        _writerConnectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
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

    /// <summary>A pooled connection for reads (it is not enforced read-only: migrations run on one); the caller disposes it.</summary>
    public SqliteConnection OpenReader() => Open(_readerConnectionString);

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

    public async ValueTask DisposeAsync()
    {
        await Writer.DisposeAsync();
        using var probe = new SqliteConnection(_readerConnectionString);
        SqliteConnection.ClearPool(probe);
    }
}
