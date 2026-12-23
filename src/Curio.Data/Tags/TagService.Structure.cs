using System.Diagnostics;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Core.Undo;
using Curio.Data.Folders;
using Curio.Data.Sql;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tags;

/// <param name="Refusal">Why nothing was changed; null when it was done or there was nothing to do.</param>
/// <param name="Undo">Null when nothing changed.</param>
public sealed record TagChange(TagRefusal? Refusal, IUndoStep? Undo);

/// <param name="Tags">The loop as shown, the tag that has the name, or the tags that would have to move.</param>
public sealed record TagRefusal(TagRefusalKind Kind, IReadOnlyList<long> Tags);

public enum TagRefusalKind
{
    NameInvalid, NameTaken, Loop, GroupReserved, GroupTaken, GroupBuiltIn, GroupHasLookalikes, HasSynonymAlready, Gone,
}

/// <summary>
/// Changes of the tags themselves: names, rules and groups. Each is one transaction, however many files a tag has: it does
/// everything or, with a <see cref="TagRefusal"/> or a failure, nothing. A change with nothing to do returns neither a
/// refusal nor a step. The step of a change that deleted, merged or renamed tags, or deleted or changed a group, can only
/// be undone while no newer change stands (<see cref="UndoResult.Blocked"/>); one that added or removed rules, or only
/// added a group, at any time as long as it can be taken back whole.
/// </summary>
public sealed partial class TagService
{
    private const long GeneralGroup = 1;

    /// <summary>Gives the tag another name, group or shown form. Its files and rules follow, as they hold its id.</summary>
    /// <param name="keepSynonym">A new tag with the old name becomes a synonym of this one.</param>
    public Task<TagChange> RenameAsync(long tag, TagRequest to, bool keepSynonym, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(to);
        return ChangeAsync(UndoKinds.TagRenamed, e =>
        {
            var old = e.Tags(tag)[0];
            var (group, name) = (to.Tag.Group, to.Tag.Name);
            var groups = LoadGroups(e.C, e.Tx).Select(g => g.Name).ToHashSet();
            // A general name that starts like a group could never be typed.
            if (TagName.Canonical(name) != name || !groups.Contains(group) || (group.Length == 0 && TagName.Split(name, groups).Group is not null))
                throw new Refused(TagRefusalKind.NameInvalid);
            var display = TagName.Display(to.Display);
            if (display.Length == 0) display = name;
            var moved = (group, name) != (old.Group, old.Name);
            if (!moved && display == old.Display) return;
            if (Find(e.C, e.Tx, group, name) is { } other && other != tag) throw new Refused(TagRefusalKind.NameTaken, other);

            e.Remember(tag);
            e.Rename(old, group, name, display);
            if (moved && !keepSynonym) e.Renamed[new TagRef(old.Group, old.Name)] = to.Tag;
            if (!moved || !keepSynonym) return;
            var (synonym, created) = Ensure(e.C, e.Tx, new TagRequest(new TagRef(old.Group, old.Name), old.Display), e.Now);
            e.Step.TagsCreated.Add(created!);   // the old name was free: this tag had it
            e.Remember(synonym);
            e.Add(new SynonymRow(synonym, tag, "manual", e.Now));
        }, ct);
    }

    /// <summary>
    /// Moves the files, rejections and rules of <paramref name="from"/> to <paramref name="into"/> and deletes it. What
    /// <paramref name="into"/> has already, and a rule from a tag to itself, is dropped; a synonym keeps its own target, and a
    /// file that has <paramref name="into"/> gets no rejection of it.
    /// </summary>
    /// <param name="keepSynonym">Keeps <paramref name="from"/>, without files, as a synonym of <paramref name="into"/>.</param>
    public Task<TagChange> MergeAsync(long from, long into, bool keepSynonym, CancellationToken ct) =>
        ChangeAsync(UndoKinds.TagMerged, e =>
        {
            var tags = e.Tags(from, into);
            if (from == into) throw new Refused(TagRefusalKind.Loop, from, into);
            Merge(e, tags[0], into, keepSynonym);
        }, ct);

    /// <summary>Deletes the tags with their rows, rejections and rules, in one step.</summary>
    public Task<TagChange> DeleteAsync(IReadOnlyList<long> tags, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tags);
        long[] ids = [.. tags.Distinct()];
        return ChangeAsync(UndoKinds.TagDeleted, e =>
        {
            if (ids.Length == 0) return;
            var records = e.Tags(ids);
            e.Remember(ids);
            foreach (var rule in e.SynonymsOf(ids)) e.Remove(rule);
            foreach (var rule in e.ParentsOf(ids)) e.Remove(rule);
            e.Step.RowsRemoved.AddRange(TagRows.Drop(e.C, e.Tx, ids));
            e.Step.RejectionsRemoved.AddRange(e.TakeRejections(ids));
            e.Delete(records);
        }, ct);
    }

    /// <summary>
    /// Deletes those of the tags that no file has and no rule names at this moment, in one step; the others stay, as does
    /// what is gone already. The second value is how many were deleted.
    /// </summary>
    public async Task<(TagChange Change, int Deleted)> DeleteUnusedAsync(IReadOnlyList<long> tags, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tags);
        var ids = TagRows.Json(tags.Distinct());
        var deleted = 0;
        var change = await ChangeAsync(UndoKinds.TagsCleared, e =>
        {
            // What a smart folder names is read in this transaction, so one saved since the list was made counts.
            var unused = e.Read(
                $"t.id IN (SELECT value FROM json_each($ids)) AND {TagRows.Unused}",
                ("$ids", ids), ("$kept", SmartRewrite.Named(e.C, e.Tx)));
            deleted = unused.Count;
            if (deleted == 0) return;
            long[] found = [.. unused.Select(t => t.Id)];
            e.Remember(found);
            e.Step.RejectionsRemoved.AddRange(e.TakeRejections(found));
            e.Delete(unused);
        }, ct).ConfigureAwait(false);
        return (change, deleted);
    }

    /// <summary>Makes <paramref name="tag"/> a synonym of <paramref name="target"/>.</summary>
    public Task<TagChange> AddSynonymAsync(long tag, long target, CancellationToken ct) => AddSynonymAsync(_ => tag, target, ct);

    /// <summary>
    /// <see cref="AddSynonymAsync(long, long, CancellationToken)"/> for a typed tag, which is created in the same change when
    /// it is new: a refusal creates nothing, and the undo removes it again unless something else uses it by then.
    /// </summary>
    /// <exception cref="ArgumentException">The name is not canonical or there is no such group.</exception>
    public Task<TagChange> AddSynonymAsync(TagRequest tag, long target, CancellationToken ct)
    {
        Check(tag);
        return AddSynonymAsync(e => e.Ensured(tag), target, ct);
    }

    private Task<TagChange> AddSynonymAsync(Func<Edit, long> source, long target, CancellationToken ct) =>
        ChangeAsync(UndoKinds.RuleAdded, e =>
        {
            var tag = source(e);
            e.Tags(tag, target);
            if (tag == target) throw new Refused(TagRefusalKind.Loop, tag, target);
            if (e.SynonymOf(tag) is { } old)
            {
                if (old.Target == target) return;
                throw new Refused(TagRefusalKind.HasSynonymAlready, old.Target);
            }

            if (e.Rules().TryAddSynonym(tag, target) is { } loop) throw new Refused(TagRefusalKind.Loop, [.. loop]);
            e.Remember(tag, target);
            e.Add(new SynonymRow(tag, target, "manual", e.Now));
        }, ct);

    /// <summary>Files with <paramref name="child"/> show <paramref name="parent"/> too from now on.</summary>
    public Task<TagChange> AddParentAsync(long child, long parent, CancellationToken ct) => AddParentAsync(child, _ => parent, ct);

    /// <summary>
    /// <see cref="AddParentAsync(long, long, CancellationToken)"/> for a typed parent, which is created in the same change when
    /// it is new, as with <see cref="AddSynonymAsync(TagRequest, long, CancellationToken)"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The name is not canonical or there is no such group.</exception>
    public Task<TagChange> AddParentAsync(long child, TagRequest parent, CancellationToken ct)
    {
        Check(parent);
        return AddParentAsync(child, e => e.Ensured(parent), ct);
    }

    private Task<TagChange> AddParentAsync(long child, Func<Edit, long> target, CancellationToken ct) =>
        ChangeAsync(UndoKinds.RuleAdded, e =>
        {
            var parent = target(e);
            e.Tags(child, parent);
            if (e.ParentsOf([child]).Any(p => p.Child == child && p.Parent == parent)) return;
            if (e.Rules().TryAddParent(child, parent) is { } loop) throw new Refused(TagRefusalKind.Loop, [.. loop]);
            e.Remember(child, parent);
            e.Add(new ParentRow(child, parent, "manual", e.Now));
        }, ct);

    public Task<TagChange> RemoveSynonymAsync(long tag, CancellationToken ct) => RemoveSynonymRuleAsync(tag, null, ct);

    /// <summary>Removes the rule only while the tag is a synonym of <paramref name="target"/>.</summary>
    public Task<TagChange> RemoveSynonymAsync(long tag, long target, CancellationToken ct) => RemoveSynonymRuleAsync(tag, target, ct);

    private Task<TagChange> RemoveSynonymRuleAsync(long tag, long? target, CancellationToken ct) =>
        ChangeAsync(UndoKinds.RuleRemoved, e =>
        {
            if (e.SynonymOf(tag) is not { } rule || (target is { } expected && rule.Target != expected)) return;
            e.Remember(rule.Tag, rule.Target);
            e.Remove(rule);
        }, ct);

    public Task<TagChange> RemoveParentAsync(long child, long parent, CancellationToken ct) =>
        ChangeAsync(UndoKinds.RuleRemoved, e =>
        {
            foreach (var rule in e.ParentsOf([child]).Where(p => p.Child == child && p.Parent == parent))
            {
                e.Remember(child, parent);
                e.Remove(rule);
            }
        }, ct);

    /// <summary>Adds a group, last in order.</summary>
    /// <param name="moveTags">
    /// General tags that start with the new prefix move into the group; without it they refuse the group, which could
    /// not be told apart from their names.
    /// </param>
    /// <exception cref="ArgumentException">The colour is no <see cref="TagPalette"/> name.</exception>
    public Task<TagChange> AddGroupAsync(string typed, string color, bool moveTags, CancellationToken ct) =>
        AddGroupAsync(typed, color, _ => moveTags, ct);

    /// <summary>
    /// <see cref="AddGroupAsync(string, string, bool, CancellationToken)"/> for a move the user agreed to: it refuses
    /// (<see cref="TagRefusalKind.GroupHasLookalikes"/>) when a tag would move that is not among <paramref name="agreed"/>.
    /// </summary>
    public Task<TagChange> AddGroupAsync(string typed, string color, IReadOnlyList<long> agreed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(agreed);
        return AddGroupAsync(typed, color, agreed.ToHashSet().Contains, ct);
    }

    private Task<TagChange> AddGroupAsync(string typed, string color, Func<long, bool> mayMove, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(typed);
        CheckColor(color);
        return ChangeAsync(UndoKinds.GroupChanged, e =>
        {
            var name = TagName.Canonical(typed) ?? throw new Refused(TagRefusalKind.NameInvalid);
            if (TagName.IsReserved(name)) throw new Refused(TagRefusalKind.GroupReserved);
            var groups = LoadGroups(e.C, e.Tx);
            if (groups.Any(g => g.Name == name)) throw new Refused(TagRefusalKind.GroupTaken);

            var alike = e.Read(
                "t.group_id = 1 AND t.name >= $from AND t.name < $to",
                ("$from", name + ":"), ("$to", name + ";"));   // ';' is the character after ':'
            if (alike.Any(t => !mayMove(t.Id))) throw new Refused(TagRefusalKind.GroupHasLookalikes, [.. alike.Select(t => t.Id)]);
            var moves = alike.Select(t => (Tag: t, Name: TagName.Canonical(t.Name[(name.Length + 1)..]))).ToList();
            long[] empty = [.. moves.Where(m => m.Name is null).Select(m => m.Tag.Id)];
            if (empty.Length > 0) throw new Refused(TagRefusalKind.NameInvalid, empty);
            long[] twice = [.. moves.GroupBy(m => m.Name).Where(g => g.Count() > 1).SelectMany(g => g.Select(m => m.Tag.Id)).Order()];
            if (twice.Length > 0) throw new Refused(TagRefusalKind.NameTaken, twice);

            var display = TagName.Display(typed);
            var position = groups.Max(g => g.Position) + 1;
            using (var cmd = e.C.Cmd("INSERT INTO tag_groups(name, display, color, position) VALUES ($name, $display, $color, $position) RETURNING id", e.Tx)
                       .P("$name", name).P("$display", display.Length == 0 ? name : display).P("$color", color).P("$position", position))
                e.Step.GroupsAdded.Add(new GroupRecord((long)cmd.ExecuteScalar()!, name, display, color, position, false));
            foreach (var (tag, moved) in moves)
            {
                var colon = tag.Display.TakeWhile(c => !TagName.IsColon(c)).Count();
                var shown = colon == tag.Display.Length ? "" : tag.Display[(colon + 1)..].Trim();
                e.Remember(tag.Id);
                e.Rename(tag, name, moved!, shown.Length == 0 ? moved! : shown);
                e.Renamed[new TagRef(tag.Group, tag.Name)] = new TagRef(name, moved!);
            }
        }, ct);
    }

    /// <summary>Changes how a group is shown and its colour; its prefix stays.</summary>
    /// <exception cref="ArgumentException">The colour is no <see cref="TagPalette"/> name.</exception>
    public Task<TagChange> ChangeGroupAsync(long group, string display, string color, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(display);
        CheckColor(color);
        return ChangeAsync(UndoKinds.GroupChanged, e =>
        {
            var old = e.Group(group);
            var shown = TagName.Display(display);
            if (shown.Length == 0) throw new Refused(TagRefusalKind.NameInvalid);
            if (shown == old.Display && color == old.Color) return;
            e.Step.GroupsChanged.Add(old);
            using var cmd = e.C.Cmd("UPDATE tag_groups SET display = $display, color = $color WHERE id = $id", e.Tx)
                .P("$display", shown).P("$color", color).P("$id", group);
            cmd.ExecuteNonQuery();
        }, ct);
    }

    /// <summary>
    /// Moves the group's tags to general and deletes it. Tags whose names could not be typed there, as they start with
    /// another group's prefix, refuse it.
    /// </summary>
    /// <param name="mergeTags">A tag whose name general has already is merged into that one; without it the group stays.</param>
    public Task<TagChange> DeleteGroupAsync(long group, bool mergeTags, CancellationToken ct) =>
        DeleteGroupAsync(group, _ => mergeTags, ct);

    /// <summary>
    /// <see cref="DeleteGroupAsync(long, bool, CancellationToken)"/> for merges the user agreed to: it refuses
    /// (<see cref="TagRefusalKind.NameTaken"/>) when a tag would be merged that is not among <paramref name="agreed"/>.
    /// </summary>
    public Task<TagChange> DeleteGroupAsync(long group, IReadOnlyList<long> agreed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(agreed);
        return DeleteGroupAsync(group, agreed.ToHashSet().Contains, ct);
    }

    private Task<TagChange> DeleteGroupAsync(long group, Func<long, bool> mayMerge, CancellationToken ct) =>
        ChangeAsync(UndoKinds.GroupChanged, e =>
        {
            var old = e.Group(group);
            if (old.BuiltIn) throw new Refused(TagRefusalKind.GroupBuiltIn);
            var tags = e.Read("t.group_id = $group", ("$group", group));
            var general = tags.ToDictionary(t => t.Id, t => Find(e.C, e.Tx, "", t.Name));
            var others = LoadGroups(e.C, e.Tx).Where(g => g.Id != group).Select(g => g.Name).ToHashSet();
            long[] untypable = [.. tags.Where(t => general[t.Id] is null && TagName.Split(t.Name, others).Group is not null).Select(t => t.Id)];
            if (untypable.Length > 0) throw new Refused(TagRefusalKind.NameInvalid, untypable);
            long[] taken = [.. tags.Where(t => general[t.Id] is not null).Select(t => t.Id)];
            if (!taken.All(mayMerge)) throw new Refused(TagRefusalKind.NameTaken, taken);

            foreach (var tag in tags)
            {
                if (general[tag.Id] is { } into) Merge(e, tag, into, keepSynonym: false);
                else
                {
                    e.Remember(tag.Id);
                    e.Rename(tag, "", tag.Name, tag.Display);
                    e.Renamed[new TagRef(tag.Group, tag.Name)] = new TagRef("", tag.Name);
                }
            }

            e.Step.GroupsRemoved.Add(old);
            using var cmd = e.C.Cmd("DELETE FROM tag_groups WHERE id = $id", e.Tx).P("$id", group);
            cmd.ExecuteNonQuery();
        }, ct);

    /// <summary>
    /// Roughly the memory the undo step of a delete of the tags, or of a merge of them into another, would hold: a merge
    /// keeps the rows it takes and the rows it adds.
    /// </summary>
    public Task<long> EstimateAsync(IReadOnlyList<long> tags, bool merge = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tags);
        var ids = TagRows.Json(tags.Distinct());
        return Task.Run(() =>
        {
            using var c = _db.OpenReader();
            using var cmd = c.Cmd("SELECT count(*) FROM file_tags WHERE tag_id IN (SELECT value FROM json_each($tags))").P("$tags", ids);
            return (long)cmd.ExecuteScalar()! * (merge ? 64 : 32);
        }, ct);
    }

    private static void CheckColor(string color)
    {
        if (!TagPalette.Names.Contains(color)) throw new ArgumentException($"'{color}' is not a tag colour.", nameof(color));
    }

    // Also used for each tag that collides when a group is deleted, so it has to stand on what an earlier one changed.
    private static void Merge(Edit e, TagRecord from, long into, bool keepSynonym)
    {
        var x = from.Id;
        var synonyms = e.SynonymsOf([x]);
        var parents = e.ParentsOf([x]);
        e.Remember([x, into, .. synonyms.SelectMany(s => new[] { s.Tag, s.Target }), .. parents.SelectMany(p => new[] { p.Child, p.Parent })]);
        foreach (var rule in synonyms) e.Remove(rule);
        foreach (var rule in parents) e.Remove(rule);

        // The rules of the others, then those of x as they will be: one that closes a loop refuses the merge.
        var rules = e.Rules();
        long Moved(long tag) => tag == x ? into : tag;
        foreach (var rule in synonyms)
        {
            var moved = rule with { Tag = Moved(rule.Tag), Target = Moved(rule.Target) };
            if (moved.Tag == moved.Target || rules.HasSynonym(moved.Tag)) continue;
            if (rules.TryAddSynonym(moved.Tag, moved.Target) is { } loop) throw new Refused(TagRefusalKind.Loop, [.. loop]);
            e.Add(moved);
        }

        foreach (var rule in parents)
        {
            var moved = rule with { Child = Moved(rule.Child), Parent = Moved(rule.Parent) };
            if (moved.Child == moved.Parent || rules.HasParent(moved.Child, moved.Parent)) continue;
            if (rules.TryAddParent(moved.Child, moved.Parent) is { } loop) throw new Refused(TagRefusalKind.Loop, [.. loop]);
            e.Add(moved);
        }

        if (keepSynonym) e.Add(new SynonymRow(x, into, "manual", e.Now));   // nothing else mentions x now: no loop
        var (removed, added) = TagRows.Merge(e.C, e.Tx, x, into);
        e.Step.RowsRemoved.AddRange(removed);
        e.Step.RowsAdded.AddRange(added);
        e.MoveRejections(x, into);
        e.Touched.UnionWith([x, into]);
        if (keepSynonym) return;
        var target = e.Tags(into)[0];
        e.Renamed[new TagRef(from.Group, from.Name)] = new TagRef(target.Group, target.Name);
        e.Delete([from]);
    }

    private Task<TagChange> ChangeAsync(string kind, Action<Edit> work, CancellationToken ct) => Task.Run(async () =>
    {
        using var linked = UntilClosed(ct);
        var asked = ct;
        ct = linked.Token;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        Edit edit;
        try
        {
            Begin(asked);
            (TagGraph Graph, bool Broken)? rules = null;
            List<TagGroup>? groups = null;
            try
            {
                edit = await _db.Writer.RunAsync((c, tx) =>
                {
                    var e = new Edit(c, tx, new TagDelta(this, kind) { Atomic = true }, _clock.NowMs);
                    var before = SmartRewrite.Vocabulary(c, tx);
                    work(e);   // a refusal throws, which rolls everything back
                    var step = e.Step;
                    if (e.Renamed.Count > 0)
                    {
                        step.QueriesChanged.AddRange(SmartRewrite.Tags(c, tx, before, e.Renamed));
                        AfterRewrite?.Invoke();
                    }

                    if (step.SynonymsAdded.Count + step.SynonymsRemoved.Count + step.ParentsAdded.Count + step.ParentsRemoved.Count > 0)
                        rules = LoadRules(c, tx);
                    if (step.GroupsAdded.Count + step.GroupsRemoved.Count + step.GroupsChanged.Count > 0) groups = LoadGroups(c, tx);
                    return e;
                }, ct).ConfigureAwait(false);
            }
            catch (Refused refused)
            {
                return new TagChange(refused.Refusal, null);
            }

            if (rules is { } loaded) Use(loaded);
            if (groups is not null) _groups = groups;
            _index.Changed([.. edit.Touched], SetSource.Counts, SetSource.Tags);
            if (!edit.Step.IsEmpty)
            {
                edit.Step.Number = ++_structureChanges;
                _standing.Add(edit.Step.Number, Footprint.Of(edit.Step));
            }
        }
        finally
        {
            _gate.Release();
        }

        if (edit.Step.IsEmpty) return new TagChange(null, null);
        if (edit.Step.QueriesChanged.Count > 0) TellRewritten();
        Raise(new TagsChanged(
            [.. edit.Touched],
            edit.Step.SynonymsAdded.Count + edit.Step.SynonymsRemoved.Count + edit.Step.ParentsAdded.Count + edit.Step.ParentsRemoved.Count > 0,
            edit.Step.GroupsAdded.Count + edit.Step.GroupsRemoved.Count + edit.Step.GroupsChanged.Count > 0));
        edit.Step.Seal();
        return new TagChange(null, edit.Step);
    });

    // The change is committed: a listener's fault must not lose the caller its undo step.
    private void TellRewritten() => Listeners.Raise(SmartFoldersRewritten, true, "smart folder");

    private void Begin(CancellationToken asked)
    {
        foreach (var listener in ChangeBegun?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action<CancellationToken>)listener)(asked);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceError($"A listener of a begun tag change failed: {e}");   // the change goes on
            }
        }
    }

    private sealed class Refused(TagRefusalKind kind, params long[] tags) : Exception
    {
        public TagRefusal Refusal { get; } = new(kind, tags);
    }

    /// <summary>One change inside its transaction: what it reads, and the writes that record themselves in the step.</summary>
    private sealed class Edit(SqliteConnection c, SqliteTransaction tx, TagDelta step, long now)
    {
        public SqliteConnection C => c;
        public SqliteTransaction Tx => tx;
        public TagDelta Step => step;
        public long Now => now;
        public HashSet<long> Touched { get; } = [];

        /// <summary>The names that saved searches have to follow: what a tag was called and what it is now.</summary>
        public Dictionary<TagRef, TagRef> Renamed { get; } = [];

        /// <summary>The id of the typed tag, which the step records as its own when it has to create it.</summary>
        public long Ensured(TagRequest request)
        {
            var (id, created) = Ensure(c, tx, request, now);
            if (created is not null)
            {
                step.TagsCreated.Add(created);
                Touched.Add(id);
            }

            return id;
        }

        public void Remember(params long[] tags)
        {
            step.Remember(c, tx, tags);
            Touched.UnionWith(tags);
        }

        /// <summary>The tags, in the order asked for; refuses the change when one is gone.</summary>
        public List<TagRecord> Tags(params long[] ids)
        {
            var found = Read("t.id IN (SELECT value FROM json_each($ids))", ("$ids", TagRows.Json(ids))).ToDictionary(t => t.Id);
            long[] gone = [.. ids.Where(i => !found.ContainsKey(i)).Distinct()];
            if (gone.Length > 0) throw new Refused(TagRefusalKind.Gone, gone);
            return [.. ids.Select(i => found[i])];
        }

        public List<TagRecord> Read(string where, params (string Name, object Value)[] values)
        {
            using var cmd = c.Cmd($"""
                SELECT t.id, g.name, t.name, t.display, t.match_count, t.last_used, t.created_at
                  FROM tags t JOIN tag_groups g ON g.id = t.group_id WHERE {where} ORDER BY t.id
                """, tx);
            foreach (var (name, value) in values) cmd.P(name, value);
            using var r = cmd.ExecuteReader();
            var tags = new List<TagRecord>();
            while (r.Read())
                tags.Add(new TagRecord(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64OrNull(4), r.GetInt64OrNull(5), r.GetInt64(6)));
            return tags;
        }

        public GroupRecord Group(long id)
        {
            using var cmd = c.Cmd("SELECT name, display, color, position, built_in FROM tag_groups WHERE id = $id", tx).P("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read()
                ? new GroupRecord(id, r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetInt64(4) != 0)
                : throw new Refused(TagRefusalKind.Gone);
        }

        public void Rename(TagRecord tag, string group, string name, string display)
        {
            step.TagsRenamed.Add(new OldTagName(tag.Id, tag.Group, tag.Name, tag.Display));
            using var cmd = c.Cmd("""
                UPDATE tags SET group_id = (SELECT id FROM tag_groups WHERE name = $group), name = $name, sort_key = $key, display = $display
                 WHERE id = $id
                """, tx).P("$group", group).P("$name", name).P("$key", TagName.SortKey(name)).P("$display", display).P("$id", tag.Id);
            cmd.ExecuteNonQuery();
        }

        /// <summary>Deletes tags that have no rows, rejections or rules left.</summary>
        public void Delete(IReadOnlyList<TagRecord> tags)
        {
            step.TagsDeleted.AddRange(tags);
            using var cmd = c.Cmd("DELETE FROM tags WHERE id IN (SELECT value FROM json_each($tags))", tx)
                .P("$tags", TagRows.Json(tags.Select(t => t.Id)));
            cmd.ExecuteNonQuery();
        }

        /// <summary>The rules as they are by now, to check new ones against.</summary>
        public RuleSet Rules() => new(Pairs(c, tx, "SELECT tag_id, target_id FROM tag_aliases"), Pairs(c, tx, "SELECT child_id, parent_id FROM tag_parents"));

        public SynonymRow? SynonymOf(long tag)
        {
            var rules = Synonyms("tag_id = $tag", "$tag", tag);
            return rules.Count == 0 ? null : rules[0];
        }

        /// <summary>The synonym rules that name one of the tags at either end.</summary>
        public List<SynonymRow> SynonymsOf(long[] tags) => Synonyms(
            "tag_id IN (SELECT value FROM json_each($tags)) OR target_id IN (SELECT value FROM json_each($tags))", "$tags", TagRows.Json(tags));

        public List<ParentRow> ParentsOf(long[] tags)
        {
            using var cmd = c.Cmd("""
                SELECT child_id, parent_id, source, created_at FROM tag_parents
                 WHERE child_id IN (SELECT value FROM json_each($tags)) OR parent_id IN (SELECT value FROM json_each($tags))
                 ORDER BY child_id, parent_id
                """, tx).P("$tags", TagRows.Json(tags));
            using var r = cmd.ExecuteReader();
            var rules = new List<ParentRow>();
            while (r.Read()) rules.Add(new ParentRow(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetInt64(3)));
            return rules;
        }

        private List<SynonymRow> Synonyms(string where, string name, object value)
        {
            using var cmd = c.Cmd($"SELECT tag_id, target_id, source, created_at FROM tag_aliases WHERE {where} ORDER BY tag_id", tx).P(name, value);
            using var r = cmd.ExecuteReader();
            var rules = new List<SynonymRow>();
            while (r.Read()) rules.Add(new SynonymRow(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetInt64(3)));
            return rules;
        }

        // A rule the step both added and removed (two merges of a group's tags pass a rule on) is in neither list: the undo
        // must put back what was there before the step, not a state between.
        public void Add(SynonymRow rule)
        {
            Write("INSERT INTO tag_aliases(tag_id, target_id, source, created_at) VALUES ($a, $b, $source, $at)",
                rule.Tag, rule.Target, rule.Source, rule.CreatedAt);
            if (!step.SynonymsRemoved.Remove(rule)) step.SynonymsAdded.Add(rule);
        }

        public void Add(ParentRow rule)
        {
            Write("INSERT INTO tag_parents(child_id, parent_id, source, created_at) VALUES ($a, $b, $source, $at)",
                rule.Child, rule.Parent, rule.Source, rule.CreatedAt);
            if (!step.ParentsRemoved.Remove(rule)) step.ParentsAdded.Add(rule);
        }

        public void Remove(SynonymRow rule)
        {
            Write("DELETE FROM tag_aliases WHERE tag_id = $a AND target_id = $b", rule.Tag, rule.Target);
            if (!step.SynonymsAdded.Remove(rule)) step.SynonymsRemoved.Add(rule);
        }

        public void Remove(ParentRow rule)
        {
            Write("DELETE FROM tag_parents WHERE child_id = $a AND parent_id = $b", rule.Child, rule.Parent);
            if (!step.ParentsAdded.Remove(rule)) step.ParentsRemoved.Add(rule);
        }

        private void Write(string sql, long a, long b, string? source = null, long at = 0)
        {
            Remember(a, b);
            using var cmd = c.Cmd(sql, tx).P("$a", a).P("$b", b);
            if (source is not null) cmd.P("$source", source).P("$at", at);
            cmd.ExecuteNonQuery();
        }

        public List<RejectionRow> TakeRejections(long[] tags) => Rejections(
            "DELETE FROM tag_rejections WHERE tag_id IN (SELECT value FROM json_each($tags)) RETURNING file_id, tag_id, rejected_at",
            ("$tags", TagRows.Json(tags)));

        public void MoveRejections(long from, long into)
        {
            step.RejectionsAdded.AddRange(Rejections("""
                INSERT INTO tag_rejections(file_id, tag_id, rejected_at)
                SELECT file_id, $into, rejected_at FROM tag_rejections AS r
                 WHERE tag_id = $from AND NOT EXISTS (SELECT 1 FROM file_tags WHERE tag_id = $into AND file_id = r.file_id)
                ON CONFLICT DO NOTHING
                RETURNING file_id, tag_id, rejected_at
                """, ("$from", from), ("$into", into)));
            step.RejectionsRemoved.AddRange(TakeRejections([from]));
        }

        private List<RejectionRow> Rejections(string sql, params (string Name, object Value)[] values)
        {
            using var cmd = c.Cmd(sql, tx);
            foreach (var (name, value) in values) cmd.P(name, value);
            using var r = cmd.ExecuteReader();
            var rows = new List<RejectionRow>();
            while (r.Read()) rows.Add(new RejectionRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)));
            return rows;
        }
    }
}
