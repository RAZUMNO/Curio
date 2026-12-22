using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Core.Undo;
using Curio.Data.Sql;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tags;

/// <summary>
/// Edits of files. Each writes at most <see cref="ChunkRows"/> (file, tag) pairs per transaction, so that imports are not
/// held up; progress counts the files done; a cancel keeps the finished transactions and returns a step for exactly those.
/// </summary>
public sealed partial class TagService
{
    internal const int ChunkRows = 5_000;
    private const long Manual = 1;

    /// <summary>Gives every tag to every file by hand, creating the tags that are new.</summary>
    /// <exception cref="ArgumentException">A name is not canonical or there is no such group.</exception>
    public Task<EditResult> AddAsync(IReadOnlyList<long> files, IReadOnlyList<TagRequest> tags, IProgress<int>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(tags);
        TagRequest[] wanted = [.. tags.DistinctBy(t => t?.Tag)];
        foreach (var tag in wanted) Check(tag);
        var touched = new HashSet<long>();
        return EditAsync(UndoKinds.TagsAdded, files, () => wanted.Length, touched, [SetSource.Counts, SetSource.Tags], (c, tx, chunk, step, touched) =>
        {
            var now = _clock.NowMs;
            var chunkJson = TagRows.Json(chunk);
            foreach (var request in wanted)
            {
                var (tag, created) = Ensure(c, tx, request, now);
                if (created is not null) step.TagsCreated.Add(created);
                touched.Add(tag);
                var used = c.LastUsed(tx, tag);
                var added = TagRows.Add(c, tx, [.. chunk.Select(f => new FileTagRow(tag, f, Manual, now))]);
                step.RowsAdded.AddRange(added);
                using (var cmd = c.Cmd("UPDATE tags SET last_used = $now WHERE id = $tag", tx).P("$now", now).P("$tag", tag))
                    cmd.ExecuteNonQuery();
                step.LastUsed[tag] = (used, now);
                var rejected = ClearRejections(c, tx, SameAs(tag), chunkJson);
                step.RejectionsRemoved.AddRange(rejected);
                step.Remember(c, tx, rejected.Select(r => r.Tag).Append(tag));
            }
        }, progress, ct);
    }

    /// <summary>
    /// Takes every given tag that shows as one of <paramref name="shownTags"/> off the files. What a site or the AI had
    /// given is kept in <c>tag_rejections</c>.
    /// </summary>
    public Task<EditResult> RemoveAsync(IReadOnlyList<long> files, IReadOnlyList<long> shownTags, IProgress<int>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(shownTags);
        long[] shown = [.. shownTags];
        var touched = new HashSet<long>();
        long[] given = [];
        var graph = TagGraph.Empty;
        int Prepare()
        {
            graph = _index.Graph;
            given = [.. shown.SelectMany(SameAs).Distinct()];
            return given.Length;
        }

        return EditAsync(UndoKinds.TagsRemoved, files, Prepare, touched, [SetSource.Counts, SetSource.Tags], (c, tx, chunk, step, touched) =>
        {
            var now = _clock.NowMs;
            var rows = new List<FileTagRow>();
            using (var cmd = c.Cmd("""
                SELECT tag_id, file_id, origin_id, added_at FROM file_tags
                 WHERE tag_id IN (SELECT value FROM json_each($tags)) AND file_id IN (SELECT value FROM json_each($files))
                """, tx).P("$tags", TagRows.Json(given)).P("$files", TagRows.Json(chunk)))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read()) rows.Add(new FileTagRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3)));
            }

            var removed = TagRows.Remove(c, tx, rows);
            step.RowsRemoved.AddRange(removed);
            touched.UnionWith(removed.Select(r => r.Tag));
            using (var cmd = c.Cmd("""
                INSERT INTO tag_rejections(file_id, tag_id, rejected_at)
                SELECT $file, id, $at FROM tags WHERE id = $tag
                ON CONFLICT DO NOTHING
                """, tx).P("$file", 0L).P("$tag", 0L).P("$at", now))
            {
                foreach (var (file, tag) in removed.Where(r => r.Origin != Manual).Select(r => (r.File, graph.Resolve(r.Tag))).Distinct())
                {
                    cmd.Parameters["$file"].Value = file;
                    cmd.Parameters["$tag"].Value = tag;
                    if (cmd.ExecuteNonQuery() == 1) step.RejectionsAdded.Add(new RejectionRow(file, tag, now));
                }
            }

            step.Remember(c, tx, removed.Select(r => r.Tag).Concat(step.RejectionsAdded.Select(r => r.Tag)));
        }, progress, ct);
    }

    /// <summary>Sets or clears (null) the rating of the files that have another.</summary>
    public Task<EditResult> SetRatingAsync(IReadOnlyList<long> files, FileRating? rating, IProgress<int>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        long? value = rating is { } set ? (long)set : null;
        return EditAsync(UndoKinds.Rating, files, () => 1, [], [SetSource.Ratings], (c, tx, chunk, step, _) =>
        {
            step.RatingSet = value;
            using (var cmd = c.Cmd("SELECT id, rating FROM files WHERE id IN (SELECT value FROM json_each($files)) AND rating IS NOT $rating", tx)
                       .P("$files", TagRows.Json(chunk)).P("$rating", value))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read()) step.Ratings.Add((r.GetInt64(0), r.GetInt64OrNull(1)));
            }

            using (var cmd = c.Cmd("""
                UPDATE files SET rating = $rating, modified_at = $now
                 WHERE id IN (SELECT value FROM json_each($files)) AND rating IS NOT $rating
                """, tx).P("$files", TagRows.Json(chunk)).P("$rating", value).P("$now", _clock.NowMs))
                cmd.ExecuteNonQuery();
        }, progress, ct);
    }

    /// <summary>Moves the files from the Inbox to the archive, or back. Trashed files stay as they are.</summary>
    public Task<EditResult> SetArchivedAsync(IReadOnlyList<long> files, bool archived, IProgress<int>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        var (from, to) = archived ? ("inbox", "archived") : ("archived", "inbox");
        return EditAsync(archived ? UndoKinds.Archived : UndoKinds.Unarchived, files, () => 1, [], [SetSource.Status], (c, tx, chunk, step, _) =>
        {
            using var cmd = c.Cmd("""
                UPDATE files SET status = $to, modified_at = $now
                 WHERE id IN (SELECT value FROM json_each($files)) AND status = $from RETURNING id
                """, tx).P("$files", TagRows.Json(chunk)).P("$from", from).P("$to", to).P("$now", _clock.NowMs);
            using var r = cmd.ExecuteReader();
            while (r.Read()) step.States.Add((r.GetInt64(0), from, to));
        }, progress, ct);
    }

    /// <summary>The preferred tag of <paramref name="tag"/> and its synonyms: the given tags that show as it.</summary>
    private IEnumerable<long> SameAs(long tag)
    {
        var graph = _index.Graph;
        var preferred = graph.Resolve(tag);
        return graph.Expand(preferred).Where(t => graph.Resolve(t) == preferred);
    }

    private static List<RejectionRow> ClearRejections(SqliteConnection c, SqliteTransaction tx, IEnumerable<long> tags, string files)
    {
        using var cmd = c.Cmd("""
            DELETE FROM tag_rejections
             WHERE tag_id IN (SELECT value FROM json_each($tags)) AND file_id IN (SELECT value FROM json_each($files))
            RETURNING file_id, tag_id, rejected_at
            """, tx).P("$tags", TagRows.Json(tags)).P("$files", files);
        using var r = cmd.ExecuteReader();
        var cleared = new List<RejectionRow>();
        while (r.Read()) cleared.Add(new RejectionRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)));
        return cleared;
    }

    /// <summary>
    /// Runs <paramref name="chunk"/> over the files, a transaction each, on a worker thread. Each transaction fills a step
    /// and a tag set of its own, which join the edit's only once it is committed. A failure after something was committed
    /// is returned with the step of that part (<see cref="EditResult.Error"/>); before that it is thrown.
    /// </summary>
    /// <param name="pairsPerFile">Asked once, under the gate.</param>
    /// <param name="touched">The tags whose sets the committed transactions changed.</param>
    private Task<EditResult> EditAsync(
        string kind, IReadOnlyList<long> files, Func<int> pairsPerFile, HashSet<long> touched, SetSource[] sources,
        Action<SqliteConnection, SqliteTransaction, long[], TagDelta, HashSet<long>> chunk, IProgress<int>? progress,
        CancellationToken ct)
    {
        long[] given = [.. files];   // the selection as it is now
        return Task.Run(async () =>
        {
            using var linked = UntilClosed(ct);
            ct = linked.Token;
            try
            {
                await _gate.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new EditResult(0, true, null);
            }

            var step = new TagDelta(this, kind);
            var cancelled = false;
            Exception? error = null;
            try
            {
                var size = Math.Max(1, ChunkRows / Math.Max(1, pairsPerFile()));
                var done = 0;
                foreach (var part in given.Distinct().Chunk(size))
                {
                    if (ct.IsCancellationRequested)
                    {
                        cancelled = true;
                        break;
                    }

                    var delta = new TagDelta(this, kind);
                    var tags = new HashSet<long>();
                    try
                    {
                        await _db.Writer.RunAsync((c, tx) =>
                        {
                            chunk(c, tx, part, delta, tags);
                            return 0;
                        }, ct).ConfigureAwait(false);
                        step.Append(delta);
                        touched.UnionWith(tags);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        cancelled = true;   // cancelled while queued: this transaction never ran
                        break;
                    }
                    finally
                    {
                        _index.Changed(tags, sources);
                    }

                    done += part.Length;
                    progress?.Report(done);
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException && !step.IsEmpty)
            {
                error = e;
            }
            finally
            {
                _gate.Release();
                if (!step.IsEmpty) Raise(new TagsChanged([.. touched], false, false));
            }

            step.Seal();
            return new EditResult(step.Files, cancelled, step.IsEmpty ? null : step, error);
        });
    }
}
