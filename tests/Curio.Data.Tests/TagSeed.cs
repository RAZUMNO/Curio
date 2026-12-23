using Microsoft.Data.Sqlite;
using Curio.Core.Tags;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

/// <summary>
/// Seeds tags and rules directly, without <c>TagService</c>. <see cref="Give"/> keeps <c>files.tag_count</c> and
/// <c>tags.file_count</c> right, as the service does.
/// </summary>
public static class TagSeed
{
    /// <summary>Inserts a tag into the group of that canonical name (<c>""</c> = general) and returns its id.</summary>
    public static long Tag(SqliteDatabase db, string name, string group = "") => Write(db, (c, tx) =>
    {
        using var cmd = c.Cmd("""
            INSERT INTO tags(group_id, name, sort_key, display, created_at)
            SELECT id, $name, $key, $name, 0 FROM tag_groups WHERE name = $group RETURNING id
            """, tx).P("$name", name).P("$key", TagName.SortKey(name)).P("$group", group);
        return (long)(cmd.ExecuteScalar() ?? throw new ArgumentException($"No tag group '{group}'.", nameof(group)));
    });

    /// <summary>Gives the tag to the files (origin manual); a file that has it already is left as it is.</summary>
    public static void Give(SqliteDatabase db, long tag, params long[] files) => Write(db, (c, tx) =>
    {
        foreach (var file in files)
        {
            using (var cmd = c.Cmd("INSERT OR IGNORE INTO file_tags(tag_id, file_id, origin_id, added_at) VALUES ($t, $f, 1, 0)", tx)
                       .P("$t", tag).P("$f", file))
                cmd.ExecuteNonQuery();
            using (var cmd = c.Cmd("UPDATE files SET tag_count = (SELECT count(DISTINCT tag_id) FROM file_tags WHERE file_id = $f) WHERE id = $f", tx)
                       .P("$f", file))
                cmd.ExecuteNonQuery();
        }

        using (var cmd = c.Cmd("""
            UPDATE tags SET file_count = (SELECT count(DISTINCT ft.file_id) FROM file_tags ft JOIN files f ON f.id = ft.file_id
                                           WHERE ft.tag_id = $t AND f.status <> 'trashed')
             WHERE id = $t
            """, tx).P("$t", tag))
            cmd.ExecuteNonQuery();
        return 0;
    });

    /// <summary>Makes <paramref name="tag"/> a synonym of <paramref name="target"/>.</summary>
    public static void Synonym(SqliteDatabase db, long tag, long target) =>
        Rule(db, "INSERT INTO tag_aliases(tag_id, target_id, created_at) VALUES ($a, $b, 0)", tag, target);

    public static void Parent(SqliteDatabase db, long child, long parent) =>
        Rule(db, "INSERT INTO tag_parents(child_id, parent_id, created_at) VALUES ($a, $b, 0)", child, parent);

    /// <summary>Recounts every <c>tag_count</c> and <c>file_count</c> and compares them with the stored ones.</summary>
    public static void AssertCounts(SqliteDatabase db)
    {
        using var c = db.OpenReader();
        Assert.Empty(Differences(c, """
            SELECT 'file ' || id || ': ' || tag_count || ' stored, ' || n || ' counted'
              FROM (SELECT f.id, f.tag_count, (SELECT count(DISTINCT tag_id) FROM file_tags WHERE file_id = f.id) AS n FROM files f)
             WHERE tag_count <> n
            """));
        Assert.Empty(Differences(c, """
            SELECT 'tag ' || id || ': ' || file_count || ' stored, ' || n || ' counted'
              FROM (SELECT t.id, t.file_count,
                           (SELECT count(DISTINCT ft.file_id) FROM file_tags ft JOIN files f ON f.id = ft.file_id
                             WHERE ft.tag_id = t.id AND f.status <> 'trashed') AS n
                      FROM tags t)
             WHERE file_count <> n
            """));
    }

    private static List<string> Differences(SqliteConnection c, string sql)
    {
        using var cmd = c.Cmd(sql);
        using var r = cmd.ExecuteReader();
        var lines = new List<string>();
        while (r.Read()) lines.Add(r.GetString(0));
        return lines;
    }

    private static void Rule(SqliteDatabase db, string sql, long a, long b) => Write(db, (c, tx) =>
    {
        using var cmd = c.Cmd(sql, tx).P("$a", a).P("$b", b);
        return cmd.ExecuteNonQuery();
    });

    private static T Write<T>(SqliteDatabase db, Func<SqliteConnection, SqliteTransaction, T> work) =>
        db.Writer.RunAsync(work).GetAwaiter().GetResult();
}
