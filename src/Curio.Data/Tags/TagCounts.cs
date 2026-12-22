using Curio.Core.Search;
using Curio.Data.Sql;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tags;

/// <summary>
/// Counts that are worked out in the background (spec §4, plan M2a Task 20). Both work in slices, awaiting
/// <c>between</c> before each (the caller waits there while the user's own work runs) and hold the writer only to write.
/// </summary>
public static class TagCounts
{
    private const int TagsPerWrite = 200;
    // Few enough that the last try of a load, which reads on the writer, keeps others waiting only briefly.
    private const int SetsPerLoad = 20;
    private const int TooMany = 1_000;
    private const int FilesPerSlice = 2_000;
    private const long RowsPerSlice = 100_000;

    private static readonly SetKey.Query Trashed =
        new(SetSource.Status, "SELECT id FROM files WHERE status = 'trashed' ORDER BY id", "");

    private const string FileRecount = "(SELECT count(DISTINCT tag_id) FROM file_tags WHERE file_id = files.id)";
    private const string TagRecount = """
        (SELECT count(DISTINCT ft.file_id) FROM file_tags ft JOIN files f ON f.id = ft.file_id
          WHERE ft.tag_id = tags.id AND f.status <> 'trashed')
        """;

    /// <summary>
    /// Writes <c>match_count</c>: the files outside the Trash that show the tag, or null for a tag no rule touches.
    /// Covers the given tags, their preferred forms and everything above them, with all synonyms of those; all tags with
    /// rules for null or when that is more than 1,000. A change committed meanwhile may be missed: whoever makes it asks
    /// again. The sets are read without filling the index's cache.
    /// </summary>
    public static Task RecomputeMatchesAsync(SqliteDatabase db, TagIndex index, IReadOnlyCollection<long>? tags,
        Func<CancellationToken, Task> between, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(between);
        long[]? asked = tags is null ? null : [.. tags];
        return Task.Run(async () =>
        {
            var graph = index.Graph;
            long[]? affected = asked is null ? null
                : [.. asked.SelectMany(t => graph.Ancestors(t).Append(graph.Resolve(t))).Distinct()
                    .SelectMany(t => graph.Synonyms(t).Append(t))
                    .Concat(asked).Distinct()];
            if (affected is null or { Length: > TooMany })
            {
                // Those with rules, and those whose count has to go because their rules did.
                affected = [.. Read(db, "SELECT id, match_count IS NOT NULL FROM tags ORDER BY id", r => (Id: r.GetInt64(0), Counted: r.GetInt64(1) != 0))
                    .Where(t => t.Counted || graph.HasRules(t.Id)).Select(t => t.Id)];
            }

            FileSet? trashed = null;
            foreach (var batch in affected.Chunk(TagsPerWrite))
            {
                await between(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var expanded = batch.Where(graph.HasRules).ToDictionary(t => t, graph.Expand);
                trashed ??= (await index.ReadAsync([Trashed], ct).ConfigureAwait(false))[Trashed];
                var sets = new Dictionary<long, FileSet>();
                foreach (var group in expanded.Values.SelectMany(e => e).Distinct().Chunk(SetsPerLoad))
                {
                    var read = await index.ReadAsync([.. group.Select(t => (SetKey)new SetKey.Tag(t))], ct).ConfigureAwait(false);
                    foreach (var t in group) sets[t] = read[new SetKey.Tag(t)];
                }

                var counts = batch.Select(t => (Tag: t, Count: expanded.TryGetValue(t, out var all)
                    ? (long?)FileSet.Union([.. all.Select(a => sets[a])]).AndNot(trashed).Count
                    : null)).ToList();
                await db.Writer.RunAsync((c, tx) =>
                {
                    using var cmd = c.Cmd("UPDATE tags SET match_count = $n WHERE id = $id AND match_count IS NOT $n", tx)
                        .P("$n", 0L).P("$id", 0L);
                    foreach (var (tag, count) in counts)
                    {
                        cmd.Parameters["$n"].Value = (object?)count ?? DBNull.Value;
                        cmd.Parameters["$id"].Value = tag;
                        cmd.ExecuteNonQuery();
                    }

                    return 0;
                }, ct).ConfigureAwait(false);
            }
        }, ct);
    }

    /// <summary>
    /// Recounts <c>files.tag_count</c> and <c>tags.file_count</c> and returns how many files and tags were wrong; with
    /// <paramref name="repair"/> they are set right. Each slice is checked again in the transaction that writes it, so an
    /// edit made meanwhile is never overwritten. After a repair, or a stop part way, tell the <see cref="TagIndex"/> that
    /// <see cref="SetSource.Counts"/> changed.
    /// </summary>
    public static Task<(int Files, int Tags)> CheckAsync(SqliteDatabase db, bool repair, Func<CancellationToken, Task> between,
        CancellationToken ct) => CheckAsync(db, repair, between, static (_, _) => { }, ct);

    /// <summary>As the public overload; <paramref name="soFar"/> gets the numbers after each slice, for a caller that is stopped.</summary>
    internal static Task<(int Files, int Tags)> CheckAsync(SqliteDatabase db, bool repair, Func<CancellationToken, Task> between,
        Action<int, int> soFar, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(between);
        return Task.Run(async () =>
        {
            var files = 0;
            var tags = 0;
            // Files first: the triggers keep file_count by tag_count.
            for (var after = 0L; ;)
            {
                await between(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var last = Read(db, "SELECT max(id) FROM (SELECT id FROM files WHERE id > $after ORDER BY id LIMIT $n)",
                    r => r.GetInt64OrNull(0), ("$after", after), ("$n", FilesPerSlice))[0];
                if (last is not { } upTo) break;
                var wrong = Read(db, $"SELECT id FROM files WHERE id > $after AND id <= $upto AND tag_count <> {FileRecount}",
                    r => r.GetInt64(0), ("$after", after), ("$upto", upTo));
                files += repair ? await RepairAsync(db, "files", "tag_count", FileRecount, wrong, ct).ConfigureAwait(false) : wrong.Count;
                soFar(files, tags);
                after = upTo;
            }

            // A slice of tags is bounded by their rows too: one very common tag is a slice of its own.
            var all = Read(db, "SELECT id, file_count FROM tags ORDER BY id", r => (Id: r.GetInt64(0), Rows: r.GetInt64(1)));
            for (var start = 0; start < all.Count;)
            {
                await between(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var end = start;
                for (var rows = 0L; end < all.Count && end - start < TagsPerWrite && rows < RowsPerSlice; end++) rows += all[end].Rows;
                var json = TagRows.Json(all.GetRange(start, end - start).Select(t => t.Id));
                var wrong = Read(db, $"SELECT id FROM tags WHERE id IN (SELECT value FROM json_each($ids)) AND file_count <> {TagRecount}",
                    r => r.GetInt64(0), ("$ids", json));
                tags += repair ? await RepairAsync(db, "tags", "file_count", TagRecount, wrong, ct).ConfigureAwait(false) : wrong.Count;
                soFar(files, tags);
                start = end;
            }

            return (files, tags);
        }, ct);
    }

    // The table, column and recount are constants of this class.
    private static async Task<int> RepairAsync(SqliteDatabase db, string table, string column, string recount, List<long> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return 0;
        return await db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd($"""
                UPDATE {table} SET {column} = {recount}
                 WHERE id IN (SELECT value FROM json_each($ids)) AND {column} <> {recount}
                RETURNING id
                """, tx).P("$ids", TagRows.Json(ids));
            using var r = cmd.ExecuteReader();
            var repaired = 0;
            while (r.Read()) repaired++;
            return repaired;
        }, ct).ConfigureAwait(false);
    }

    // A connection per read: no snapshot is held while the caller waits between slices.
    private static List<T> Read<T>(SqliteDatabase db, string sql, Func<SqliteDataReader, T> row, params (string Name, object Value)[] values)
    {
        using var c = db.OpenReader();
        using var cmd = c.Cmd(sql);
        foreach (var (name, value) in values) cmd.P(name, value);
        using var r = cmd.ExecuteReader();
        var rows = new List<T>();
        while (r.Read()) rows.Add(row(r));
        return rows;
    }
}
