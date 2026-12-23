using Curio.Core.Tags;
using Curio.Data.Sql;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Migrations;

/// <summary>Migration 0007: the <c>sort_key</c> of the tags there are, as <see cref="TagName.SortKey"/> makes it.</summary>
internal static class TagSortKeys
{
    public static void Fill(SqliteConnection c, SqliteTransaction tx)
    {
        var tags = new List<(long Id, string Name)>();
        using (var read = c.Cmd("SELECT id, name FROM tags", tx))
        using (var r = read.ExecuteReader())
        {
            while (r.Read()) tags.Add((r.GetInt64(0), r.GetString(1)));
        }

        using var write = c.Cmd("UPDATE tags SET sort_key = $key WHERE id = $id", tx).P("$key", "").P("$id", 0L);
        foreach (var (id, name) in tags)
        {
            write.Parameters["$key"].Value = TagName.SortKey(name);
            write.Parameters["$id"].Value = id;
            write.ExecuteNonQuery();
        }
    }
}
