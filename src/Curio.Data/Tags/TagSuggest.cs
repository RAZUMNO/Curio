using System.Text;
using Curio.Core.Tags;
using Curio.Data.Search;
using Curio.Data.Sql;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tags;

/// <param name="Target">The preferred tag when this one is a synonym; otherwise null.</param>
/// <param name="FileCount">The files that show the tag, where counted; else those given it.</param>
public sealed record TagSuggestion(long Tag, TagRef Ref, string Display, long FileCount, TagRef? Target);

/// <summary>
/// The tags to offer for typed text (spec §6.1). A tag without files is offered only when a rule names it or its name is
/// the typed one. Every method reads off the calling thread; safe to call from any thread.
/// </summary>
public sealed class TagSuggest(SqliteDatabase db, TagService tags)
{
    /// <summary>Up to this many characters a typing error can leave a name no trigram of the right one, so all names of about that length are compared.</summary>
    private const int ScannedLength = 10;

    /// <summary>Tests only: above this many names with the typed start (or tags in the typed group) the tags are walked by file count.</summary>
    internal int WalkAbove { get; init; } = 1_000;

    private const string Selected = "SELECT t.id, g.name, t.name, t.display, t.file_count, t.match_count";
    private const string Columns = Selected + " FROM tags t JOIN tag_groups g ON g.id = t.group_id";

    // The same rows read in the order of the list: CROSS JOIN and INDEXED BY hold SQLite to it.
    private const string ByCount = Selected + " FROM tags t INDEXED BY ix_tags_count CROSS JOIN tag_groups g ON g.id = t.group_id";

    private const string StartsSo = "t.name > $p AND t.name < $q";

    private const string Offered = """
        (t.file_count > 0 OR t.name = $exact
         OR EXISTS (SELECT 1 FROM tag_aliases WHERE tag_id = t.id) OR EXISTS (SELECT 1 FROM tag_aliases WHERE target_id = t.id)
         OR EXISTS (SELECT 1 FROM tag_parents WHERE child_id = t.id) OR EXISTS (SELECT 1 FROM tag_parents WHERE parent_id = t.id))
        """;

    private const string InGroup = "t.group_id = (SELECT id FROM tag_groups WHERE name = $group)";

    private readonly record struct Row(long Id, TagRef Ref, string Display, long FileCount, long? MatchCount);

    /// <summary>
    /// The exact name, then names that start with the text, then names that contain it, each by file count. A group prefix
    /// limits the list to that group; alone it lists the group's most used tags.
    /// </summary>
    public Task<IReadOnlyList<TagSuggestion>> SuggestAsync(string typed, int limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(typed);
        return Read<IReadOnlyList<TagSuggestion>>((c, tx) =>
        {
            var (group, rest) = TagName.Split(typed, GroupNames());
            var text = TagName.Canonical(rest);
            var rows = new List<Row>();
            if (limit <= 0 || (text is null && (group is null || !string.IsNullOrWhiteSpace(rest)))) return Suggestions(c, tx, rows);

            var inGroup = group is null ? "" : " AND " + InGroup;

            void Add(string where, string value, string select = Columns)
            {
                if (rows.Count >= limit) return;
                ct.ThrowIfCancellationRequested();
                using var cmd = c.Cmd($"{select} WHERE {where}{inGroup} AND {Offered} ORDER BY t.file_count DESC, t.sort_key, t.name, g.position LIMIT $limit", tx)
                    .P("$p", value).P("$exact", text).P("$limit", limit - rows.Count);
                if (group is not null) cmd.P("$group", group);
                if (text is not null)
                {
                    cmd.P("$q", After(text)).P("$match", SqlCompiler.QuoteFts(text)).P("$like", "%" + SqlCompiler.EscapeLike(text) + "%");
                }

                rows.AddRange(Rows(cmd, ct));
            }

            // Few such tags are found by name or group and sorted; among many the most used are met soon by walking.
            string From(string where)
            {
                using var cmd = c.Cmd($"SELECT count(*) FROM (SELECT 1 FROM tags t WHERE {where}{inGroup} LIMIT $many)", tx)
                    .P("$many", WalkAbove == int.MaxValue ? int.MaxValue : WalkAbove + 1L);
                if (group is not null) cmd.P("$group", group);
                if (text is not null) cmd.P("$p", text).P("$q", After(text));
                return (long)cmd.ExecuteScalar()! > WalkAbove ? ByCount : Columns;
            }

            if (text is null)
            {
                Add("1", "", From("1"));
                return Suggestions(c, tx, rows);
            }

            // The three do not overlap, so no tag comes twice.
            const string NotAtStart = " AND NOT (t.name >= $p AND t.name < $q)";
            Add("t.name = $p", text);
            if (rows.Count < limit) Add(StartsSo, text, From(StartsSo));
            if (text.EnumerateRunes().Count() >= 3)
                Add("t.id IN (SELECT rowid FROM tags_fts WHERE tags_fts MATCH $match)" + NotAtStart, text);
            else if (!Ascii.IsValid(text))
                Add("t.name LIKE $like ESCAPE '\\'" + NotAtStart, text);
            return Suggestions(c, tx, rows);
        }, ct);
    }

    /// <summary>The tags added to files last, newest first.</summary>
    public Task<IReadOnlyList<TagSuggestion>> RecentAsync(int limit, CancellationToken ct) => Read<IReadOnlyList<TagSuggestion>>((c, tx) =>
    {
        if (limit <= 0) return [];
        using var cmd = c.Cmd($"{Columns} WHERE t.last_used IS NOT NULL AND {Offered} ORDER BY t.last_used DESC, t.sort_key, t.name LIMIT $limit", tx)
            .P("$exact", null).P("$limit", limit);
        return Suggestions(c, tx, Rows(cmd, ct));
    }, ct);

    /// <summary>
    /// The tag of that name, with or without files; a synonym is returned as itself. A <paramref name="group"/> of "" is
    /// general. Null is any group: the general tag when there is one, otherwise the one with most files.
    /// </summary>
    public Task<TagInfo?> FindAsync(string? group, string name, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Read<TagInfo?>((c, tx) => TagName.Canonical(name) is { } canonical && Find(c, tx, group, canonical, ct) is { } row
            ? new TagInfo(row.Id, row.Ref, row.Display, row.FileCount, row.MatchCount)
            : null, ct);
    }

    /// <summary>
    /// What was probably meant by a name that no tag has: a mistyped group of an existing tag first, otherwise the nearest
    /// name (restricted Damerau-Levenshtein distance 2, or 1 under 5 characters), in the typed group when there is one.
    /// </summary>
    public Task<TagSuggestion?> ClosestAsync(string typed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(typed);
        return Read<TagSuggestion?>((c, tx) =>
        {
            var (group, rest) = TagName.Split(typed, GroupNames());
            if (TagName.Canonical(rest) is not { } name) return null;
            var found = (group is null ? InMistypedGroup(c, tx, name, ct) : null) ?? Nearest(c, tx, group, name, ct);
            return found is { } row ? Suggestions(c, tx, [row])[0] : null;
        }, ct);
    }

    private Row? InMistypedGroup(SqliteConnection c, SqliteTransaction tx, string text, CancellationToken ct)
    {
        var colon = 0;
        while (colon < text.Length && !TagName.IsColon(text[colon])) colon++;
        if (colon == text.Length || TagName.Canonical(text[..colon]) is not { } typed || TagName.Canonical(text[(colon + 1)..]) is not { } name)
            return null;
        var runes = typed.EnumerateRunes().ToArray();
        foreach (var (group, _) in tags.Groups.Where(g => g.Name.Length > 0)
                     .Select(g => (g.Name, Distance: Distance(runes, [.. g.Name.EnumerateRunes()])))
                     .Where(g => g.Distance <= Allowed(runes.Length))
                     .OrderBy(g => g.Distance))
        {
            if (Find(c, tx, group, name, ct) is { } row) return row;
        }

        return null;
    }

    private static Row? Nearest(SqliteConnection c, SqliteTransaction tx, string? group, string name, CancellationToken ct)
    {
        var runes = name.EnumerateRunes().ToArray();
        if (runes.Length < 3) return null;   // one letter off two is another name, not a typing error
        var allowed = Allowed(runes.Length);
        var scanned = runes.Length <= ScannedLength;
        // The + keeps SQLite on ix_tags_length: by group it would read every tag of the general group.
        var inGroup = group is null ? "" : " AND " + (scanned ? "+" : "") + InGroup;
        // An edit takes away at most one of the typed characters, so a name that lacks more of them is further off.
        var lacked = string.Join(" + ", Enumerable.Range(0, scanned ? runes.Length : 0).Select(i => $"(instr(t.name, $c{i}) = 0)"));
        using var cmd = c.Cmd(scanned
                ? $"{Columns} WHERE length(t.name) BETWEEN $low AND $high AND {lacked} <= $allowed{inGroup} AND {Offered}"
                : $"""
                   {Columns} JOIN (SELECT rowid, bm25(tags_fts) AS score FROM tags_fts WHERE tags_fts MATCH $match) m ON m.rowid = t.id
                   WHERE 1{inGroup} AND {Offered} ORDER BY m.score LIMIT 50
                   """, tx)
            .P("$exact", name).P("$low", runes.Length - allowed).P("$high", runes.Length + allowed)
            .P("$match", string.Join(" OR ", Enumerable.Range(0, Math.Max(0, runes.Length - 2))
                .Select(i => SqlCompiler.QuoteFts(string.Concat(runes[i..(i + 3)])))));
        if (group is not null) cmd.P("$group", group);
        if (scanned)
        {
            cmd.P("$allowed", allowed);
            for (var i = 0; i < runes.Length; i++) cmd.P($"$c{i}", runes[i].ToString());
        }

        return Rows(cmd, ct)
            .Select(row => (Row: row, Distance: Distance(runes, [.. row.Ref.Name.EnumerateRunes()])))
            .Where(x => x.Distance <= allowed)
            .OrderBy(x => x.Distance).ThenByDescending(x => x.Row.FileCount).ThenBy(x => TagName.SortKey(x.Row.Ref.Name), StringComparer.Ordinal).ThenBy(x => x.Row.Ref.Name, StringComparer.Ordinal)
            .ThenBy(x => x.Row.Id)
            .Select(x => (Row?)x.Row)
            .FirstOrDefault();
    }

    /// <summary>How far off a name of this many characters may be and still be meant.</summary>
    public static int Allowed(int length) => length < 5 ? 1 : 2;

    /// <summary>Insertions, deletions, substitutions and swaps of neighbours; no part is edited twice.</summary>
    public static int Distance(Rune[] a, Rune[] b)
    {
        var two = new int[b.Length + 1];
        var one = new int[b.Length + 1];
        var row = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) one[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                row[j] = Math.Min(Math.Min(one[j] + 1, row[j - 1] + 1), one[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) row[j] = Math.Min(row[j], two[j - 2] + 1);
            }

            (two, one, row) = (one, row, two);
        }

        return one[b.Length];
    }

    private static Row? Find(SqliteConnection c, SqliteTransaction tx, string? group, string name, CancellationToken ct)
    {
        using var cmd = c.Cmd($"{Columns} WHERE t.name = $name{(group is null ? "" : " AND " + InGroup)} ORDER BY g.name <> '', t.file_count DESC, g.position LIMIT 1", tx)
            .P("$name", name);
        if (group is not null) cmd.P("$group", group);
        return Rows(cmd, ct).Select(r => (Row?)r).FirstOrDefault();
    }

    private static List<Row> Rows(SqliteCommand cmd, CancellationToken ct)
    {
        using var r = cmd.ExecuteReader();
        var rows = new List<Row>();
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            rows.Add(new Row(r.GetInt64(0), new TagRef(r.GetString(1), r.GetString(2)), r.GetString(3), r.GetInt64(4), r.GetInt64OrNull(5)));
        }

        return rows;
    }

    private List<TagSuggestion> Suggestions(SqliteConnection c, SqliteTransaction tx, IReadOnlyList<Row> rows)
    {
        var graph = tags.Graph;
        var targets = new Dictionary<long, TagRef>();
        var synonyms = rows.Where(r => graph.Resolve(r.Id) != r.Id).ToList();
        if (synonyms.Count > 0)
        {
            using var cmd = c.Cmd($"{Columns} WHERE t.id IN (SELECT value FROM json_each($ids))", tx)
                .P("$ids", TagRows.Json(synonyms.Select(r => graph.Resolve(r.Id))));
            foreach (var row in Rows(cmd, CancellationToken.None)) targets[row.Id] = row.Ref;
        }

        // The count shown is that of the files that show the tag; the order stays by the files given it.
        return [.. rows.Select(r => new TagSuggestion(r.Id, r.Ref, r.Display, r.MatchCount ?? r.FileCount,
            targets.TryGetValue(graph.Resolve(r.Id), out var target) ? target : null))];
    }

    private HashSet<string> GroupNames() => [.. tags.Groups.Where(g => g.Name.Length > 0).Select(g => g.Name)];

    /// <summary>The first string after all that start with <paramref name="prefix"/>, in SQLite's order (by code point).</summary>
    private static string After(string prefix)
    {
        var last = Rune.GetRuneAt(prefix, prefix.Length - (char.IsLowSurrogate(prefix[^1]) ? 2 : 1));
        var next = last.Value == 0xD7FF ? 0xE000 : last.Value + 1;   // no character is a surrogate
        return string.Concat(prefix.AsSpan(0, prefix.Length - last.Utf16SequenceLength), new Rune(next).ToString());
    }

    private Task<T> Read<T>(Func<SqliteConnection, SqliteTransaction, T> read, CancellationToken ct) => Task.Run(() =>
    {
        using var c = db.OpenReader();
        using var tx = c.BeginTransaction(deferred: true);   // one moment for all the queries
        ct.ThrowIfCancellationRequested();
        return read(c, tx);
    }, ct);
}
