using Curio.Core.Tags;
using Curio.Core.Undo;
using Curio.Data.Folders;
using Curio.Data.Sql;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tags;

internal readonly record struct RejectionRow(long File, long Tag, long RejectedAt);

/// <summary>A whole <c>tags</c> row. <see cref="Group"/> is the group's canonical name: a group id can be given out again.</summary>
internal sealed record TagRecord(long Id, string Group, string Name, string Display, long? MatchCount, long? LastUsed, long CreatedAt);

/// <summary>What a tag was called before a rename or a move to another group.</summary>
internal readonly record struct OldTagName(long Id, string Group, string Name, string Display);

internal readonly record struct SynonymRow(long Tag, long Target, string Source, long CreatedAt);

internal readonly record struct ParentRow(long Child, long Parent, string Source, long CreatedAt);

internal sealed record GroupRecord(long Id, string Name, string Display, string Color, int Position, bool BuiltIn);

/// <summary>
/// What a change of the tags leaves behind for an older one to watch: the rules its undo takes away or brings back (a
/// synonym rule by its tag, as a tag has one target; a parent rule by both ends) and the groups its undo needs.
/// </summary>
internal sealed record Footprint(HashSet<(long Tag, long Parent)> Rules, HashSet<string> Groups)
{
    public static Footprint Of(TagDelta step) => new(
        [
            .. step.SynonymsAdded.Concat(step.SynonymsRemoved).Select(r => (r.Tag, 0L)),
            .. step.ParentsAdded.Concat(step.ParentsRemoved).Select(r => (r.Child, r.Parent)),
        ],
        [
            .. step.GroupsChanged.Concat(step.GroupsRemoved).Select(g => g.Name),
            .. step.TagsDeleted.Select(t => t.Group),
            .. step.TagsRenamed.Select(t => t.Group),
        ]);

    /// <summary>Whether undoing <paramref name="older"/>, out of order, would get in the way of undoing this change.</summary>
    public bool Meets(TagDelta older) => Rules.Overlaps(Of(older).Rules) || older.GroupsAdded.Any(g => Groups.Contains(g.Name));
}

/// <summary>
/// The exact rows one step added, removed and changed, and putting them back (spec §6.5). Whoever makes the step fills the
/// lists inside its transaction, names every tag it mentions through <see cref="Remember"/> and calls <see cref="Seal"/>.
/// An edit of files is undone in transactions of <see cref="TagService.ChunkRows"/> rows, a change of the tags
/// themselves (<see cref="Atomic"/>) in one.
/// </summary>
internal sealed class TagDelta(TagService service, string kind) : IUndoStep
{
    private readonly Dictionary<long, TagRef> _names = [];

    public List<FileTagRow> RowsAdded { get; } = [];
    public List<FileTagRow> RowsRemoved { get; } = [];
    public List<RejectionRow> RejectionsAdded { get; } = [];
    public List<RejectionRow> RejectionsRemoved { get; } = [];
    public List<TagRecord> TagsCreated { get; } = [];
    public List<TagRecord> TagsDeleted { get; } = [];
    public List<OldTagName> TagsRenamed { get; } = [];
    public List<SynonymRow> SynonymsAdded { get; } = [];
    public List<SynonymRow> SynonymsRemoved { get; } = [];
    public List<ParentRow> ParentsAdded { get; } = [];
    public List<ParentRow> ParentsRemoved { get; } = [];
    public List<GroupRecord> GroupsAdded { get; } = [];
    public List<GroupRecord> GroupsRemoved { get; } = [];
    public List<GroupRecord> GroupsChanged { get; } = [];   // as they were

    /// <summary>The saved searches the change wrote anew.</summary>
    public List<QueryChange> QueriesChanged { get; } = [];

    /// <summary>Files and the rating they had; the step set <see cref="RatingSet"/>.</summary>
    public List<(long File, long? Old)> Ratings { get; } = [];
    public long? RatingSet { get; set; }
    public List<(long File, string Old, string New)> States { get; } = [];

    /// <summary>When each tag the step used was last used, before and after it.</summary>
    public Dictionary<long, (long? Old, long New)> LastUsed { get; } = [];

    /// <summary>The undo is all or nothing: one transaction.</summary>
    public bool Atomic { get; init; }

    /// <summary>The number of this change of the tags; 0 for an edit of files.</summary>
    public long Number { get; set; }

    /// <summary>The step can only be undone while it is the newest change of the tags that stands.</summary>
    public bool NewestOnly =>
        kind == UndoKinds.TagMerged || TagsRenamed.Count + TagsDeleted.Count + GroupsRemoved.Count + GroupsChanged.Count > 0;

    public string Kind => kind;
    public int Files { get; private set; }

    public long Bytes =>
        32L * (RowsAdded.Count + RowsRemoved.Count)
        + 200L * (TagsCreated.Count + TagsDeleted.Count + TagsRenamed.Count)
        + 24L * (RejectionsAdded.Count + RejectionsRemoved.Count + SynonymsAdded.Count + SynonymsRemoved.Count
                 + ParentsAdded.Count + ParentsRemoved.Count + GroupsAdded.Count + GroupsRemoved.Count + GroupsChanged.Count
                 + Ratings.Count + States.Count)
        + QueriesChanged.Sum(q => 100L + 2L * (q.Old.Length + q.New.Length));

    /// <summary>A step that only moved <see cref="LastUsed"/> (a few entries, not counted) is empty.</summary>
    public bool IsEmpty => Bytes == 0;

    /// <summary>Adds what a later, committed transaction of the same edit did.</summary>
    public void Append(TagDelta later)
    {
        RowsAdded.AddRange(later.RowsAdded);
        RowsRemoved.AddRange(later.RowsRemoved);
        RejectionsAdded.AddRange(later.RejectionsAdded);
        RejectionsRemoved.AddRange(later.RejectionsRemoved);
        TagsCreated.AddRange(later.TagsCreated);
        Ratings.AddRange(later.Ratings);
        RatingSet = later.RatingSet;
        States.AddRange(later.States);
        foreach (var (tag, used) in later.LastUsed)
            LastUsed[tag] = LastUsed.TryGetValue(tag, out var first) ? (first.Old, used.New) : used;
        foreach (var (tag, name) in later._names) _names.TryAdd(tag, name);
    }

    public Task<UndoResult> UndoAsync(IProgress<int>? progress, CancellationToken ct) => service.UndoAsync(this, progress, ct);

    /// <summary>Counts <see cref="Files"/>, off the UI thread, once the lists are full.</summary>
    public void Seal() => Files = RowsAdded.Select(r => r.File)
        .Concat(RowsRemoved.Select(r => r.File))
        .Concat(RejectionsAdded.Select(r => r.File))
        .Concat(RejectionsRemoved.Select(r => r.File))
        .Concat(Ratings.Select(r => r.File))
        .Concat(States.Select(r => r.File))
        .Distinct().Count();

    /// <summary>Keeps what the tags are called now, to find a tag of the same name when one of these is gone at the undo.</summary>
    public void Remember(SqliteConnection c, SqliteTransaction tx, IEnumerable<long> tags)
    {
        var unknown = tags.Where(t => !_names.ContainsKey(t)).Distinct().ToList();
        if (unknown.Count == 0) return;
        using var cmd = c.Cmd("""
            SELECT t.id, g.name, t.name FROM tags t JOIN tag_groups g ON g.id = t.group_id
             WHERE t.id IN (SELECT value FROM json_each($tags))
            """, tx).P("$tags", TagRows.Json(unknown));
        using var r = cmd.ExecuteReader();
        while (r.Read()) _names[r.GetInt64(0)] = new TagRef(r.GetString(1), r.GetString(2));
    }

    public TagRef? NameOf(long tag) => _names.TryGetValue(tag, out var name) ? name : null;

    /// <summary>Every tag the step mentions, by the id it had.</summary>
    public IEnumerable<long> Tags() => RowsAdded.Select(r => r.Tag)
        .Concat(RowsRemoved.Select(r => r.Tag))
        .Concat(TagsCreated.Select(t => t.Id))
        .Concat(TagsDeleted.Select(t => t.Id))
        .Concat(TagsRenamed.Select(t => t.Id))
        .Distinct();
}
