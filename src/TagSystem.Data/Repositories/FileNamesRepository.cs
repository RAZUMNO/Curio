using Microsoft.Data.Sqlite;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Repositories;

public static class FileNamesRepository
{
    public const int MaxLength = 1024;

    /// <summary>Adds an arrival name once per (file, name, source); names over 1,024 chars are cut without splitting a surrogate pair.</summary>
    public static void Add(SqliteConnection c, SqliteTransaction? tx, long fileId, string name, string source, long nowMs)
    {
        using var cmd = c.Cmd("INSERT OR IGNORE INTO file_names(file_id, name, source, first_seen) VALUES($f, $n, $s, $now)", tx)
            .P("$f", fileId).P("$n", Truncate(name)).P("$s", source).P("$now", nowMs);
        cmd.ExecuteNonQuery();
    }

    internal static string Truncate(string name)
    {
        if (name.Length <= MaxLength) return name;
        var cut = char.IsHighSurrogate(name[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
        return name[..cut];
    }
}
