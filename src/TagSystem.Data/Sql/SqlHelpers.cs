using Microsoft.Data.Sqlite;

namespace TagSystem.Data.Sql;

public static class SqlHelpers
{
    /// <summary>
    /// A command on <paramref name="c"/>; the caller disposes it (<c>using</c>), also for a one-off
    /// <c>ExecuteScalar</c> or <c>ExecuteNonQuery</c>. A command left to the garbage collector keeps its prepared
    /// statement until the finalizer thread gets to it, and a connection closed before that stays open
    /// (<c>sqlite3_close_v2</c>), holding the database files: on Windows the library folder then cannot be moved or deleted.
    /// </summary>
    public static SqliteCommand Cmd(this SqliteConnection c, string sql, SqliteTransaction? tx = null)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        return cmd;
    }

    public static SqliteCommand P(this SqliteCommand cmd, string name, object? value)
    {
        cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    public static long? GetInt64OrNull(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
    public static int? GetInt32OrNull(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt32(i);
    public static string? GetStringOrNull(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    public static byte[]? GetBlobOrNull(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : (byte[])r.GetValue(i);
}
