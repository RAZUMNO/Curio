using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Core.Undo;
using Curio.Data.Folders;
using Curio.Data.Sql;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tags;

/// <summary>
/// Putting a <see cref="TagDelta"/> back. The parts run in this order, each skipping what is gone: groups back; the rows,
/// rejections and rules the step added are taken away; the tags it created are deleted if nothing uses them (before old
/// names come back, which one of them may hold); deleted tags back with their ids; names back; removed rows, rejections
/// and rules back; ratings and states; groups the step added are deleted if empty.
/// An <see cref="TagDelta.Atomic"/> step skips no tag or group it has to restore, rename or put rows or rejections on:
/// when one is gone and has no namesake to stand in, the whole undo is rolled back (<see cref="UndoResult.Blocked"/>).
/// Changes of the tags are refused out of order before that (<see cref="TagDelta.NewestOnly"/>, <see cref="Footprint"/>).
/// </summary>
public sealed partial class TagService
{
    internal Task<UndoResult> UndoAsync(TagDelta step, IProgress<int>? progress, CancellationToken ct) => Task.Run(async () =>
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        var run = new UndoRun(step, _clock.NowMs);
        var began = false;
        try
        {
            _closing.Token.ThrowIfCancellationRequested();   // a running undo finishes; one that had to wait does not start
            // Undone out of order, such a change would lose what a newer one built on it.
            if (step.NewestOnly && step.Number != NewestStanding) return new UndoResult(0, 0, Blocked: true);
            // A step of rules or a new group may, but only whole and only where no newer standing change builds on it:
            // that one's undo would bring back what this one takes away, with this step used up.
            var newer = step.Number == 0 ? [] : _standing.Where(s => s.Key > step.Number).Select(s => s.Value).ToList();
            if (newer.Exists(change => change.Meets(step))) return new UndoResult(0, 0, Blocked: true);
            run.Whole = newer.Count > 0;
            var sources = new List<SetSource>();
            var rules = step.SynonymsAdded.Count + step.SynonymsRemoved.Count + step.ParentsAdded.Count + step.ParentsRemoved.Count > 0;
            if (rules || step.Tags().Any()) sources.AddRange([SetSource.Counts, SetSource.Tags]);
            if (step.Ratings.Count > 0) sources.Add(SetSource.Ratings);
            if (step.States.Count > 0) sources.Add(SetSource.Status);
            var reported = 0;
            foreach (var batch in Batches(Parts(step), step.Atomic ? int.MaxValue : ChunkRows))
            {
                ct.ThrowIfCancellationRequested();
                (TagGraph Graph, bool Broken)? rulesNow = null;
                List<TagGroup>? groups = null;
                began = true;
                try
                {
                    await _db.Writer.RunAsync((c, tx) =>
                    {
                        foreach (var (part, start, count) in batch) part.Apply(run, c, tx, start, count);
                        if (run.Rules) rulesNow = LoadRules(c, tx);
                        if (run.Groups) groups = LoadGroups(c, tx);
                        return 0;
                    }, ct).ConfigureAwait(false);
                    _standing.Remove(step.Number);   // a change of the tags is this one transaction
                    if (rulesNow is { } loaded) Use(loaded);
                    if (groups is not null) _groups = groups;
                }
                finally
                {
                    _index.Changed([.. run.Touched], [.. sources]);
                }

                if (run.Restored.Count > reported) progress?.Report(reported = run.Restored.Count);
            }

            return new UndoResult(run.Restored.Count, run.GoneFiles.Count + run.GoneTags.Count + run.GoneOther);
        }
        catch (NameTaken)
        {
            began = false;   // a change of the tags is one transaction: nothing of it happened
            return new UndoResult(0, 0, NameTaken: true);
        }
        catch (StepBlocked)
        {
            began = false;
            return new UndoResult(0, 0, Blocked: true);
        }
        finally
        {
            _gate.Release();
            if (began && run.Queries) TellRewritten();
            if (began) Raise(new TagsChanged([.. run.Touched], run.Rules, run.Groups));
        }
    });

    /// <summary>A name the undo has to give back is another tag's now.</summary>
    private sealed class NameTaken : Exception;

    /// <summary>A tag or group that a change of the tags needs was removed by a newer change.</summary>
    private sealed class StepBlocked : Exception;

    /// <summary>One list of a step, or a step of its own (<see cref="Count"/> 1); a batch may take a slice of it.</summary>
    private sealed record Part(int Count, Action<UndoRun, SqliteConnection, SqliteTransaction, int, int> Apply);

    private sealed class UndoRun(TagDelta step, long now)
    {
        public TagDelta Step => step;
        public long Now => now;
        public bool Whole { get; set; }

        /// <summary>Something the step did cannot be taken back: refused when it has to be <see cref="Whole"/>.</summary>
        public void Partly()
        {
            if (Whole) throw new StepBlocked();
        }
        public HashSet<long> Restored { get; } = [];
        public HashSet<long> GoneFiles { get; } = [];
        public HashSet<long> GoneTags { get; } = [];
        public int GoneOther { get; set; }
        public HashSet<long> Touched { get; } = [];
        public Dictionary<long, long> Remap { get; } = [];   // a tag's id in the step → the tag that has its name now
        public bool Rules { get; set; }
        public bool Groups { get; set; }
        public bool Queries { get; set; }

        /// <summary><see cref="Tag"/> for something to be put on it: a change of the tags cannot do without.</summary>
        public long? TagToPutOn(SqliteConnection c, SqliteTransaction tx, long tag)
        {
            var found = Tag(c, tx, tag);
            return found is null && step.Atomic ? throw new StepBlocked() : found;
        }

        /// <summary>The tag to use for <paramref name="tag"/>: itself, or the one with its name; null (counted) when both are gone.</summary>
        public long? Tag(SqliteConnection c, SqliteTransaction tx, long tag)
        {
            if (Remap.TryGetValue(tag, out var other)) return Use(other);
            if (Exists(c, tx, tag)) return Use(tag);
            if (step.NameOf(tag) is { } name && Find(c, tx, name.Group, name.Name) is { } same) return Use(same);
            GoneTags.Add(tag);
            return null;

            long Use(long id)
            {
                Touched.Add(id);
                return id;
            }
        }

        /// <summary>Whether both tags are there themselves, no namesake standing in.</summary>
        public bool Stands(SqliteConnection c, SqliteTransaction tx, long one, long other) => Exists(c, tx, one) && Exists(c, tx, other);

        public static bool Exists(SqliteConnection c, SqliteTransaction tx, long tag)
        {
            using var cmd = c.Cmd("SELECT EXISTS (SELECT 1 FROM tags WHERE id = $id)", tx).P("$id", tag);
            return (long)cmd.ExecuteScalar()! != 0;
        }

        public void Missing(SqliteConnection c, SqliteTransaction tx, IEnumerable<long> files)
        {
            using var cmd = c.Cmd("SELECT value FROM json_each($files) WHERE value NOT IN (SELECT id FROM files)", tx)
                .P("$files", TagRows.Json(files));
            using var r = cmd.ExecuteReader();
            while (r.Read()) GoneFiles.Add(r.GetInt64(0));
        }
    }

    private static IEnumerable<List<(Part Part, int Start, int Count)>> Batches(IEnumerable<Part> parts, int size)
    {
        var batch = new List<(Part, int, int)>();
        var room = size;
        foreach (var part in parts)
        {
            for (var start = 0; start < part.Count;)
            {
                var count = Math.Min(room, part.Count - start);
                batch.Add((part, start, count));
                start += count;
                room -= count;
                if (room > 0) continue;
                yield return batch;
                (batch, room) = ([], size);
            }
        }

        if (batch.Count > 0) yield return batch;
    }

    private static Part Slices<T>(List<T> list, Action<UndoRun, SqliteConnection, SqliteTransaction, List<T>> apply) =>
        new(list.Count, (run, c, tx, start, count) => apply(run, c, tx, list.GetRange(start, count)));

    private static Part[] Parts(TagDelta step) =>
    [
        Slices(step.GroupsRemoved, GroupsBack),
        Slices(step.GroupsChanged, GroupsAsTheyWere),
        Slices(step.RowsAdded, TakeRows),
        Slices(step.RejectionsAdded, TakeRejections),
        Slices(step.SynonymsAdded, TakeSynonyms),
        Slices(step.ParentsAdded, TakeParents),
        Slices(step.TagsCreated, DeleteUnused),
        Slices(step.TagsDeleted, TagsBack),
        Slices(step.TagsRenamed, NamesBack),
        Slices(step.RowsRemoved, PutRows),
        Slices(step.RejectionsRemoved, PutRejections),
        new(step.SynonymsRemoved.Count + step.ParentsRemoved.Count > 0 ? 1 : 0, (run, c, tx, _, _) => PutRules(run, c, tx)),
        Slices([.. step.LastUsed], PutLastUsed),
        Slices(step.Ratings, PutRatings),
        Slices(step.States, PutStates),
        Slices(step.GroupsAdded, DeleteGroups),
        Slices(step.QueriesChanged, (run, c, tx, changes) => run.Queries |= SmartRewrite.Restore(c, tx, changes)),
    ];

    // Only the very rows of the step (same time): the same tag given again since is a later edit's row and stays.
    private static void TakeRows(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<FileTagRow> rows)
    {
        run.Missing(c, tx, rows.Select(r => r.File));
        var there = new List<FileTagRow>();
        using (var cmd = c.Cmd("SELECT 1 FROM file_tags WHERE tag_id = $tag AND file_id = $file AND origin_id = $origin AND added_at = $at", tx)
                   .P("$tag", 0L).P("$file", 0L).P("$origin", 0L).P("$at", 0L))
        {
            foreach (var byTag in rows.GroupBy(r => r.Tag))
            {
                if (run.Tag(c, tx, byTag.Key) is not { } tag) continue;
                foreach (var row in byTag)
                {
                    cmd.Parameters["$tag"].Value = tag;
                    cmd.Parameters["$file"].Value = row.File;
                    cmd.Parameters["$origin"].Value = row.Origin;
                    cmd.Parameters["$at"].Value = row.AddedAt;
                    if (cmd.ExecuteScalar() is not null) there.Add(row with { Tag = tag });
                }
            }
        }

        foreach (var row in TagRows.Remove(c, tx, there)) run.Restored.Add(row.File);
    }

    private static void PutRows(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<FileTagRow> rows)
    {
        run.Missing(c, tx, rows.Select(r => r.File));
        var back = new List<FileTagRow>();
        foreach (var byTag in rows.GroupBy(r => r.Tag))
        {
            if (run.TagToPutOn(c, tx, byTag.Key) is { } tag) back.AddRange(byTag.Select(r => r with { Tag = tag }));
        }

        foreach (var row in TagRows.Add(c, tx, back)) run.Restored.Add(row.File);
    }

    private static void TakeRejections(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<RejectionRow> rows) =>
        Rejections(run, c, tx, rows, run.Tag, "DELETE FROM tag_rejections WHERE file_id = $file AND tag_id = $tag AND rejected_at = $at");

    private static void PutRejections(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<RejectionRow> rows) =>
        Rejections(run, c, tx, rows, run.TagToPutOn, """
            INSERT INTO tag_rejections(file_id, tag_id, rejected_at)
            SELECT id, $tag, $at FROM files WHERE id = $file
            ON CONFLICT DO NOTHING
            """);

    private static void Rejections(
        UndoRun run, SqliteConnection c, SqliteTransaction tx, List<RejectionRow> rows,
        Func<SqliteConnection, SqliteTransaction, long, long?> tagFor, string sql)
    {
        run.Missing(c, tx, rows.Select(r => r.File));
        using var cmd = c.Cmd(sql, tx).P("$file", 0L).P("$tag", 0L).P("$at", 0L);
        foreach (var row in rows)
        {
            if (tagFor(c, tx, row.Tag) is not { } tag) continue;
            cmd.Parameters["$file"].Value = row.File;
            cmd.Parameters["$tag"].Value = tag;
            cmd.Parameters["$at"].Value = row.RejectedAt;
            if (cmd.ExecuteNonQuery() == 1) run.Restored.Add(row.File);
        }
    }

    // Only where the step's own time still stands: a later use stays.
    private static void PutLastUsed(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<KeyValuePair<long, (long? Old, long New)>> used)
    {
        using var cmd = c.Cmd("UPDATE tags SET last_used = $old WHERE id = $id AND last_used = $new", tx)
            .P("$id", 0L).P("$old", 0L).P("$new", 0L);
        foreach (var (tag, (old, set)) in used)
        {
            cmd.Parameters["$id"].Value = tag;
            cmd.Parameters["$old"].Value = (object?)old ?? DBNull.Value;
            cmd.Parameters["$new"].Value = set;
            cmd.ExecuteNonQuery();
        }
    }

    private static void PutRatings(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<(long File, long? Old)> ratings)
    {
        run.Missing(c, tx, ratings.Select(r => r.File));
        using var cmd = c.Cmd("UPDATE files SET rating = $old, modified_at = $now WHERE id = $file AND rating IS $set", tx)
            .P("$old", 0L).P("$file", 0L).P("$set", run.Step.RatingSet).P("$now", run.Now);
        foreach (var (file, old) in ratings)
        {
            cmd.Parameters["$old"].Value = (object?)old ?? DBNull.Value;
            cmd.Parameters["$file"].Value = file;
            if (cmd.ExecuteNonQuery() > 0) run.Restored.Add(file);
        }
    }

    private static void PutStates(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<(long File, string Old, string New)> states)
    {
        run.Missing(c, tx, states.Select(s => s.File));
        using var cmd = c.Cmd("UPDATE files SET status = $old, modified_at = $now WHERE id = $file AND status = $new", tx)
            .P("$old", "").P("$file", 0L).P("$new", "").P("$now", run.Now);
        foreach (var (file, old, set) in states)
        {
            cmd.Parameters["$old"].Value = old;
            cmd.Parameters["$file"].Value = file;
            cmd.Parameters["$new"].Value = set;
            // The row count also holds what the tag count trigger wrote, hence "> 0".
            if (cmd.ExecuteNonQuery() > 0) run.Restored.Add(file);
        }
    }

    private static void DeleteUnused(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<TagRecord> tags)
    {
        using var cmd = c.Cmd("""
            DELETE FROM tags WHERE id = $id
               AND NOT EXISTS (SELECT 1 FROM file_tags WHERE tag_id = $id)
               AND NOT EXISTS (SELECT 1 FROM tag_rejections WHERE tag_id = $id)
               AND NOT EXISTS (SELECT 1 FROM tag_aliases WHERE tag_id = $id)
               AND NOT EXISTS (SELECT 1 FROM tag_aliases WHERE target_id = $id)
               AND NOT EXISTS (SELECT 1 FROM tag_parents WHERE child_id = $id)
               AND NOT EXISTS (SELECT 1 FROM tag_parents WHERE parent_id = $id)
            """, tx).P("$id", 0L);
        foreach (var tag in tags)
        {
            cmd.Parameters["$id"].Value = tag.Id;
            cmd.ExecuteNonQuery();
            run.Touched.Add(tag.Id);
        }
    }

    // With the old id (ids are never given out twice). A tag made since with the same name takes its place.
    private static void TagsBack(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<TagRecord> tags)
    {
        foreach (var tag in tags)
        {
            run.Touched.Add(tag.Id);
            if (UndoRun.Exists(c, tx, tag.Id)) continue;
            if (Find(c, tx, tag.Group, tag.Name) is { } same)
            {
                // A tag of the name that nothing uses can take the deleted one's place; one in use is someone's work.
                if (InUse(c, tx, same)) throw new NameTaken();
                run.Remap[tag.Id] = same;
                continue;
            }

            using var cmd = c.Cmd("""
                INSERT INTO tags(id, group_id, name, sort_key, display, match_count, last_used, created_at)
                SELECT $id, id, $name, $key, $display, $match, $used, $created FROM tag_groups WHERE name = $group
                """, tx)
                .P("$id", tag.Id).P("$group", tag.Group).P("$name", tag.Name)
                .P("$key", TagName.SortKey(tag.Name)).P("$display", tag.Display)
                .P("$match", tag.MatchCount).P("$used", tag.LastUsed).P("$created", tag.CreatedAt);
            if (cmd.ExecuteNonQuery() == 0) throw new StepBlocked();   // its group is gone
        }
    }

    private static bool InUse(SqliteConnection c, SqliteTransaction tx, long tag)
    {
        using var cmd = c.Cmd("""
            SELECT EXISTS (SELECT 1 FROM file_tags WHERE tag_id = $id)
                OR EXISTS (SELECT 1 FROM tag_rejections WHERE tag_id = $id)
                OR EXISTS (SELECT 1 FROM tag_aliases WHERE tag_id = $id OR target_id = $id)
                OR EXISTS (SELECT 1 FROM tag_parents WHERE child_id = $id OR parent_id = $id)
            """, tx).P("$id", tag);
        return (long)cmd.ExecuteScalar()! != 0;
    }

    private static void NamesBack(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<OldTagName> names)
    {
        foreach (var old in names)
        {
            run.Touched.Add(old.Id);
            using var cmd = c.Cmd("""
                UPDATE OR IGNORE tags SET group_id = (SELECT id FROM tag_groups WHERE name = $group), name = $name, sort_key = $key,
                       display = $display
                 WHERE id = $id
                """, tx).P("$id", old.Id).P("$group", old.Group).P("$name", old.Name).P("$key", TagName.SortKey(old.Name)).P("$display", old.Display);
            if (cmd.ExecuteNonQuery() != 0) continue;
            // Ignored: another tag has the name, or the tag's group is gone. No row: the tag is.
            if (UndoRun.Exists(c, tx, old.Id) && Find(c, tx, old.Group, old.Name) is not null) throw new NameTaken();
            throw new StepBlocked();
        }
    }

    private static void TakeSynonyms(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<SynonymRow> rules)
    {
        run.Rules = true;
        using var cmd = c.Cmd("DELETE FROM tag_aliases WHERE tag_id = $a AND target_id = $b AND created_at = $at", tx)
            .P("$a", 0L).P("$b", 0L).P("$at", 0L);
        foreach (var rule in rules)
        {
            cmd.Parameters["$a"].Value = rule.Tag;
            cmd.Parameters["$b"].Value = rule.Target;
            cmd.Parameters["$at"].Value = rule.CreatedAt;
            cmd.ExecuteNonQuery();
            run.Touched.UnionWith([rule.Tag, rule.Target]);
        }
    }

    private static void TakeParents(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<ParentRow> rules)
    {
        run.Rules = true;
        using var cmd = c.Cmd("DELETE FROM tag_parents WHERE child_id = $a AND parent_id = $b AND created_at = $at", tx)
            .P("$a", 0L).P("$b", 0L).P("$at", 0L);
        foreach (var rule in rules)
        {
            cmd.Parameters["$a"].Value = rule.Child;
            cmd.Parameters["$b"].Value = rule.Parent;
            cmd.Parameters["$at"].Value = rule.CreatedAt;
            cmd.ExecuteNonQuery();
            run.Touched.UnionWith([rule.Child, rule.Parent]);
        }
    }

    // Rules added since may make one of these close a loop. All are checked at once; only when that fails, one by one.
    private static void PutRules(UndoRun run, SqliteConnection c, SqliteTransaction tx)
    {
        run.Rules = true;
        var synonyms = Pairs(c, tx, "SELECT tag_id, target_id FROM tag_aliases");
        var parents = Pairs(c, tx, "SELECT child_id, parent_id FROM tag_parents");
        var targets = synonyms.ToDictionary(s => s.Item1, s => s.Item2);
        var known = parents.ToHashSet();
        var newSynonyms = new List<SynonymRow>();
        var newParents = new List<ParentRow>();
        foreach (var rule in run.Step.SynonymsRemoved)
        {
            if (!run.Stands(c, tx, rule.Tag, rule.Target)) run.Partly();
            if (run.Tag(c, tx, rule.Tag) is not { } tag || run.Tag(c, tx, rule.Target) is not { } target) continue;
            if (targets.TryGetValue(tag, out var other))
            {
                if (other != target) run.GoneOther++;   // the tag has another target now
                continue;
            }

            targets.Add(tag, target);
            newSynonyms.Add(rule with { Tag = tag, Target = target });
        }

        foreach (var rule in run.Step.ParentsRemoved)
        {
            if (!run.Stands(c, tx, rule.Child, rule.Parent)) run.Partly();
            if (run.Tag(c, tx, rule.Child) is not { } child || run.Tag(c, tx, rule.Parent) is not { } parent) continue;
            if (known.Add((child, parent))) newParents.Add(rule with { Child = child, Parent = parent });
        }

        if (RuleSet.TryBuild(targets.Select(t => (t.Key, t.Value)), known) is null)
        {
            var rules = new RuleSet(synonyms, parents);
            newSynonyms.RemoveAll(s => Refused(rules.TryAddSynonym(s.Tag, s.Target)));
            newParents.RemoveAll(p => Refused(rules.TryAddParent(p.Child, p.Parent)));
        }

        foreach (var rule in newSynonyms)
            Insert("INSERT INTO tag_aliases(tag_id, target_id, source, created_at) VALUES ($a, $b, $source, $at)", rule.Tag, rule.Target, rule.Source, rule.CreatedAt);
        foreach (var rule in newParents)
            Insert("INSERT INTO tag_parents(child_id, parent_id, source, created_at) VALUES ($a, $b, $source, $at)", rule.Child, rule.Parent, rule.Source, rule.CreatedAt);

        bool Refused(IReadOnlyList<long>? loop)
        {
            if (loop is null) return false;
            run.Partly();
            run.GoneOther++;
            return true;
        }

        void Insert(string sql, long a, long b, string source, long at)
        {
            using var cmd = c.Cmd(sql, tx).P("$a", a).P("$b", b).P("$source", source).P("$at", at);
            cmd.ExecuteNonQuery();
        }
    }

    private static void GroupsBack(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<GroupRecord> groups)
    {
        run.Groups = true;
        foreach (var g in groups)
        {
            // With the old id when it is free; tags find their group by its name. A group of the name made since stays.
            using var cmd = c.Cmd("""
                INSERT INTO tag_groups(id, name, display, color, position, built_in)
                SELECT iif(EXISTS (SELECT 1 FROM tag_groups WHERE id = $id), NULL, $id), $name, $display, $color, $position, $builtIn
                 WHERE NOT EXISTS (SELECT 1 FROM tag_groups WHERE name = $name)
                """, tx)
                .P("$id", g.Id).P("$name", g.Name).P("$display", g.Display).P("$color", g.Color).P("$position", g.Position)
                .P("$builtIn", g.BuiltIn ? 1 : 0);
            cmd.ExecuteNonQuery();

            // A general tag that starts like the group could not be typed once it is back; those the step renames back
            // are the group's own and leave general again.
            using var alike = c.Cmd("""
                SELECT EXISTS (SELECT 1 FROM tags WHERE group_id = $general AND name >= $from AND name < $to
                                  AND id NOT IN (SELECT value FROM json_each($back)))
                """, tx)
                .P("$general", GeneralGroup).P("$from", g.Name + ":").P("$to", g.Name + ";")   // ';' is the character after ':'
                .P("$back", TagRows.Json(run.Step.TagsRenamed.Select(t => t.Id)));
            if ((long)alike.ExecuteScalar()! != 0) throw new StepBlocked();
        }
    }

    private static void GroupsAsTheyWere(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<GroupRecord> groups)
    {
        run.Groups = true;
        foreach (var g in groups)
        {
            using var cmd = c.Cmd("UPDATE tag_groups SET display = $display, color = $color, position = $position WHERE name = $name", tx)
                .P("$name", g.Name).P("$display", g.Display).P("$color", g.Color).P("$position", g.Position);
            if (cmd.ExecuteNonQuery() == 0) throw new StepBlocked();
        }
    }

    private static void DeleteGroups(UndoRun run, SqliteConnection c, SqliteTransaction tx, List<GroupRecord> groups)
    {
        run.Groups = true;
        foreach (var g in groups)
        {
            using var cmd = c.Cmd("""
                DELETE FROM tag_groups WHERE name = $name AND built_in = 0
                   AND NOT EXISTS (SELECT 1 FROM tags WHERE group_id = tag_groups.id)
                """, tx).P("$name", g.Name);
            if (cmd.ExecuteNonQuery() == 0) run.Partly();
        }
    }
}
