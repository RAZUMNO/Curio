using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Folders;

/// <summary>A saved text as it was and as a change of a name wrote it.</summary>
internal readonly record struct QueryChange(long Folder, string Old, string New);

/// <summary>
/// The saved texts of the smart folders inside the transaction of whoever renames what they name: <see cref="FolderService"/>
/// for folders, the tag service for tags. Whoever does tells <see cref="FolderService.Committed"/> afterwards.
/// </summary>
internal static class SmartRewrite
{
    /// <summary>The groups as they are in this transaction, as the parser wants them.</summary>
    public static SearchVocabulary Vocabulary(SqliteConnection c, SqliteTransaction tx)
    {
        using var cmd = c.Cmd("SELECT name FROM tag_groups WHERE name <> ''", tx);
        using var r = cmd.ExecuteReader();
        var groups = new HashSet<string>(StringComparer.Ordinal);
        while (r.Read()) groups.Add(r.GetString(0));
        return new SearchVocabulary(groups);
    }

    /// <summary>Called after the tags got their new names. <paramref name="before"/>: the groups from before that.</summary>
    public static List<QueryChange> Tags(
        SqliteConnection c, SqliteTransaction tx, SearchVocabulary before, IReadOnlyDictionary<TagRef, TagRef> renamed)
    {
        // A general "studio:x" that moved into a new group studio is written as before and finds that very tag: writing
        // the bare "x" instead would find it in every group.
        var after = Vocabulary(c, tx);
        var moved = renamed.Where(r => !ReadsAs(r.Key, r.Value, after)).ToDictionary();
        if (moved.Count == 0) return [];

        using var used = c.Cmd("SELECT EXISTS (SELECT 1 FROM tags WHERE name = $name)", tx).P("$name", "");
        using var shared = c.Cmd("""
            SELECT EXISTS (SELECT 1 FROM tags t JOIN tag_groups g ON g.id = t.group_id WHERE t.name = $name AND g.name <> $group)
            """, tx).P("$name", "").P("$group", "");
        return Rewrite(c, tx, text => QueryRewriter.Tags(text, before, moved,
            name =>
            {
                used.Parameters["$name"].Value = name;
                return (long)used.ExecuteScalar()! != 0;
            },
            tag =>
            {
                shared.Parameters["$name"].Value = tag.Name;
                shared.Parameters["$group"].Value = tag.Group;
                return (long)shared.ExecuteScalar()! != 0;
            }));
    }

    public static List<QueryChange> Folder(SqliteConnection c, SqliteTransaction tx, IReadOnlyList<string> from, IReadOnlyList<string> to)
    {
        var vocabulary = Vocabulary(c, tx);
        return Rewrite(c, tx, text => QueryRewriter.Folder(text, vocabulary, from, to));
    }

    /// <summary>Gives back the old texts where the text is still what the change wrote. Returns whether any was.</summary>
    public static bool Restore(SqliteConnection c, SqliteTransaction tx, IReadOnlyList<QueryChange> changes)
    {
        var any = false;
        using var cmd = c.Cmd("UPDATE folders SET query = $old WHERE id = $id AND kind = 'smart' AND query = $new", tx)
            .P("$id", 0L).P("$old", "").P("$new", "");
        foreach (var (folder, old, written) in changes)
        {
            cmd.Parameters["$id"].Value = folder;
            cmd.Parameters["$old"].Value = old;
            cmd.Parameters["$new"].Value = written;
            any |= cmd.ExecuteNonQuery() > 0;
        }

        return any;
    }

    /// <summary>
    /// The ids, as JSON, of the tags that a saved text names: with its group, or by name in any group. A pattern names none.
    /// </summary>
    public static string Named(SqliteConnection c, SqliteTransaction tx)
    {
        var vocabulary = Vocabulary(c, tx);
        var bare = new HashSet<string>(StringComparer.Ordinal);
        var grouped = new HashSet<TagRef>();
        foreach (var (_, text) in Texts(c, tx))
        {
            foreach (var term in SearchParser.Parse(text, DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, vocabulary).Tags)
            {
                if (term.Group is { } group) grouped.Add(new TagRef(group, term.Name));
                else bare.Add(term.Name);
            }
        }

        var ids = new List<long>();
        using var byName = c.Cmd("SELECT id FROM tags WHERE name = $name", tx).P("$name", "");
        foreach (var name in bare)
        {
            byName.Parameters["$name"].Value = name;
            using var r = byName.ExecuteReader();
            while (r.Read()) ids.Add(r.GetInt64(0));
        }

        using var byRef = c.Cmd("SELECT t.id FROM tags t JOIN tag_groups g ON g.id = t.group_id WHERE g.name = $group AND t.name = $name", tx)
            .P("$group", "").P("$name", "");
        foreach (var tag in grouped)
        {
            byRef.Parameters["$group"].Value = tag.Group;
            byRef.Parameters["$name"].Value = tag.Name;
            if (byRef.ExecuteScalar() is long id) ids.Add(id);
        }

        return TagRows.Json(ids);
    }

    private static bool ReadsAs(TagRef old, TagRef now, SearchVocabulary after) =>
        old.Group.Length == 0 && now.Group.Length > 0
        && TagName.Split(old.Name, after.Groups) is { Group: { } group, Rest: var rest }
        && group == now.Group && TagName.Canonical(rest) == now.Name;

    private static List<(long Id, string Text)> Texts(SqliteConnection c, SqliteTransaction tx)
    {
        using var cmd = c.Cmd("SELECT id, query FROM folders WHERE kind = 'smart'", tx);
        using var r = cmd.ExecuteReader();
        var texts = new List<(long, string)>();
        while (r.Read()) texts.Add((r.GetInt64(0), r.GetString(1)));
        return texts;
    }

    private static List<QueryChange> Rewrite(SqliteConnection c, SqliteTransaction tx, Func<string, string> rewrite)
    {
        var changes = new List<QueryChange>();
        foreach (var (id, text) in Texts(c, tx))
        {
            var written = rewrite(text);
            if (written != text) changes.Add(new QueryChange(id, text, written));
        }

        using var cmd = c.Cmd("UPDATE folders SET query = $query WHERE id = $id", tx).P("$id", 0L).P("$query", "");
        foreach (var change in changes)
        {
            cmd.Parameters["$id"].Value = change.Folder;
            cmd.Parameters["$query"].Value = change.New;
            cmd.ExecuteNonQuery();
        }

        return changes;
    }
}
