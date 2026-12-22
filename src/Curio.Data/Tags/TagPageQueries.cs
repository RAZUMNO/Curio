using System.Globalization;
using System.Text;
using Curio.Core.Tags;
using Curio.Data.Search;
using Curio.Data.Sql;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tags;

public enum TagSort { Name, Files, Created, LastUsed }

/// <param name="SynonymOf">The tag this one is a synonym of, as <c>group:shown name</c>; null when it is none.</param>
/// <param name="Synonyms">The tags that are synonyms of this one.</param>
/// <param name="Parents">The tags this one brings with it.</param>
public sealed record TagRow(TagInfo Info, string? SynonymOf, int Synonyms, int Parents);

/// <summary>
/// The reads of the Tags page: the ids of the whole list at once, and the rows only for those on screen. Both run off the
/// calling thread; safe to call from any thread.
/// </summary>
public static class TagPageQueries
{
    /// <summary>
    /// The tags whose name contains <paramref name="filter"/>, in order. A group prefix (<c>artist:</c>) limits them to
    /// that group, as in the tag box; so does <paramref name="group"/>. Ties go by name, then id; tags never used come last.
    /// </summary>
    public static Task<long[]> IdsAsync(SqliteDatabase db, string filter, long? group, TagSort sort, bool descending, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(filter);
        return Task.Run<long[]>(() =>
        {
            using var c = db.OpenReader();
            using var tx = c.BeginTransaction(deferred: true);
            var (prefix, rest) = TagName.Split(filter, GroupNames(c, tx));
            var text = TagName.Canonical(rest);
            if (text is null && rest.AsSpan().Trim().Length > 0) return [];   // longer than any name, or nothing of it can be in one

            var where = new List<string>();
            if (group is not null) where.Add("t.group_id = $group");
            if (prefix is not null) where.Add("t.group_id = (SELECT id FROM tag_groups WHERE name = $prefix)");
            // The trigram index needs three characters.
            if (text is not null)
                where.Add(text.EnumerateRunes().Count() >= 3
                    ? "t.id IN (SELECT rowid FROM tags_fts WHERE tags_fts MATCH $match)"
                    : "t.name LIKE $like ESCAPE '\\'");

            var way = descending ? " DESC" : "";
            var order = sort switch
            {
                TagSort.Files => $"t.file_count{way}, t.name, t.id",
                TagSort.Created => $"t.created_at{way}, t.name, t.id",
                TagSort.LastUsed => $"t.last_used IS NULL, t.last_used{way}, t.name, t.id",
                _ => $"t.name{way}, t.id{way}",
            };
            // One row holding every id: stepping through 100,000 rows costs several times the query itself. SQLite keeps the
            // subquery's order for the aggregate; the tests compare every order with a sort of their own.
            var filtered = where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where);
            using var cmd = c.Cmd($"SELECT group_concat(id) FROM (SELECT t.id FROM tags t{filtered} ORDER BY {order})", tx)
                .P("$group", group).P("$prefix", prefix)
                .P("$match", text is null ? null : SqlCompiler.QuoteFts(text))
                .P("$like", text is null ? null : "%" + SqlCompiler.EscapeLike(text) + "%");
            var joined = cmd.ExecuteScalar() as string;
            ct.ThrowIfCancellationRequested();
            if (joined is null) return [];
            var ids = new long[joined.AsSpan().Count(',') + 1];
            var at = 0;
            foreach (var part in joined.AsSpan().Split(','))
                ids[at++] = long.Parse(joined.AsSpan()[part], CultureInfo.InvariantCulture);
            return ids;
        }, ct);
    }

    /// <summary>The rows of those tags, in the order asked; a tag that is gone has none.</summary>
    public static Task<IReadOnlyList<TagRow>> RowsAsync(SqliteDatabase db, IReadOnlyList<long> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ids);
        var json = TagRows.Json(ids);
        return Task.Run<IReadOnlyList<TagRow>>(() =>
        {
            using var c = db.OpenReader();
            using var cmd = c.Cmd("""
                SELECT t.id, g.name, t.name, t.display, t.file_count, t.match_count,
                       (SELECT iif(tg.name = '', '', tg.name || ':') || target.display
                          FROM tag_aliases a JOIN tags target ON target.id = a.target_id JOIN tag_groups tg ON tg.id = target.group_id
                         WHERE a.tag_id = t.id),
                       (SELECT count(*) FROM tag_aliases WHERE target_id = t.id),
                       (SELECT count(*) FROM tag_parents WHERE child_id = t.id)
                  FROM json_each($ids) j CROSS JOIN tags t ON t.id = j.value JOIN tag_groups g ON g.id = t.group_id
                 ORDER BY j.key
                """).P("$ids", json);
            using var r = cmd.ExecuteReader();
            var rows = new List<TagRow>();
            while (r.Read())
            {
                ct.ThrowIfCancellationRequested();
                var info = new TagInfo(r.GetInt64(0), new TagRef(r.GetString(1), r.GetString(2)), r.GetString(3), r.GetInt64(4), r.GetInt64OrNull(5));
                rows.Add(new TagRow(info, r.IsDBNull(6) ? null : r.GetString(6), r.GetInt32(7), r.GetInt32(8)));
            }

            return rows;
        }, ct);
    }

    private static HashSet<string> GroupNames(SqliteConnection c, SqliteTransaction tx)
    {
        using var cmd = c.Cmd("SELECT name FROM tag_groups WHERE name <> ''", tx);
        using var r = cmd.ExecuteReader();
        var names = new HashSet<string>();
        while (r.Read()) names.Add(r.GetString(0));
        return names;
    }
}
