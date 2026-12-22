using System.Text;
using Curio.Core.Export;
using Curio.Core.Tags;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Export;

/// <summary>A tag as export writes it: preferred form, canonical names, and where its group stands.</summary>
public readonly record struct ExportTag(int GroupPosition, TagRef Tag);

/// <summary>The text file beside an exported file (spec §8.4), and the shown tags that it and the names are made of.</summary>
public static class TagTextFile
{
    /// <summary>
    /// One tag a line in group order, then the rating; "\n" ends every line. Empty when there is neither: no file is written
    /// then. Written as UTF-8 without a byte order mark.
    /// </summary>
    public static string Lines(IEnumerable<ExportTag> tags, FileRating? rating)
    {
        ArgumentNullException.ThrowIfNull(tags);
        var text = new StringBuilder();
        foreach (var tag in tags.OrderBy(t => t.GroupPosition).ThenBy(t => t.Tag.Name, StringComparer.Ordinal))
            text.Append(tag.Tag.ToString()).Append('\n');
        if (NamePattern.RatingWord(rating) is { Length: > 0 } word) text.Append("rating:").Append(word).Append('\n');
        return text.ToString();
    }

    /// <summary>Where the text file of the file at <paramref name="relPath"/> goes: the same name, ".txt".</summary>
    public static string PathFor(string relPath)
    {
        ArgumentNullException.ThrowIfNull(relPath);
        var dot = relPath.LastIndexOf('.');
        return (dot > relPath.LastIndexOf('/') + 1 ? relPath[..dot] : relPath) + ".txt";
    }

    /// <summary>
    /// The shown tags of these files: synonyms resolved, parents included. A file without any has no entry.
    /// <paramref name="known"/> keeps the tags read, for the next call with the same <paramref name="graph"/>.
    /// </summary>
    internal static Dictionary<long, List<ExportTag>> Read(
        SqliteConnection c, SqliteTransaction tx, IReadOnlyList<long> files, TagGraph graph, Dictionary<long, ExportTag> known)
    {
        var given = new Dictionary<long, List<long>>();
        using (var cmd = c.Cmd("SELECT file_id, tag_id FROM file_tags WHERE file_id IN (SELECT value FROM json_each($files))", tx)
                   .P("$files", TagRows.Json(files)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (given.TryGetValue(r.GetInt64(0), out var tags)) tags.Add(r.GetInt64(1));
                else given.Add(r.GetInt64(0), [r.GetInt64(1)]);
            }
        }

        var shown = given.ToDictionary(f => f.Key, f => graph.Shown(f.Value));
        var unknown = shown.Values.SelectMany(tags => tags).Select(t => t.Tag).Where(t => !known.ContainsKey(t)).Distinct().ToList();
        if (unknown.Count > 0)
        {
            using var cmd = c.Cmd("""
                SELECT t.id, g.position, g.name, t.name FROM tags t JOIN tag_groups g ON g.id = t.group_id
                 WHERE t.id IN (SELECT value FROM json_each($tags))
                """, tx).P("$tags", TagRows.Json(unknown));
            using var r = cmd.ExecuteReader();
            while (r.Read()) known[r.GetInt64(0)] = new ExportTag(r.GetInt32(1), new TagRef(r.GetString(2), r.GetString(3)));
        }

        return shown.ToDictionary(
            f => f.Key, f => f.Value.Where(t => known.ContainsKey(t.Tag)).Select(t => known[t.Tag]).ToList());
    }
}
