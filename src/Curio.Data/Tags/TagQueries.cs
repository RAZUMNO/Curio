using System.Text;
using Curio.Core.Tags;
using Curio.Data.Sql;

namespace Curio.Data.Tags;

/// <summary>A tag as read for the screen. <paramref name="MatchCount"/> counts the files a rule brings to it too; null: not counted.</summary>
public sealed record TagInfo(long Id, TagRef Ref, string Display, long FileCount, long? MatchCount);

/// <param name="Files">How many of the asked files exist.</param>
/// <param name="Shown">Files that show the tag, by preferred tag (given, or there through a rule).</param>
/// <param name="Given">Files that were given a tag that resolves to it, by preferred tag.</param>
/// <param name="Rating">The rating they all have; null when none has one or <paramref name="MixedRating"/>.</param>
public sealed record GivenTags(
    int Files, IReadOnlyDictionary<long, int> Shown, IReadOnlyDictionary<long, int> Given, FileRating? Rating, bool MixedRating);

/// <summary>What the tag panel reads. Each call opens its own connection and runs on a worker thread.</summary>
public static class TagQueries
{
    private const int Slice = 5_000;

    /// <summary>The tags of these ids; an id without a tag is left out.</summary>
    public static Task<IReadOnlyDictionary<long, TagInfo>> GetAsync(SqliteDatabase db, IReadOnlyCollection<long> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ids);
        return Task.Run<IReadOnlyDictionary<long, TagInfo>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            using var c = db.OpenReader();
            using var cmd = c.Cmd("""
                SELECT t.id, g.name, t.name, t.display, t.file_count, t.match_count FROM tags t JOIN tag_groups g ON g.id = t.group_id
                 WHERE t.id IN (SELECT value FROM json_each($ids))
                """).P("$ids", TagRows.Json(ids));
            using var r = cmd.ExecuteReader();
            var tags = new Dictionary<long, TagInfo>(ids.Count);
            while (r.Read())
            {
                ct.ThrowIfCancellationRequested();
                var id = r.GetInt64(0);
                tags[id] = new TagInfo(id, new TagRef(r.GetString(1), r.GetString(2)), r.GetString(3), r.GetInt64(4), r.GetInt64OrNull(5));
            }

            return tags;
        }, ct);
    }

    /// <summary>
    /// What the files have: per tag how many show it and how many were given it, and their rating. Read in slices of
    /// <see cref="Slice"/> files, so that a cancel is seen soon.
    /// </summary>
    public static Task<GivenTags> GivenAsync(SqliteDatabase db, IReadOnlyList<long> files, TagGraph graph, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(graph);
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            using var c = db.OpenReader();
            using var tx = c.BeginTransaction(deferred: true);   // the slices see one moment
            var shown = new Dictionary<long, int>();
            var given = new Dictionary<long, int>();
            var sets = new Dictionary<string, (long[] Shown, long[] Given)>(StringComparer.Ordinal);   // by the tags a file was given
            var tagsOfFile = new List<long>();
            var key = new StringBuilder();
            var found = 0;
            long rated = 0, least = long.MaxValue, most = long.MinValue;

            void Count()
            {
                if (tagsOfFile.Count == 0) return;
                key.Clear();
                foreach (var tag in tagsOfFile) key.Append(tag).Append(',');
                if (!sets.TryGetValue(key.ToString(), out var set))
                    sets[key.ToString()] = set = ([.. graph.Shown(tagsOfFile).Select(t => t.Tag)], [.. tagsOfFile.Select(graph.Resolve).Distinct()]);
                foreach (var tag in set.Shown) shown[tag] = shown.GetValueOrDefault(tag) + 1;
                foreach (var tag in set.Given) given[tag] = given.GetValueOrDefault(tag) + 1;
                tagsOfFile.Clear();
            }

            foreach (var slice in files.Chunk(Slice))
            {
                ct.ThrowIfCancellationRequested();
                var json = TagRows.Json(slice);
                using (var cmd = c.Cmd(
                           "SELECT file_id, tag_id FROM file_tags WHERE file_id IN (SELECT value FROM json_each($ids)) ORDER BY file_id, tag_id", tx)
                           .P("$ids", json))
                using (var r = cmd.ExecuteReader())
                {
                    var file = -1L;
                    while (r.Read())
                    {
                        var next = r.GetInt64(0);
                        if (next != file)
                        {
                            ct.ThrowIfCancellationRequested();
                            Count();
                            file = next;
                        }

                        var tag = r.GetInt64(1);
                        if (tagsOfFile.Count == 0 || tagsOfFile[^1] != tag) tagsOfFile.Add(tag);   // one tag, several origins
                    }

                    Count();
                }

                using (var cmd = c.Cmd(
                           "SELECT count(*), count(rating), min(rating), max(rating) FROM files WHERE id IN (SELECT value FROM json_each($ids))", tx)
                           .P("$ids", json))
                using (var r = cmd.ExecuteReader())
                {
                    r.Read();
                    found += r.GetInt32(0);
                    rated += r.GetInt64(1);
                    if (r.GetInt64(1) > 0)
                    {
                        least = Math.Min(least, r.GetInt64(2));
                        most = Math.Max(most, r.GetInt64(3));
                    }
                }
            }

            var mixed = rated > 0 && (rated < found || least != most);
            FileRating? rating = rated > 0 && !mixed ? (FileRating)least : null;
            return new GivenTags(found, shown, given, rating, mixed);
        }, ct);
    }
}
