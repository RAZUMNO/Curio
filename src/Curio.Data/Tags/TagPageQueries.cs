using System.Globalization;
using System.Text;
using Curio.Core.Tags;
using Curio.Data.Folders;
using Curio.Data.Search;
using Curio.Data.Sql;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tags;

public enum TagSort { Name, Files, Created, LastUsed }

/// <param name="SynonymOf">The tag this one is a synonym of, as <c>group:shown name</c>; null when it is none.</param>
/// <param name="Synonyms">The tags that are synonyms of this one.</param>
/// <param name="Parents">The tags this one brings with it.</param>
public sealed record TagRow(TagInfo Info, string? SynonymOf, int Synonyms, int Parents);

/// <summary>What a delete or merge of some tags touches, for the question that is asked first.</summary>
/// <param name="Tags">How many of the asked tags exist.</param>
/// <param name="Files">Files that have one of them, those in the Trash included.</param>
/// <param name="Trashed">Of <paramref name="Files"/>, those in the Trash.</param>
/// <param name="Rules">Stored rules that name one of them.</param>
public sealed record TagUse(int Tags, long Files, long Trashed, long Rules);

public enum TagRuleKind
{
    /// <summary>The tag is a synonym of the other.</summary>
    SynonymOf,

    /// <summary>The other is a synonym of the tag.</summary>
    Synonym,

    /// <summary>The other is a parent of the tag.</summary>
    Parent,

    /// <summary>The tag is a parent of the other.</summary>
    Child,
}

/// <summary>One stored rule, seen from <paramref name="Tag"/>.</summary>
public sealed record TagRule(TagRuleKind Kind, long Tag, long Other, TagRef OtherRef, string OtherDisplay);

/// <summary>
/// The reads of the Tags page: the ids of the whole list at once, and the rows only for those on screen. Both run off the
/// calling thread; safe to call from any thread.
/// </summary>
public static class TagPageQueries
{
    /// <summary>
    /// The tags whose name contains <paramref name="filter"/>, in order. A group prefix (<c>artist:</c>) limits them to
    /// that group, as in the tag box; so does <paramref name="group"/>. Names go in the order of
    /// <see cref="TagName.SortKey"/>. Ties go by name, then id; tags never used come last.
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
            const string ByName = "t.sort_key, t.name, t.id";
            var order = sort switch
            {
                TagSort.Files => $"COALESCE(t.match_count, t.file_count){way}, {ByName}",
                TagSort.Created => $"t.created_at{way}, {ByName}",
                TagSort.LastUsed => $"t.last_used IS NULL, t.last_used{way}, {ByName}",
                _ => $"t.sort_key{way}, t.name{way}, t.id{way}",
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

    public static Task<TagUse> UseAsync(SqliteDatabase db, IReadOnlyList<long> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ids);
        var json = TagRows.Json(ids.Distinct());
        return Task.Run(() =>
        {
            using var c = db.OpenReader();
            using var cmd = c.Cmd("""
                WITH asked(id) AS (SELECT value FROM json_each($ids)),
                     held(id) AS (SELECT DISTINCT file_id FROM file_tags WHERE tag_id IN asked)
                SELECT (SELECT count(*) FROM tags WHERE id IN asked),
                       (SELECT count(*) FROM held),
                       (SELECT count(*) FROM held CROSS JOIN files f ON f.id = held.id WHERE f.status = 'trashed'),
                       (SELECT count(*) FROM tag_aliases WHERE tag_id IN asked OR target_id IN asked)
                       + (SELECT count(*) FROM tag_parents WHERE child_id IN asked OR parent_id IN asked)
                """).P("$ids", json);
            using var r = cmd.ExecuteReader();
            r.Read();
            return new TagUse(r.GetInt32(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3));
        }, ct);
    }

    /// <summary>
    /// The stored rules that name the tag, also those of a loop that keeps all rules off: synonym target, synonyms,
    /// parents, children, each by name.
    /// </summary>
    public static Task<IReadOnlyList<TagRule>> RulesAsync(SqliteDatabase db, long tag, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return Task.Run<IReadOnlyList<TagRule>>(() =>
        {
            using var c = db.OpenReader();
            using var cmd = c.Cmd("""
                SELECT rule.kind, t.id, g.name, t.name, t.display
                  FROM (SELECT 0 AS kind, target_id AS other FROM tag_aliases WHERE tag_id = $tag
                        UNION ALL SELECT 1, tag_id FROM tag_aliases WHERE target_id = $tag
                        UNION ALL SELECT 2, parent_id FROM tag_parents WHERE child_id = $tag
                        UNION ALL SELECT 3, child_id FROM tag_parents WHERE parent_id = $tag) AS rule
                  JOIN tags t ON t.id = rule.other JOIN tag_groups g ON g.id = t.group_id
                 ORDER BY rule.kind, t.sort_key, t.name, t.id
                """).P("$tag", tag);
            using var r = cmd.ExecuteReader();
            var rules = new List<TagRule>();
            while (r.Read())
            {
                ct.ThrowIfCancellationRequested();
                rules.Add(new TagRule((TagRuleKind)r.GetInt32(0), tag, r.GetInt64(1), new TagRef(r.GetString(2), r.GetString(3)), r.GetString(4)));
            }

            return rules;
        }, ct);
    }

    /// <summary>The tags that no file has and no rule or smart folder names, by group, then name.</summary>
    public static Task<IReadOnlyList<TagInfo>> UnusedAsync(SqliteDatabase db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return Task.Run<IReadOnlyList<TagInfo>>(() =>
        {
            using var c = db.OpenReader();
            using var tx = c.BeginTransaction(deferred: true);
            using var cmd = c.Cmd($"""
                SELECT t.id, g.name, t.name, t.display, t.file_count, t.match_count
                  FROM tags t JOIN tag_groups g ON g.id = t.group_id
                 WHERE {TagRows.Unused}
                 ORDER BY g.position, g.id, t.sort_key, t.name, t.id
                """, tx).P("$kept", SmartRewrite.Named(c, tx));
            using var r = cmd.ExecuteReader();
            var tags = new List<TagInfo>();
            while (r.Read())
            {
                ct.ThrowIfCancellationRequested();
                tags.Add(new TagInfo(r.GetInt64(0), new TagRef(r.GetString(1), r.GetString(2)), r.GetString(3), r.GetInt64(4), r.GetInt64OrNull(5)));
            }

            return tags;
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
