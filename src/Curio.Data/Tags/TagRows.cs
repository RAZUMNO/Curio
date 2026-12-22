using Curio.Data.Sql;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tags;

internal readonly record struct FileTagRow(long Tag, long File, long Origin, long AddedAt);

/// <summary>
/// The only two ways <c>file_tags</c> rows come and go, for an edit and for its undo alike: both keep <c>files.tag_count</c>
/// and <c>tags.file_count</c> right in the same transaction and return the rows that really changed.
/// </summary>
internal static class TagRows
{
    /// <summary>Adds the rows that are not there and whose file and tag exist. A second origin of a pair does not count again.</summary>
    public static List<FileTagRow> Add(SqliteConnection c, SqliteTransaction tx, IReadOnlyCollection<FileTagRow> rows)
    {
        var added = new List<FileTagRow>();
        foreach (var byTag in rows.GroupBy(r => r.Tag))
        {
            var fresh = Uncounted(c, tx, byTag.Key, byTag.Select(r => r.File));   // before the insert: files without the tag
            using (var cmd = c.Cmd("""
                INSERT INTO file_tags(tag_id, file_id, origin_id, added_at)
                SELECT $tag, f.id, $origin, $at FROM files f
                 WHERE f.id = $file AND EXISTS (SELECT 1 FROM tags WHERE id = $tag)
                ON CONFLICT DO NOTHING
                """, tx).P("$tag", byTag.Key).P("$file", 0L).P("$origin", 0L).P("$at", 0L))
            {
                foreach (var row in byTag)
                {
                    cmd.Parameters["$file"].Value = row.File;
                    cmd.Parameters["$origin"].Value = row.Origin;
                    cmd.Parameters["$at"].Value = row.AddedAt;
                    if (cmd.ExecuteNonQuery() == 1) added.Add(row);
                }
            }

            fresh.IntersectWith(added.Where(r => r.Tag == byTag.Key).Select(r => r.File));
            Count(c, tx, byTag.Key, fresh, +1);
        }

        return added;
    }

    /// <summary>Removes the rows that are there.</summary>
    public static List<FileTagRow> Remove(SqliteConnection c, SqliteTransaction tx, IReadOnlyCollection<FileTagRow> rows)
    {
        var removed = new List<FileTagRow>();
        foreach (var byTag in rows.GroupBy(r => r.Tag))
        {
            var touched = new HashSet<long>();
            using (var cmd = c.Cmd("DELETE FROM file_tags WHERE tag_id = $tag AND file_id = $file AND origin_id = $origin", tx)
                       .P("$tag", byTag.Key).P("$file", 0L).P("$origin", 0L))
            {
                foreach (var row in byTag)
                {
                    cmd.Parameters["$file"].Value = row.File;
                    cmd.Parameters["$origin"].Value = row.Origin;
                    if (cmd.ExecuteNonQuery() != 1) continue;
                    removed.Add(row);
                    touched.Add(row.File);
                }
            }

            Count(c, tx, byTag.Key, Uncounted(c, tx, byTag.Key, touched), -1);   // after the delete: files that lost their last origin
        }

        return removed;
    }

    public static long? LastUsed(this SqliteConnection c, SqliteTransaction tx, long tag)
    {
        using var cmd = c.Cmd("SELECT last_used FROM tags WHERE id = $id", tx).P("$id", tag);
        return cmd.ExecuteScalar() as long?;
    }

    private static HashSet<long> Uncounted(SqliteConnection c, SqliteTransaction tx, long tag, IEnumerable<long> files)
    {
        using var cmd = c.Cmd("""
            SELECT value FROM json_each($files)
             WHERE NOT EXISTS (SELECT 1 FROM file_tags WHERE tag_id = $tag AND file_id = value)
            """, tx).P("$files", Json(files)).P("$tag", tag);
        using var r = cmd.ExecuteReader();
        var found = new HashSet<long>();
        while (r.Read()) found.Add(r.GetInt64(0));
        return found;
    }

    private static void Count(SqliteConnection c, SqliteTransaction tx, long tag, HashSet<long> files, int by)
    {
        if (files.Count == 0) return;
        var json = Json(files);
        using (var cmd = c.Cmd("UPDATE files SET tag_count = tag_count + $by WHERE id IN (SELECT value FROM json_each($files))", tx)
                   .P("$by", by).P("$files", json)) cmd.ExecuteNonQuery();
        using (var cmd = c.Cmd("""
            UPDATE tags SET file_count = file_count + $by * (
              SELECT count(*) FROM files WHERE id IN (SELECT value FROM json_each($files)) AND +status <> 'trashed')
             WHERE id = $tag
            """, tx).P("$by", by).P("$files", json).P("$tag", tag)) cmd.ExecuteNonQuery();
    }

    internal static string Json(IEnumerable<long> ids) => "[" + string.Join(',', ids) + "]";
}
